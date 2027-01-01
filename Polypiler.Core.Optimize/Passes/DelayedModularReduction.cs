using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Loops;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Optimize.Passes;

/// <summary>
/// O0624, sums modulo a constant reduced once in many passes of a loop (#4624): <c>s = (s + x) % 65521</c> divides in every
/// pass, although the sum fits its word for thousands of them. The loop becomes one over blocks of passes; in a
/// block the variables are only summed, and behind it each is reduced once.
/// <para>
/// A remainder of a sum is the remainder of the sum of the remainders as long as no sum wraps around and none is below
/// zero. So every update of the variables is a sum, or a product with a constant, of them and of values that are not below
/// zero, and nothing else in the loop names them. How many passes a block may have is computed from the intervals of
/// those values (<see cref="RangeAnalysis"/>): the greatest number for which every partial sum still fits. For Adler-32 in 32
/// bits these are the 5552 of RFC 1950.
/// </para>
/// </summary>
public sealed class DelayedModularReduction : IIrPass {

  /// <summary>The fewest passes of a block; below, the second loop costs what the divisions did.</summary>
  public const int MinimumPasses = 8;

  /// <summary>The most passes of a block that are computed; behind so many, one division more is nothing.</summary>
  public const int MaximumPasses = 1 << 16;

  /// <inheritdoc/>
  public string Id => "O0624";

  /// <inheritdoc/>
  public string Name => "delayed modular reduction";

  /// <inheritdoc/>
  public IrModule Run(IrModule module, Func<IrFunction, bool> scope, Action<string, string> applied) {
    ArgumentNullException.ThrowIfNull(applied);
    return this.Run(module, scope, remark => {
      if (remark is AppliedRemark)
        applied(remark.Site.Function, remark.Site.Position);
    });
  }

