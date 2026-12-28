using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.Analysis.Relational;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// The part of O0008 the JVM backend runs (#3666): a comparison with the length of a local array or list that is always
/// the same is its constant, and the backend writes only the side that runs. A store into a JavaScript array appends
/// where the index is the length, and one into a typed array is ignored outside; both ask at every store.
/// <para>
/// The analyses know variables, no lengths. They look at a copy of the function in which each length is a variable of
/// its own: it is written where the array or list is, and every read of the length reads it. An append behind
/// <c>index == length</c> is first assumed never to run. If each such test is then decided, the assumption holds: the first
/// append that ran would need a test that is true while none has run before. Otherwise the open ones count and everything
/// is asked again.
/// </para>
/// </summary>
internal sealed class JvmKnownLengths {

  /// <summary>The most statements an analysis visits in a function; behind it the function stays as it is.</summary>
  private const long Budget = 20_000;

  /// <summary>How often assumptions are dropped one by one before all of them are.</summary>
  private const int Rounds = 4;

  /// <summary>What the name of the variable of a length begins with, which no name of a source does.</summary>
  private const string Prefix = "#length ";

  private static readonly ValueRange _range = new(0, int.MaxValue);

  /// <summary>The operations that read a list or write an element of it.</summary>
  private static readonly HashSet<IrCollectionOp> _keepLength = [
    IrCollectionOp.ListCount,
    IrCollectionOp.ListGet,
    IrCollectionOp.ListSet,
    IrCollectionOp.ListContains,
    IrCollectionOp.ListIndexOfEquals,
    IrCollectionOp.ListIndexOfStrict,
    IrCollectionOp.ListIncludesSameValueZero,
    IrCollectionOp.ListCopyToArray
  ];

  /// <summary>The variables whose length is known by a variable of its own, and that variable.</summary>
  private readonly Dictionary<IrLocal, IrLocal> _lengths;

  /// <summary>The tests in front of an append that may be true.</summary>
  private readonly HashSet<IrStmt> _open = new(ReferenceEqualityComparer.Instance);

  /// <summary>The tests in front of an append assumed never to be true.</summary>
  private readonly HashSet<IrIf> _assumed = new(ReferenceEqualityComparer.Instance);

  /// <summary>The lists whose appends are assumed never to run where the copy is written.</summary>
  private readonly Stack<IrLocal> _full = new();

  /// <summary>The comparisons of the statement at hand and what they are in the copy; <see langword="null"/> where they are not asked for.</summary>
  private List<(IrBinary Comparison, IrBinary Copy)>? _asked;

  /// <summary>Every comparison with a length, what it is in the copy and where.</summary>
  private readonly List<(IrBinary Comparison, IrBinary Copy, ProgramPoint Point)> _questions = [];

  /// <summary>What the function does with its lists, and the number of the statement being copied.</summary>
  private readonly Uses _uses;
  private int _number;

  private JvmKnownLengths(IEnumerable<IrLocal> locals, Uses uses) {
    this._lengths = locals.ToDictionary(local => local, local => new IrLocal(Prefix + local.Name, IrType.I32));
    this._uses = uses;
  }

