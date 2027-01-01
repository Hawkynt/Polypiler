using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // A test for a key and the reads of its value behind it as the one lookup Go has for both: value, ok := m[k] (#3854).
  private sealed partial class Writer {

    /// <summary>The reads of a value a lookup in front of them has found, and its name.</summary>
    private readonly Dictionary<IrExpr, GoIdent> _found = new(ReferenceEqualityComparer.Instance);

    /// <summary>The insertions of a key a lookup in front of them has not found.</summary>
    private readonly HashSet<IrExpr> _missing = new(ReferenceEqualityComparer.Instance);

    /// <summary>The variable of the function that tells whether a key was found; <see langword="null"/> before the first lookup.</summary>
    private string? _ok;

    /// <summary>A condition that tells whether a key is present.</summary>
    /// <param name="Operation">The test, or the insertion into a set that tells whether it added the element.</param>
    /// <param name="IsPresent">Whether the condition holds where the key is present.</param>
    private sealed record KeyTest(IrCollection Operation, bool IsPresent) {

      public IrExpr Map => this.Operation.Arguments[0];

      public IrExpr Key => this.Operation.Arguments[1];

      public bool Inserts => this.Operation.Op == IrCollectionOp.SetAdd;

    }

    /// <summary>The test for a key a condition is, of a map or a set that is Go's own; <see langword="null"/> for any other condition.</summary>
    private KeyTest? KeyTestOf(IrExpr condition) {
      var holds = true;
      while (condition is IrUnary { Op: IrUnaryOp.LogicalNot, Operand: var negated }) {
        condition = negated;
        holds = !holds;
      }

      return condition is IrCollection { Op: IrCollectionOp.MapContainsKey or IrCollectionOp.SetContains or IrCollectionOp.SetAdd } test && !this.IsOrdered(test.Arguments[0].Type)
        ? new(test, holds != (test.Op == IrCollectionOp.SetAdd))
        : null;
    }

    /// <summary>
    /// An <c>if</c> on the test for a key: <c>if value, ok := m[k]; ok { … }</c>.
    /// </summary>
    /// <param name="conditional">The statement.</param>
    /// <param name="test">Its condition.</param>
    /// <param name="ends">Whether nothing of the function follows it.</param>
    /// <param name="declared">The variable the statement in front declares without a value and both branches give the value of the key first; <see langword="null"/> for none.</param>
    /// <param name="isReadBehind">Whether something behind the statement names that variable.</param>
    private IReadOnlyList<GoStmt> LookUp(IrIf conditional, KeyTest test, bool ends, IrLocal? declared = null, bool isReadBehind = false) {
      IReadOnlyList<IrStmt> then = conditional.Then.Statements;
      IReadOnlyList<IrStmt> otherwise = conditional.Else?.Statements ?? [];
      var (present, absent) = test.IsPresent ? (then, otherwise) : (otherwise, then);
      var held = declared;
      if (held is not null) {
        present = [.. present.Skip(1)];
        absent = absent is [IrAssign { Local: var cleared } first, ..] && cleared == held && IsZeroValue(first.Value) ? [.. absent.Skip(1)] : absent;
      } else if (present is [IrDeclare { Local: var named, Initializer: { } read }, ..] && this.IsValueOf(read, test) && this._read.Contains(named) && this.PlaceType(named) == read.Type) {
        held = named;
        present = [.. present.Skip(1)];
      }

      var operands = this.MapOperands(test.Operation);
      if (test.Inserts)
        operands = [this.Named(operands[0], test.Map.Type), this.Settled(operands[1], test.Key.Type)];

      var value = held is null ? Name(this.HasReads(present, test) ? this.Fresh("value") : "_") : Name(this.LocalName(held));
      var ok = Name(this._ok ??= this.Fresh("ok"));
      var answered = this.Answer(present, test, value with { Type = test.Map.Type.Element }, held);
      var added = this.Insertions(absent, test);
      // The variable belongs to the clause, or to the block around it where something behind reads it.
      this._scopes.Add(held is null || isReadBehind ? [] : [held]);
      if (isReadBehind)
        this._scopes[^2].Add(held!);

      var found = this.Statements(present, ends: ends);
      List<GoStmt> missed = [.. test.Inserts ? [new GoAssign([new GoIndex(operands[0], operands[1])], "=", [new GoComposite(_nothing, [])])] : (IEnumerable<GoStmt>)[], .. this.Statements(absent, ends: ends)];
      this._scopes.RemoveAt(this._scopes.Count - 1);
      foreach (var node in answered)
        this._found.Remove(node);

      this._missing.ExceptWith(added);
      GoStmt Lookup(bool tells) => new GoAssign(tells ? [Used(value, isReadBehind, found, missed), ok] : [value], ":=", [new GoIndex(operands[0], operands[1])]);
      if (isReadBehind && found.Count + missed.Count == 0)
        return [Lookup(false)];

      var (whenTrue, whenFalse) = test.IsPresent ? (found, missed) : (missed, found);
      GoExpr condition = test.IsPresent ? ok : new GoUnary("!", ok) { Type = IrType.Bool };
      if (whenTrue.Count == 0 && whenFalse.Count > 0)
        (whenTrue, whenFalse, condition) = (whenFalse, whenTrue, Not(condition));

      GoStmt? clause = isReadBehind ? null : Lookup(true);
      IReadOnlyList<GoStmt> front = isReadBehind ? [Lookup(true)] : [];
      if (whenFalse.Count == 0)
        return [.. front, new GoIf(clause, condition, new GoBlock(whenTrue), null)];

      // What follows outdented is outside the clause.
      if (Terminates(whenTrue) && !Declares(whenFalse) && (isReadBehind || !whenFalse.SelectMany(GoSyntaxRewriter.Names).Contains(value.Name)))
        return [.. front, new GoIf(clause, condition, new GoBlock(whenTrue), null), .. whenFalse];

      return [.. front, new GoIf(clause, condition, new GoBlock(whenTrue), whenFalse is [GoIf chained] ? chained : new GoBlockStmt(new GoBlock(whenFalse)))];
    }

    /// <summary>The name of a value, <c>_</c> where nothing names it.</summary>
    private static GoIdent Used(GoIdent value, bool isReadBehind, IEnumerable<GoStmt> found, IEnumerable<GoStmt> missed)
      => isReadBehind || found.Concat(missed).SelectMany(GoSyntaxRewriter.Names).Contains(value.Name) ? value : Name("_");

    /// <summary>
    /// The declaration of a variable without a value and the <c>if</c> that gives it the value of a key, as C#'s
    /// <c>TryGetValue(k, out var v)</c> comes: <c>if v, ok := m[k]; ok { … }</c>, the lookup in front of the <c>if</c> where <c>v</c> is read behind it.
    /// </summary>
    private bool LookedUp(IReadOnlyList<IrStmt> statements, int index, List<GoStmt> output, bool ends) {
      if (statements[index] is not IrDeclare { Local: var local, Initializer: null } || statements[index + 1] is not IrIf conditional || this.KeyTestOf(conditional.Condition) is not { Inserts: false } test)
        return false;

      // The zero value Go gives for a missing key is the one the variable has, but for a pointer to an integer.
      if (!this._read.Contains(local) || local.Type != test.Map.Type.Element || local.Type.IsBigInt || this.PlaceType(local) != local.Type || this.IsDeclared(local) && this._scopes[^1].Contains(local))
        return false;

      var present = test.IsPresent ? conditional.Then : conditional.Else;
      if (present is not { Statements: [IrAssign { Local: var given } assignment, ..] } || given != local || !this.IsValueOf(assignment.Value, test) || Reads(test.Operation, local))
        return false;

      var isReadBehind = statements.Skip(index + 2).Any(statement => Reads(new IrBlock([statement]), local) || Writes(new IrBlock([statement]), local));
      var saved = this._prelude;
      this._prelude = [];
      this.Within(conditional, 1);
      try {
        var written = this.LookUp(conditional, test, ends && index + 2 == statements.Count, local, isReadBehind);
        output.AddRange(this._prelude);
        output.AddRange(written);
      } finally {
        this.Within(conditional, -1);
        this._prelude = saved;
      }

      return true;
    }

    private static bool Reads(IrExpr expression, IrLocal local) => IrTree.Nodes(expression).Any(node => node is IrLocalRef { Local: var read } && read == local);

    private static bool Reads(IrBlock block, IrLocal local) => IrTree.Nodes(block).Any(node => node is IrLocalRef { Local: var read } && read == local);

    /// <summary>Whether an expression is the value of the key a condition tests, where the key is present: <c>m[k]</c>, or what is unwrapped of a lookup that may give none.</summary>
    private bool IsValueOf(IrExpr expression, KeyTest test) => expression switch {
      IrCollection { Op: IrCollectionOp.MapGet, Arguments: [var map, var key] } => IsSame(map, test.Map) && IsSame(key, test.Key) && this.IsSteady(map) && this.IsSteady(key),
      IrUnwrap { Value: IrCollection { Op: IrCollectionOp.MapTryGet, Arguments: [var map, var key] } } => IsSame(map, test.Map) && IsSame(key, test.Key) && this.IsSteady(map) && this.IsSteady(key),
      _ => false
    };

    /// <summary>Whether two expressions name the same variable, constant or field of a variable, or convert the same one.</summary>
    private static bool IsSame(IrExpr left, IrExpr right) => (left, right) switch {
      (IrFieldLoad one, IrFieldLoad other) => one.Field == other.Field && IsSame(one.Target, other.Target),
      (IrConvert one, IrConvert other) => one.Type == other.Type && one.Contract == other.Contract && IsSame(one.Operand, other.Operand),
      (IrLocalRef or IrGlobalRef or IrConst or IrStrConst or IrConstRef, _) => left == right,
      _ => false
    };

    /// <summary>Whether an expression is a constant, a variable no closure writes, a global, a field of one, or one of these converted.</summary>
    private bool IsSteady(IrExpr place) => place switch {
      IrLocalRef { Local: var local } => !this._shared.Contains(local) && !local.IsReference,
      IrFieldLoad load => this.IsSteady(load.Target),
      IrConvert conversion => this.IsSteady(conversion.Operand),
      _ => place is IrGlobalRef or IrConst or IrStrConst or IrConstRef
    };

    /// <summary>Whether a block leaves a map as it is, and the places its map and its key are read from.</summary>
    private bool Keeps(IrBlock block, KeyTest test, IrLocal? held) => !IrTree.Nodes(block).Any(node => node is IrLambda) && !this.MayChange(block, test.Map.Type, true, false)
      && this.IsLeft(test.Map, block) && this.IsLeft(test.Key, block) && !(held is not null && Writes(block, held));

    /// <summary>Whether a block gives no variable, field or global a place is read through another value.</summary>
    private bool IsLeft(IrExpr place, IrBlock block) => place switch {
      IrLocalRef { Local: var local } => !Writes(block, local),
      IrFieldLoad load => this.IsLeft(load.Target, block) && !this.MayAssign(block, load.Field, null),
      IrConvert conversion => this.IsLeft(conversion.Operand, block),
      IrGlobalRef { Global: var global } => !this.MayAssign(block, null, global),
      _ => true
    };

    /// <summary>
    /// The statements of a branch, those in it as well, up to the first that may change the map, its place or the key,
    /// as blocks that change none: the operands of the statement that does are evaluated in front of the change.
    /// </summary>
    /// <param name="statements">The branch.</param>
    /// <param name="test">The condition.</param>
    /// <param name="held">A variable that stands for the value.</param>
    /// <param name="kept">What the key is known in.</param>
    /// <param name="last">The change behind them, where it is an operation on a map.</param>
    /// <returns>Whether the whole branch keeps the map.</returns>
    private bool Follow(IReadOnlyList<IrStmt> statements, KeyTest test, IrLocal? held, List<IrBlock> kept, List<IrCollection> last) {
      foreach (var statement in statements) {
        var block = new IrBlock([statement]);
        if (this.Keeps(block, test, held)) {
          kept.Add(block);
          continue;
        }

        IrBlock Evaluated(params IEnumerable<IrExpr> operands) => new([.. operands.Select(operand => new IrExprStmt(operand))]);
        switch (statement) {
          case IrBlock inner:
            this.Follow(inner.Statements, test, held, kept, last);
            break;
          case IrIf conditional when Evaluated(conditional.Condition) is var condition && this.Keeps(condition, test, held):
            kept.Add(condition);
            this.Follow(conditional.Then.Statements, test, held, kept, last);
            this.Follow(conditional.Else?.Statements ?? [], test, held, kept, last);
            break;
          case IrExprStmt { Expression: IrCollection change } when Evaluated(change.Arguments) is var operands && this.Keeps(operands, test, held):
            kept.Add(operands);
            last.Add(change);
            break;
          case IrAssign assignment when Evaluated(assignment.Value) is var value && this.Keeps(value, test, held):
            kept.Add(value);
            break;
        }

        return false;
      }

      return true;
    }

    /// <summary>The reads of the value of a key a branch has in front of any change.</summary>
    private IReadOnlyList<IrExpr> ReadsOf(IReadOnlyList<IrStmt> branch, KeyTest test, IrLocal? held) {
      if (test.Map.Type.Kind != IrTypeKind.Map || !this.IsSteady(test.Map) || !this.IsSteady(test.Key) || (held is not null && this._shared.Contains(held)))
        return [];

      var kept = new List<IrBlock>();
      this.Follow(branch, test, held, kept, []);
      var reads = kept.SelectMany(IrTree.Nodes).Where(node => this.IsValueOf(node, test)).ToList();
      if (reads.Count == 0)
        return reads;

      // A node the branch has at a second place too is not known there.
      var all = IrTree.Nodes(new IrBlock(branch)).GroupBy(node => node, ReferenceEqualityComparer.Instance).ToDictionary(group => group.Key!, group => group.Count(), ReferenceEqualityComparer.Instance);
      return [.. reads.GroupBy(node => node, ReferenceEqualityComparer.Instance).Where(group => group.Count() == all[group.Key!]).Select(group => (IrExpr)group.Key!)];
    }

    private bool HasReads(IReadOnlyList<IrStmt> branch, KeyTest test) => this.ReadsOf(branch, test, null).Count > 0;

    /// <summary>Lets a name stand for the reads of a branch; gives those it stands for.</summary>
    private IReadOnlyList<IrExpr> Answer(IReadOnlyList<IrStmt> branch, KeyTest test, GoIdent value, IrLocal? held) {
      var reads = this.ReadsOf(branch, test, held);
      foreach (var read in reads)
        this._found[read] = value;

      return reads;
    }

    /// <summary>Remembers the insertions of the key where it is known to be absent; gives them.</summary>
    private IReadOnlyList<IrExpr> Insertions(IReadOnlyList<IrStmt> branch, KeyTest test) {
      var last = new List<IrCollection>();
      if (!test.Inserts && this.IsSteady(test.Map) && this.IsSteady(test.Key))
        this.Follow(branch, test, null, [], last);

      last.RemoveAll(change => change.Op != IrCollectionOp.MapAdd || !IsSame(change.Arguments[0], test.Map) || !IsSame(change.Arguments[1], test.Key));
      this._missing.UnionWith(last);
      return last;
    }

    /// <summary>Whether an expression is the value Go gives for a missing key.</summary>
    private static bool IsZeroValue(IrExpr value) => IsZero(value) || value is IrNull or IrNone or IrStructDefault or IrStrConst { Value: "" };

    /// <summary>Whether a choice is the value of a key, or zero where it is absent: Go's <c>m[k]</c>.</summary>
    private bool IsLookup(IrConditional choice) => this.KeyTestOf(choice.Condition) is { Inserts: false } test && !choice.Type.IsBigInt
      && (test.IsPresent ? (choice.WhenTrue, choice.WhenFalse) : (choice.WhenFalse, choice.WhenTrue)) is var (present, absent) && this.IsValueOf(present, test) && IsZeroValue(absent);

    /// <summary>
    /// The condition of a choice, with the clause that looks its key up: the arm where the key is present reads the
    /// value the lookup found. Any other condition has no clause.
    /// </summary>
    /// <param name="choice">The choice.</param>
    /// <param name="arms">Writes the arms.</param>
    /// <returns>The clause, the condition and the arms.</returns>
    private (GoStmt? Clause, GoExpr Condition, T Arms) Chosen<T>(IrConditional choice, System.Func<T> arms) {
      if (this.KeyTestOf(choice.Condition) is not { Inserts: false } test)
        return (null, this.Expression(choice.Condition), arms());

      IReadOnlyList<IrStmt> present = [new IrExprStmt(test.IsPresent ? choice.WhenTrue : choice.WhenFalse)];
      var operands = this.MapOperands(test.Operation);
      var isRead = this.HasReads(present, test);
      var value = Name(isRead ? this.Fresh("value") : "_");
      var ok = Name(this._ok ??= this.Fresh("ok"));
      var answered = this.Answer(present, test, value with { Type = test.Map.Type.Element }, null);
      var written = arms();
      foreach (var node in answered)
        this._found.Remove(node);

      return (new GoAssign([value, ok], ":=", [new GoIndex(operands[0], operands[1])]), test.IsPresent ? ok : new GoUnary("!", ok) { Type = IrType.Bool }, written);
    }

  }

}