  /// <summary>Runs the pass once and reports every counted loop that reduces a sum in each pass: the passes of a block, or the first check that refused it.</summary>
  /// <param name="module">The module.</param>
  /// <param name="scope">Whether the pass looks at a function.</param>
  /// <param name="remark">Receives the remarks.</param>
  /// <returns>The module, the same object when nothing changed.</returns>
  public IrModule Run(IrModule module, Func<IrFunction, bool> scope, Action<RewriteRemark> remark) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(scope);
    ArgumentNullException.ThrowIfNull(remark);
    var changed = false;
    var functions = module.Functions.Select(function => {
      var rewritten = scope(function) ? new Rewriter(this.Id, function, remark).Run() : function;
      changed |= !ReferenceEquals(rewritten, function);
      return rewritten;
    }).ToList();
    return changed ? module with { Functions = functions } : module;
  }

  /// <summary>An update of a variable, <c>v = sum % modulus</c>.</summary>
  /// <param name="Local">The variable.</param>
  /// <param name="Sum">What is reduced.</param>
  /// <param name="Modulus">The constant.</param>
  private sealed record Update(IrLocal Local, IrExpr Sum, IrConst Modulus);

  private sealed class Rewriter(string id, IrFunction function, Action<RewriteRemark> remark) {

    private readonly HashSet<string> _names = [.. function.Parameters.Concat(function.Locals).Select(local => local.Name)];

    /// <summary>The variables a lambda captures or a reference is made of.</summary>
    private readonly HashSet<IrLocal> _shared = IrPassSupport.Shared(function);

    private readonly RangeAnalysis _ranges = new(function);
    private readonly List<IrLocal> _added = [];
    private readonly List<int> _position = [];

    public IrFunction Run() {
      var body = this.Block(function.Body);
      return ReferenceEquals(body, function.Body) ? function : function with { Body = body, Locals = [.. function.Locals, .. this._added] };
    }

    private IrBlock Block(IrBlock block) {
      var statements = new List<IrStmt>();
      var changed = false;
      for (var index = 0; index < block.Statements.Count; ++index) {
        this._position.Add(index + 1);
        var statement = block.Statements[index];
        var made = index > 0 ? this.Blocked(block, index) : null;
        var rebuilt = made is null ? this.Nested(statement) : null;
        statements.AddRange(made ?? [rebuilt!]);
        changed |= made is not null || !ReferenceEquals(rebuilt, statement);
        this._position.RemoveAt(this._position.Count - 1);
      }

      return changed ? new IrBlock(statements) : block;
    }

    /// <summary>A statement with the loops in its blocks looked at; an alternative (ADR 0400) keeps both its parts, whose choice legalization makes.</summary>
    private IrStmt Nested(IrStmt statement) {
      if (statement is IrAlternativeStmt)
        return statement;
      if (statement is IrBlock own)
        return this.Block(own);

      var blocks = IrTree.Blocks(statement);
      var rebuilt = blocks.Select(this.Block).ToList();
      return rebuilt.SequenceEqual(blocks, ReferenceEqualityComparer.Instance) ? statement : IrTree.With(statement, IrTree.Expressions(statement), rebuilt);
    }

    /// <summary>The statements a loop behind the declaration of its counter becomes, or <see langword="null"/>.</summary>
    private IReadOnlyList<IrStmt>? Blocked(IrBlock block, int index) {
      if (block.Statements[index - 1] is not IrDeclare { Local: var counter, Initializer: { } first } || LoopCounters.LoopOf(block.Statements[index], counter) is not { } loop)
        return null;

      var updates = loop.Body.Statements.Select(UpdateOf).OfType<Update>().ToList();
      if (updates.Count == 0)
        return null;

      var site = new RemarkSite(function.Name, string.Join('.', this._position));
      if (this.Refused(block, index, counter, first, loop, updates, out var end, out var passes) is var (reason, detail)) {
        remark(new RefusedRemark(id, site, reason, detail));
        return null;
      }

      var known = Trips(first, end);
      remark(new AppliedRemark(id, site, null, known <= passes ? $"reduced once behind {known} passes" : $"reduced once in {passes} passes"));
      var reductions = updates.Select(update => update.Local).Distinct().Select(local => (IrStmt)new IrAssign(local, new IrBinary(IrBinaryOp.Remainder, new IrLocalRef(local), updates[0].Modulus))).ToList();
      var body = new IrBlock([.. loop.Body.Statements.Select(statement => UpdateOf(statement) is { } update ? new IrAssign(update.Local, update.Sum) : statement)]);
      // So few passes that one block has them all, and at least one.
      if (known > 0 && known <= passes)
        return [new IrFor(loop.Condition, body, loop.Step), .. reductions];

      var type = counter.Type;
      var stop = new IrLocal(IrPassSupport.Fresh("stop", this._names), type);
      this._added.Add(stop);
      var (at, most) = (new IrLocalRef(counter), new IrConst(type, passes));
      // The counter is not below zero and below the end, so neither the difference nor the sum wraps around.
      IrExpr left = new IrBinary(IrBinaryOp.Subtract, end, at);
      return [new IrWhile(loop.Condition, new IrBlock([
        new IrDeclare(stop, new IrConditional(new IrBinary(IrBinaryOp.Less, most, left), new IrBinary(IrBinaryOp.Add, at, most), end)),
        new IrFor(new IrBinary(IrBinaryOp.Less, at, new IrLocalRef(stop)), body, loop.Step),
        .. reductions
      ]))];
    }

    /// <summary>The first check a loop fails; otherwise <see langword="null"/>, its end and the passes a block may have.</summary>
    private (RefusalReason Reason, string Detail)? Refused(IrBlock block, int index, IrLocal counter, IrExpr first, IrFor loop, List<Update> updates, out IrExpr end, out int passes) {
      (end, passes) = (first, 0);
      var variables = updates.Select(update => update.Local).ToHashSet();
      if (updates.Any(update => update.Modulus != updates[0].Modulus || update.Local.Type != updates[0].Local.Type))
        return (RefusalReason.Shape, "the sums are reduced by different constants");

      var statements = loop.Body.Statements;
      if (statements.Any(Leaves) || IrBodies.Statements(function.Body).Any(statement => statement is IrTry))
        return (RefusalReason.Effects, "the loop may be left with a sum that is not reduced");
      if (updates.SelectMany(update => TreeDataflow<ValueRange>.Writes(update.Sum)).Any(variables.Contains)
        || LoopCounters.WrittenOrDeclared([.. statements.Where(statement => UpdateOf(statement) is null)]).Any(variables.Contains))
        return (RefusalReason.Shape, "a reduced value is used in the loop");
      if (variables.Overlaps(this._shared) || this._shared.Contains(counter)
        || statements.Any(statement => UpdateOf(statement) is null && IrClosures.Named(statement).Any(variables.Contains)) || IrClosures.Named(new IrExprStmt(loop.Condition)).Any(variables.Contains))
        return (RefusalReason.Shape, "a reduced value is used in the loop");

      var written = LoopCounters.WrittenOrDeclared(statements).ToHashSet();
      if (loop.Condition is not IrBinary { Op: IrBinaryOp.Less, Left: IrLocalRef { Local: var compared }, Right: var bound } || compared != counter || bound.Type != counter.Type
        || counter.Type is not { IsInteger: true, IsEnum: false, Bits: >= 32 } || LoopCounters.StepOf(loop.Step.Statements[0]) is not { IsUp: true, IsByOne: true } || written.Contains(counter)
        || !IsKept(bound))
        return (RefusalReason.Shape, "the loop does not count by one to an end that stays");

      bool IsKept(IrExpr value) => value switch {
        IrConst => true,
        IrLocalRef { Local: var local } => !written.Contains(local) && !this._shared.Contains(local),
        IrArrayLength { Array: IrLocalRef array } => IsKept(array),
        _ => false
      };
      end = bound;

      var head = new ProgramPoint(block, index);
      if (this.RangeOf(new IrLocalRef(counter), head).Min < 0)
        return (RefusalReason.Shape, "the counter may start below zero");

      var modulus = (Int128)IrOperators.Number(updates[0].Modulus.Type, updates[0].Modulus.Value);
      var bounds = new Dictionary<IrLocal, Int128>();
      foreach (var variable in variables) {
        var start = this.RangeOf(new IrLocalRef(variable), head);
        if (start.Min < 0)
          return (RefusalReason.Shape, "a dividend may be below zero");

        bounds[variable] = Int128.Max(start.Max, modulus - 1);
      }

      // The values that are added, by the statement they are added in, are as great in every pass.
      var terms = new Dictionary<IrExpr, ValueRange>(ReferenceEqualityComparer.Instance);
      var body = block.Statements[index] is IrWhile tested ? tested.Body : loop.Body;
      for (var at = 0; at < statements.Count; ++at)
        if (UpdateOf(statements[at]) is { } update && this.Terms(update.Sum, variables, new ProgramPoint(body, at), terms) is { } problem)
          return (RefusalReason.Shape, problem);

      var greatest = (Int128)IrOperators.Maximum(updates[0].Local.Type);
      var sums = updates.Select(update => update.Sum).ToList();
      for (; passes < MaximumPasses; ++passes) {
        var next = new Dictionary<IrLocal, Int128>(bounds);
        if (updates.Any(update => (next[update.Local] = Greatest(update.Sum, next, terms)) > greatest))
          break;

        bounds = next;
      }

      return passes < MinimumPasses ? (RefusalReason.Profitability, $"the sums fit for {passes} passes; a block has at least {MinimumPasses}") : null;
    }

    /// <summary>Finds the intervals of the values a sum is made of besides the variables; the reason where it is no sum of values not below zero.</summary>
    private string? Terms(IrExpr sum, HashSet<IrLocal> variables, ProgramPoint point, Dictionary<IrExpr, ValueRange> terms) {
      if (sum is IrLocalRef { Local: var local } && variables.Contains(local))
        return null;

      if (IrTree.Nodes(sum).Any(node => node is IrLocalRef inner && variables.Contains(inner.Local))) {
        if (sum is IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.AddChecked } both)
          return this.Terms(both.Left, variables, point, terms) ?? this.Terms(both.Right, variables, point, terms);
        if (sum is IrBinary { Op: IrBinaryOp.Multiply or IrBinaryOp.MultiplyChecked } product && (product.Left is IrConst || product.Right is IrConst))
          return this.Terms(product.Left, variables, point, terms) ?? this.Terms(product.Right, variables, point, terms);

        return "an update is no sum or product with a constant";
      }

      var range = this.RangeOf(sum, point);
      terms[sum] = range;
      return range.Min < 0 ? "a dividend may be below zero" : null;
    }

    /// <summary>The greatest value of a sum, or of a part of it if that is greater: a product with zero is less than what it is of.</summary>
    private static Int128 Greatest(IrExpr sum, Dictionary<IrLocal, Int128> bounds, Dictionary<IrExpr, ValueRange> terms) {
      if (terms.TryGetValue(sum, out var range))
        return range.Max;
      if (sum is IrLocalRef reference)
        return bounds[reference.Local];

      var binary = (IrBinary)sum;
      var (left, right) = (Greatest(binary.Left, bounds, terms), Greatest(binary.Right, bounds, terms));
      return binary.Op is IrBinaryOp.Add or IrBinaryOp.AddChecked ? left + right : Int128.Max(Int128.Max(left, right), left * right);
    }

    private ValueRange RangeOf(IrExpr value, ProgramPoint point) {
      try {
        var range = this._ranges.At(value, point);
        // Where no run comes to the loop, nothing is known that would make a difference.
        return range.IsEmpty ? ValueRange.Of(value.Type) : range;
      } catch (Exception exception) when (exception is FactUnavailableException or FactBudgetException) {
        return ValueRange.Of(value.Type);
      }
    }

    /// <summary>The update a statement is, or <see langword="null"/>; its variable is one of the sum.</summary>
    private static Update? UpdateOf(IrStmt statement)
      => statement is IrAssign { Local: var local, Value: IrBinary { Op: IrBinaryOp.Remainder, Left: var sum, Right: IrConst modulus } }
        && local.Type is { IsInteger: true, IsEnum: false, Bits: >= 32 } && sum.Type == local.Type && modulus.Type == local.Type && IrOperators.Number(modulus.Type, modulus.Value) > 1
        && IrTree.Nodes(sum).Any(node => node is IrLocalRef reference && reference.Local == local) ? new(local, sum, modulus) : null;

    /// <summary>Whether a statement may leave the loop or a pass, other than by an exception: nothing in the function catches one.</summary>
    private static bool Leaves(IrStmt statement) => statement is IrBreak or IrContinue or IrReturn or IrYield or IrYieldFrom || IrTree.Blocks(statement).Any(block => block.Statements.Any(Leaves));

    /// <summary>The number of passes between two constants, or <see langword="null"/>.</summary>
    private static Int128? Trips(IrExpr first, IrExpr end) => first is IrConst from && end is IrConst to ? (Int128)IrOperators.Number(to.Type, to.Value) - IrOperators.Number(from.Type, from.Value) : null;

  }

}