  /// <summary>The module without the comparisons that are always the same.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    var unchanged = Unchanged(module);
    var functions = module.Functions.Select(function => Rewritten(function, unchanged)).ToList();
    return functions.Zip(module.Functions).All(pair => ReferenceEquals(pair.First, pair.Second)) ? module : module with { Functions = functions };
  }

  // --------------------------------------------------------- Which lengths are known

  /// <summary>
  /// What a function does with its lists beyond reading them and writing their elements. Statements are counted in the
  /// order they stand in: only a loop runs one again that stands before another.
  /// </summary>
  private sealed class Uses {

    /// <summary>
    /// The variables something else may know the value of, or that hold a list made elsewhere, and the statement from which on: that of
    /// the use, or the outermost loop around it the variable is declared in front of.
    /// </summary>
    public Dictionary<IrLocal, int> Shared { get; } = [];

    /// <summary>The variables whose list is appended to or returned.</summary>
    public HashSet<IrLocal> Changed { get; } = [];

    private readonly IReadOnlyDictionary<string, HashSet<int>> _unchanged;

    /// <summary>The loops around the statement at hand, by their numbers, and how many of them were around the declaration of a variable.</summary>
    private readonly List<int> _loops = [];
    private readonly Dictionary<IrLocal, int> _declared = [];
    private int _number;

    /// <summary>The uses in a function.</summary>
    /// <param name="function">The function.</param>
    /// <param name="unchanged">The parameters each function leaves as they are.</param>
    public Uses(IrFunction function, IReadOnlyDictionary<string, HashSet<int>> unchanged) {
      this._unchanged = unchanged;
      this.Block(function.Body);
      foreach (var bound in IrReferences.Bound(function))
        this.Shared[bound] = 0;
    }

    /// <summary>Whether a variable is not shared where a statement runs.</summary>
    /// <param name="local">The variable.</param>
    /// <param name="number">The number of the statement.</param>
    /// <returns><see langword="true"/> in front of the first such use.</returns>
    public bool IsOwn(IrLocal local, int number) => !this.Shared.TryGetValue(local, out var from) || number < from;

    private void Share(IrLocal local) {
      var around = this._declared.GetValueOrDefault(local);
      var from = this._loops.Count > around ? this._loops[around] : this._number;
      this.Shared[local] = this.Shared.TryGetValue(local, out var before) ? Math.Min(before, from) : from;
    }

    private void Block(IrBlock block) {
      foreach (var statement in block.Statements)
        this.Statement(statement);
    }

    private void Statement(IrStmt statement) {
      ++this._number;
      if (statement is IrDeclare { Local: var declared })
        this._declared.TryAdd(declared, this._loops.Count);

      var isLoop = statement is IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence;
      if (isLoop)
        this._loops.Add(this._number);

      this.Parts(statement);
      if (isLoop)
        this._loops.RemoveAt(this._loops.Count - 1);
    }

    private void Parts(IrStmt statement) {
      switch (statement) {
        case IrBlock inner:
          this.Block(inner);
          return;
        case IrReturn { Value: IrLocalRef returned }:
          this.Changed.Add(returned.Local);
          return;
        case var _ when Grown(statement) is { } grown:
          this.Changed.Add(grown);
          this.Behind(((IrExprStmt)statement).Expression);
          return;
        case IrDeclare { Initializer: null }:
          return;
        case IrDeclare { Initializer: { } value } declaration when declaration.Local.Type.IsList && !IsMade(value):
          this.Share(declaration.Local);
          break;
        case IrAssign assignment when assignment.Local.Type.IsList && !IsMade(assignment.Value):
          this.Share(assignment.Local);
          break;
        case IrForEachCollection { Collection: IrLocalRef } loop:
          this.Bound(loop.Element, loop.Value);
          this.Block(loop.Body);
          return;
        case IrForEachCollection loop:
          this.Bound(loop.Element, loop.Value);
          break;
        case IrForEachSequence loop:
          this.Bound(loop.Element);
          break;
      }

      foreach (var expression in IrTree.Expressions(statement))
        this.Expression(expression);
      foreach (var block in IrTree.Blocks(statement))
        this.Block(block);
    }

    private void Bound(params IrLocal?[] locals) {
      foreach (var local in locals.OfType<IrLocal>())
        this.Share(local);
    }

    /// <summary>The uses in the operands behind the list an operation is on.</summary>
    private void Behind(IrExpr operation) {
      foreach (var operand in IrTree.Operands(operation).Skip(1))
        this.Expression(operand);
    }

    private void Expression(IrExpr expression) {
      switch (expression) {
        case IrLocalRef { Type.IsList: true } mention:
          this.Share(mention.Local);
          return;
        case IrLambda lambda:
          this.Bound([.. lambda.Captures]);
          return;
        case IrBind bind:
          this.Share(bind.Local);
          break;
        case IrCollection { Arguments: [IrLocalRef, ..] } operation when _keepLength.Contains(operation.Op):
          this.Behind(expression);
          return;
        case IrCall call:
          var kept = this._unchanged.GetValueOrDefault(call.Function);
          for (var index = 0; index < call.Arguments.Count; ++index)
            if (call.Arguments[index] is not IrLocalRef || kept?.Contains(index) != true)
              this.Expression(call.Arguments[index]);

          return;
      }

      foreach (var operand in IrTree.Operands(expression))
        this.Expression(operand);
    }

  }

  /// <summary>Whether an expression makes a list nothing else knows.</summary>
  private static bool IsMade(IrExpr value) => value is IrCollection { Op: IrCollectionOp.ListNew or IrCollectionOp.ListOf or IrCollectionOp.ListFromArray };

  /// <summary>The parameters of each function whose list it only reads and writes the elements of, by their positions: first all of them, then without those that are not until none is left.</summary>
  private static Dictionary<string, HashSet<int>> Unchanged(IrModule module) {
    var kept = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
    foreach (var function in module.Functions)
      kept[function.Name] = [.. Enumerable.Range(0, function.Parameters.Count).Where(index => function.Parameters[index].Type.IsList)];

    var asked = module.Functions.Where(function => kept[function.Name].Count > 0).ToList();
    bool dropped;
    do {
      dropped = false;
      foreach (var function in asked) {
        var uses = HasBlockValue(function) ? null : new Uses(function, kept);
        dropped |= kept[function.Name].RemoveWhere(index => uses is null || uses.Shared.ContainsKey(function.Parameters[index]) || uses.Changed.Contains(function.Parameters[index])) > 0;
      }
    } while (dropped);

    return kept;
  }

  private static bool HasBlockValue(IrFunction function) => IrTree.Nodes(function.Body).Any(node => node is IrBlockValue);

  /// <summary>The variable whose length an expression is.</summary>
  private static IrLocal? Measured(IrExpr expression) => expression switch {
    IrArrayLength { Array: IrLocalRef array } => array.Local,
    IrCollection { Op: IrCollectionOp.ListCount, Arguments: [IrLocalRef list] } => list.Local,
    _ => null
  };

  private static IrFunction Rewritten(IrFunction function, IReadOnlyDictionary<string, HashSet<int>> unchanged) {
    var measured = IrTree.Nodes(function.Body).OfType<IrBinary>().Where(binary => IsComparison(binary.Op)).SelectMany(IrTree.Nodes).Select(Measured).OfType<IrLocal>().ToHashSet();
    if (measured.Count == 0 || HasBlockValue(function))
      return function;

    // A list that is a parameter has other names in the callers.
    measured.RemoveWhere(local => local.Type.IsList && function.Parameters.Contains(local));
    return measured.Count > 0 && new JvmKnownLengths(measured, new(function, unchanged)).Decided(function) is { Count: > 0 } decided ? function with { Body = Block(function.Body, decided) } : function;
  }

  // --------------------------------------------------------- The copy

  private IrBlock Copy(IrBlock block) {
    var statements = new List<IrStmt>();
    var asked = new List<(IrBinary Comparison, IrBinary Copy, int Index)>();
    foreach (var statement in block.Statements) {
      ++this._number;
      this._asked = statement is IrWhile or IrDoWhile or IrFor or IrTry || IrTree.Expressions(statement).Any(expression => TreeDataflow<ValueRange>.Writes(expression).Count > 0) ? null : [];
      var expressions = IrTree.Expressions(statement).Select(this.Copy).ToList();
      asked.AddRange((this._asked ?? []).Select(question => (question.Comparison, question.Copy, statements.Count)));
      statements.Add(statement switch {
        IrBlock inner => this.Copy(inner),
        IrIf append when this.IsAssumed(append, out var list) => this.Assumed(append, expressions, list),
        _ => IrTree.With(statement, expressions, [.. IrTree.Blocks(statement).Select(this.Copy)])
      });
      statements.AddRange(this.Written(statement));
    }

    var copy = new IrBlock(statements);
    this._questions.AddRange(asked.Select(question => (question.Comparison, question.Copy, new ProgramPoint(copy, question.Index))));
    return copy;
  }

  /// <summary>Whether a statement appends to a list where an index is its length, and is assumed never to.</summary>
  private bool IsAssumed(IrIf statement, out IrLocal list) {
    list = statement.Condition is IrBinary { Op: IrBinaryOp.Equal } test ? Measured(test.Right) ?? Measured(test.Left)! : null!;
    var tested = list;
    return tested is not null && this._lengths.ContainsKey(tested) && !this._open.Contains(statement) && statement.Then.Statements.Any(inner => Grown(inner) == tested);
  }

  private IrIf Assumed(IrIf statement, IReadOnlyList<IrExpr> expressions, IrLocal list) {
    this._assumed.Add(statement);
    this._full.Push(list);
    var then = this.Copy(statement.Then);
    this._full.Pop();
    return new(expressions[0], then, statement.Else is { } otherwise ? this.Copy(otherwise) : null);
  }

  /// <summary>The list a statement appends an element to, or inserts one into.</summary>
  private static IrLocal? Grown(IrStmt statement)
    => statement is IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd or IrCollectionOp.ListInsert, Arguments: [IrLocalRef list, ..] } } ? list.Local : null;

  private IrExpr Copy(IrExpr expression) {
    if (Measured(expression) is { } measured && this._lengths.TryGetValue(measured, out var length) && this._uses.IsOwn(measured, this._number))
      return new IrLocalRef(length);

    // The analyses know no constants of the module.
    if (expression is IrConstRef { Constant: { Type.IsInteger: true, Values: [var value] } })
      return new IrConst(expression.Type, value);

    // A closure runs elsewhere; what it captures has no length here.
    if (expression is IrLambda)
      return expression;

    var operands = IrTree.Operands(expression);
    var copies = operands.Select(this.Copy).ToList();
    var copy = copies.Zip(operands).All(pair => ReferenceEquals(pair.First, pair.Second)) ? expression : IrTree.With(expression, copies);
    if (expression is IrBinary comparison && IsComparison(comparison.Op) && IrTree.Nodes(copy).Any(node => node is IrLocalRef read && IsLength(read)))
      this._asked?.Add((comparison, (IrBinary)copy));

    return copy;
  }

  /// <summary>What a statement does to the lengths, as statements behind it.</summary>
  private IEnumerable<IrStmt> Written(IrStmt statement) {
    switch (statement) {
      case IrDeclare declaration when this._lengths.TryGetValue(declaration.Local, out var length):
        return [new IrDeclare(length, declaration.Initializer is { } value ? this.LengthOf(value) : null)];
      case IrAssign assignment when this._lengths.TryGetValue(assignment.Local, out var length):
        return [new IrDeclare(length, this.LengthOf(assignment.Value))];
      case var _ when Grown(statement) is { } grown && this._lengths.TryGetValue(grown, out var length) && !this._full.Contains(grown):
        // A list never has more elements than an i32 counts.
        return [new IrAssign(length, new IrBinary(IrBinaryOp.AddChecked, new IrLocalRef(length), new IrConst(IrType.I32, 1)))];
      default:
        return [];
    }
  }

  /// <summary>
  /// The length of the array or list an expression makes; <see langword="null"/> where it is not known. That of an array
  /// another variable holds is not: the array may be <c>null</c>, and a comparison of its length has to trap then.
  /// </summary>
  private IrExpr? LengthOf(IrExpr value) => value switch {
    IrNewArray { Length: { Type: var type } count } when type == IrType.I32 && IrTree.Nodes(count).All(node => node is IrConst or IrConstRef or IrLocalRef or IrBinary or IrUnary or IrConvert || Measured(node) is not null) => this.Copy(count),
    IrCollection { Op: IrCollectionOp.ListNew } => new IrConst(IrType.I32, 0),
    IrCollection { Op: IrCollectionOp.ListOf } list => new IrConst(IrType.I32, list.Arguments.Count),
    IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } array => new IrConst(IrType.I32, array.Arguments.Count),
    IrCollection { Op: IrCollectionOp.ListFromArray, Arguments: [var array] } => this.LengthOf(array),
    IrCollection { Op: IrCollectionOp.ListCopyToArray, Arguments: [IrLocalRef list] } when this._lengths.TryGetValue(list.Local, out var length) && this._uses.IsOwn(list.Local, this._number) => new IrLocalRef(length),
    _ => null
  };

  // --------------------------------------------------------- The answers

  /// <summary>The comparisons of a function that are always the same, and what they are.</summary>
  private Dictionary<IrExpr, bool> Decided(IrFunction function) {
    try {
      for (var round = 0; ; ++round) {
        var answers = this.Answers(function);
        // A test the analyses do not reach stands behind one that is never true; nothing appends there.
        var open = this._assumed.Where(statement => round >= Rounds || !answers.TryGetValue(statement.Condition, out var answer) || answer is Truth.True or Truth.Unknown).ToList();
        if (open.Count == 0)
          return answers.Where(answer => answer.Value is Truth.True or Truth.False).ToDictionary(answer => answer.Key, answer => answer.Value == Truth.True, (IEqualityComparer<IrExpr>)ReferenceEqualityComparer.Instance);

        this._open.UnionWith(open);
      }
    } catch (FactBudgetException) {
      return [];
    }
  }

  /// <summary>What each comparison is in a new copy of the function; <see langword="null"/> where nothing reaches it.</summary>
  private Dictionary<IrExpr, Truth?> Answers(IrFunction function) {
    this._number = 0;
    this._questions.Clear();
    this._assumed.Clear();
    var copy = function with {
      Body = this.Copy(function.Body),
      Parameters = [.. function.Parameters, .. function.Parameters.Where(this._lengths.ContainsKey).Select(parameter => this._lengths[parameter])]
    };
    var (ranges, relations) = (new RangeAnalysis(copy, Budget), new RelationalAnalysis(copy, Budget));
    var answers = new Dictionary<IrExpr, Truth?>(ReferenceEqualityComparer.Instance);
    foreach (var (comparison, asked, point) in this._questions) {
      Truth? answer = ranges.StateAt(point) is null ? null : this.Answer(asked, point, ranges, relations);
      // One node may stand in several places of the function.
      answers[comparison] = answers.TryGetValue(comparison, out var before) && before is { } other && answer != other ? answer is null ? other : Truth.Unknown : answer;
    }

    return answers;
  }

  private Truth Answer(IrBinary comparison, ProgramPoint point, RangeAnalysis ranges, RelationalAnalysis relations) {
    var reads = IrTree.Nodes(comparison).OfType<IrLocalRef>().ToList();
    // A length compared with itself is equal, but that of null traps.
    if (reads.Where(IsLength).GroupBy(read => read.Local).Any(group => group.Count() > 1) || !reads.All(read => ranges.Layout.Defined(read.Local, point))
        || !IrPurity.IsTrapFree(comparison) || !IrPurity.IsSideEffectFree(comparison)
        || this.Wide(comparison.Left, point, ranges) is not { } left || this.Wide(comparison.Right, point, ranges) is not { } right)
      return Truth.Unknown;

    var wide = new IrBinary(comparison.Op, left, right);
    return ranges.Decide(wide, point) is var answer && answer != Truth.Unknown ? answer : relations.Decide(wide, point);
  }

  private static bool IsLength(IrLocalRef read) => read.Local.Name.StartsWith(Prefix, StringComparison.Ordinal);

  /// <summary>An integer without the conversions that keep it, as an <c>i64</c>; <see langword="null"/> for one that may be none.</summary>
  private IrExpr? Wide(IrExpr expression, ProgramPoint point, RangeAnalysis ranges) {
    while (expression is IrConvert { Operand: { Type.IsInteger: true } operand } && ValueRange.Of(expression.Type).Covers(operand is IrLocalRef read && IsLength(read) ? _range : ranges.At(operand, point)))
      expression = operand;

    return !expression.Type.IsInteger || !ValueRange.Of(IrType.I64).Covers(ValueRange.Of(expression.Type)) ? null : expression.Type == IrType.I64 ? expression : new IrConvert(IrType.I64, expression);
  }

  private static bool IsComparison(IrBinaryOp op) => op is >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual;

  // --------------------------------------------------------- The function without them

  private static IrBlock Block(IrBlock block, Dictionary<IrExpr, bool> decided) {
    var statements = block.Statements.Select(statement => Statement(statement, decided)).ToList();
    return Same(statements, block.Statements) ? block : new(statements) { Origins = block.Origins };
  }

  private static IrStmt Statement(IrStmt statement, Dictionary<IrExpr, bool> decided) {
    switch (statement) {
      case IrBlock inner:
        return Block(inner, decided);
      case IrIf choice when decided.TryGetValue(choice.Condition, out var holds):
        return Block(holds ? choice.Then : choice.Else ?? new IrBlock([]), decided);
    }

    var (expressions, blocks) = (IrTree.Expressions(statement), IrTree.Blocks(statement));
    var written = expressions.Select(expression => Expression(expression, decided)).ToList();
    var bodies = blocks.Select(block => Block(block, decided)).ToList();
    return Same(written, expressions) && Same(bodies, blocks) ? statement : IrTree.With(statement, written, bodies);
  }

  private static IrExpr Expression(IrExpr expression, Dictionary<IrExpr, bool> decided) {
    if (decided.TryGetValue(expression, out var value))
      return new IrConst(IrType.Bool, value ? 1 : 0);
    if (expression is IrConditional choice && decided.TryGetValue(choice.Condition, out var holds))
      return Expression(holds ? choice.WhenTrue : choice.WhenFalse, decided);

    var operands = IrTree.Operands(expression);
    var written = operands.Select(operand => Expression(operand, decided)).ToList();
    return Same(written, operands) ? expression : IrTree.With(expression, written);
  }

  private static bool Same<T>(IReadOnlyList<T> left, IReadOnlyList<T> right) where T : class
    => left.Zip(right).All(pair => ReferenceEquals(pair.First, pair.Second));

}
