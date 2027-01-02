using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Loops;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Optimize.Passes;

/// <summary>
/// O0623, a nest of two loops over consecutive elements as one (#4623): <c>for y &lt; h, for x &lt; w: p[y * w + x]</c>
/// visits the elements 0 to <c>h * w - 1</c> in order, and so does one counter, without the product and without a
/// second loop that starts again for every row.
/// <para>
/// Both loops count from 0 by 1, nothing stands between them, the bounds are constants or variables the nest does
/// not write, and the counters are named in <c>y * w + x</c> only. <c>h * w</c> is known to fit the type of the counters,
/// by the constants or by the intervals of the variables in front of the nest (<see cref="RangeAnalysis"/>), which also
/// have to show that neither is below zero.
/// </para>
/// </summary>
public sealed class LoopNestFlattening : IIrPass {

  /// <inheritdoc/>
  public string Id => "O0623";

  /// <inheritdoc/>
  public string Name => "loop nest flattening";

  /// <inheritdoc/>
  public IrModule Run(IrModule module, Func<IrFunction, bool> scope, Action<string, string> applied) {
    ArgumentNullException.ThrowIfNull(applied);
    return this.Run(module, scope, remark => {
      if (remark is AppliedRemark)
        applied(remark.Site.Function, remark.Site.Position);
    });
  }

  /// <summary>Runs the pass once and reports every nest whose counters make one index: the loop it became, or the first check that refused it.</summary>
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

  /// <summary>A loop that counts a variable of its own from 0 by 1 up to a bound.</summary>
  private sealed record Count(IrLocal Counter, IrExpr Bound, IrFor Loop);

  private sealed class Rewriter(string id, IrFunction function, Action<RewriteRemark> remark) {

    private readonly HashSet<string> _names = [.. function.Parameters.Concat(function.Locals).Select(local => local.Name)];

    /// <summary>The variables a lambda captures or a reference is made of.</summary>
    private readonly HashSet<IrLocal> _shared = IrPassSupport.Shared(function);

    private readonly RangeAnalysis _ranges = new(function);
    private readonly List<IrLocal> _added = [];
    private readonly HashSet<IrLocal> _removed = [];
    private readonly List<int> _position = [];

    public IrFunction Run() {
      var body = this.Block(function.Body);
      if (ReferenceEquals(body, function.Body))
        return function;

      // Another loop may count with the same variable.
      this._removed.ExceptWith(LoopCounters.WrittenOrDeclared(body.Statements));
      return function with { Body = body, Locals = [.. function.Locals.Where(local => !this._removed.Contains(local)), .. this._added] };
    }

    private IrBlock Block(IrBlock block) {
      var statements = new List<IrStmt>();
      var changed = false;
      for (var index = 0; index < block.Statements.Count; ++index) {
        this._position.Add(index + 1);
        if (this.Flattened(block, index) is { } flat) {
          statements.AddRange(flat);
          ++index;
          changed = true;
        } else {
          var statement = block.Statements[index];
          var rebuilt = this.Nested(statement);
          statements.Add(rebuilt);
          changed |= !ReferenceEquals(rebuilt, statement);
        }

        this._position.RemoveAt(this._position.Count - 1);
      }

      return changed ? new IrBlock(statements) : block;
    }

    /// <summary>A statement with the nests in its blocks looked at; an alternative (ADR 0400) keeps both its parts, whose choice legalization makes.</summary>
    private IrStmt Nested(IrStmt statement) {
      if (statement is IrAlternativeStmt)
        return statement;
      if (statement is IrBlock own)
        return this.Block(own);

      var blocks = IrTree.Blocks(statement);
      var rebuilt = blocks.Select(this.Block).ToList();
      return rebuilt.SequenceEqual(blocks, ReferenceEqualityComparer.Instance) ? statement : IrTree.With(statement, IrTree.Expressions(statement), rebuilt);
    }

    /// <summary>The one loop a declaration of a counter and the nest behind it become, or <see langword="null"/>.</summary>
    private IReadOnlyList<IrStmt>? Flattened(IrBlock block, int index) {
      if (CountAt(block.Statements, index) is not { } outer || Inner(outer.Loop.Body) is not { } nest || CountAt(nest.Statements, nest.Index) is not { } inner)
        return null;

      // Only a nest whose body has the index both counters make is one this is about.
      var body = inner.Loop.Body;
      var uses = IrPassSupport.Nodes(body).Count(node => IsIndex(node, outer.Counter, inner));
      if (uses == 0)
        return null;

      var site = new RemarkSite(function.Name, string.Join('.', this._position));
      if (this.Refused(block, index, outer, nest, inner, uses, out var count) is var (reason, detail)) {
        remark(new RefusedRemark(id, site, reason, detail));
        return null;
      }

      var type = outer.Counter.Type;
      var counter = new IrLocal(IrPassSupport.Fresh("index", this._names), type);
      this._added.Add(counter);
      this._removed.UnionWith([outer.Counter, inner.Counter]);
      var statements = new List<IrStmt>();
      if (count is not IrConst) {
        var total = new IrLocal(IrPassSupport.Fresh("count", this._names), type);
        this._added.Add(total);
        statements.Add(new IrDeclare(total, count));
        count = new IrLocalRef(total);
      }

      statements.Add(new IrDeclare(counter, new IrConst(type, 0)));
      statements.Add(new IrFor(new IrBinary(IrBinaryOp.Less, new IrLocalRef(counter), count), Replaced(body, node => IsIndex(node, outer.Counter, inner) ? Index(node.Type, counter) : null),
        new IrBlock([new IrAssign(counter, new IrBinary(IrBinaryOp.Add, new IrLocalRef(counter), LoopCounters.One(type)))])));
      remark(new AppliedRemark(id, site, null, $"one loop over {Text(count is IrConst ? count : ((IrDeclare)statements[0]).Initializer!)} elements"));
      return statements;
    }

    /// <summary>The first check a nest fails; otherwise <see langword="null"/>, and the number of its elements.</summary>
    private (RefusalReason Reason, string Detail)? Refused(IrBlock block, int index, Count outer, (IReadOnlyList<IrStmt> Statements, int Index) nest, Count inner, int uses, out IrExpr count) {
      count = inner.Bound;
      var (y, x) = (outer.Counter, inner.Counter);
      if (outer.Loop.Body.Statements.Count > (ReferenceEquals(nest.Statements, outer.Loop.Body.Statements) ? 2 : 1) || nest.Statements.Count > 2)
        return (RefusalReason.Shape, "something stands between the loops");

      var body = inner.Loop.Body;
      var written = LoopCounters.WrittenOrDeclared(body.Statements).ToHashSet();
      bool IsKept(IrExpr bound) => bound is not IrLocalRef { Local: var local } || !written.Contains(local) && !this._shared.Contains(local) && local != y && local != x;
      if (!IsKept(outer.Bound) || !IsKept(inner.Bound))
        return (RefusalReason.Shape, "a bound changes in the nest");
      if (this._shared.Contains(y) || this._shared.Contains(x) || written.Contains(y) || written.Contains(x))
        return (RefusalReason.Shape, "the body writes a counter");

      // Every use of the index names each counter once; what is left names one alone.
      int Named(IrLocal local) => IrPassSupport.Nodes(body).Count(node => node is IrLocalRef reference && reference.Local == local);
      if (Named(y) != uses || Named(x) != uses)
        return (RefusalReason.Shape, "the body uses a counter alone");
      if (block.Statements.Skip(index + 2).Any(statement => IrClosures.Named(statement).Contains(y)))
        return (RefusalReason.Shape, "the counter is used behind the nest");
      if (body.Statements.Any(Breaks))
        return (RefusalReason.Shape, "a pass may leave the inner loop");

      var point = new ProgramPoint(block, index);
      var (h, w) = (this.RangeOf(outer.Bound, point), this.RangeOf(inner.Bound, point));
      var type = y.Type;
      if (outer.Bound is IrConst && inner.Bound is IrConst)
        // A bound below zero is no pass, as zero is.
        (h, w) = (ValueRange.Of(Int128.Max(h.Min, 0)), ValueRange.Of(Int128.Max(w.Min, 0)));
      else if (h.Min < 0 || w.Min < 0)
        // Two bounds below zero make a product above it.
        return (RefusalReason.Shape, IrOperators.Maximum(type) < h.Max * w.Max ? Overflows(outer, inner) : $"{Text(h.Min < 0 ? outer.Bound : inner.Bound)} may be below zero");

      if (h.Max * w.Max > IrOperators.Maximum(type))
        return (RefusalReason.Shape, Overflows(outer, inner));

      count = outer.Bound is IrConst && inner.Bound is IrConst ? new IrConst(type, unchecked((long)(ulong)(h.Max * w.Max))) : new IrBinary(IrBinaryOp.Multiply, outer.Bound, inner.Bound);
      return null;
    }

    private static string Overflows(Count outer, Count inner) => $"{Text(outer.Bound)} * {Text(inner.Bound)} may overflow";

    private ValueRange RangeOf(IrExpr bound, ProgramPoint point) {
      if (bound is IrConst constant)
        return ValueRange.Of(IrOperators.Number(constant.Type, constant.Value));

      try {
        var range = this._ranges.At(bound, point);
        // Where no run comes to the nest, nothing is known that would make a difference.
        return range.IsEmpty ? ValueRange.Of(bound.Type) : range;
      } catch (FactUnavailableException) {
        return ValueRange.Of(bound.Type);
      }
    }

    /// <summary>The loop a statement of a block and the one behind it are, if it counts from 0 by 1 to a constant or a variable.</summary>
    private static Count? CountAt(IReadOnlyList<IrStmt> statements, int index)
      => index + 1 < statements.Count && statements[index] is IrDeclare { Local: { Type: { IsInteger: true, IsEnum: false, Bits: >= 32 } type } counter, Initializer: IrConst { Value: 0 } }
        && LoopCounters.LoopOf(statements[index + 1], counter) is { } loop && LoopCounters.StepOf(loop.Step.Statements[0]) is { IsUp: true, IsByOne: true }
        && loop.Condition is IrBinary { Op: IrBinaryOp.Less, Left: IrLocalRef { Local: var compared }, Right: var bound } && compared == counter && bound is IrConst or IrLocalRef && bound.Type == type
        ? new(counter, bound, loop) : null;

    /// <summary>Where a block declares the counter of a loop in it: its own first two statements, or those of the one block it is.</summary>
    private static (IReadOnlyList<IrStmt> Statements, int Index)? Inner(IrBlock block) {
      var statements = block.Statements;
      while (statements is [IrBlock only])
        statements = only.Statements;
      for (var index = 0; index + 1 < statements.Count; ++index)
        if (CountAt(statements, index) is not null)
          return (statements, index);

      return statements.OfType<IrBlock>().Select(Inner).FirstOrDefault(found => found is not null);
    }

    /// <summary>
    /// Whether an expression is <c>y * w + x</c>, its operands in any order, in the type of the counters or, where these have
    /// 32 bits, in a wider one or as a floating-point number, which holds every index, too.
    /// </summary>
    private static bool IsIndex(IrExpr node, IrLocal y, Count inner) {
      if (node is not IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.AddChecked } sum || inner.Counter.Type != y.Type)
        return false;

      var isWide = sum.Type != y.Type;
      if (isWide && (y.Type.Bits != 32 || sum.Type.Kind is not (IrTypeKind.I64 or IrTypeKind.U64 or IrTypeKind.F64)))
        return false;

      bool Is(IrExpr value, IrLocal local) => (isWide ? (value as IrConvert)?.Operand : value) is IrLocalRef reference && reference.Local == local;
      bool IsWidth(IrExpr value) => inner.Bound is IrLocalRef { Local: var width } ? Is(value, width)
        : value is IrConst { Type.IsInteger: true } whole ? IrOperators.Number(whole.Type, whole.Value) == IrOperators.Number(inner.Bound.Type, ((IrConst)inner.Bound).Value)
        : ConstantNumbers.Of(value) is { } number && number == (double)IrOperators.Number(inner.Bound.Type, ((IrConst)inner.Bound).Value);
      bool IsRow(IrExpr row) => row is IrBinary { Op: IrBinaryOp.Multiply or IrBinaryOp.MultiplyChecked } product && (Is(product.Left, y) && IsWidth(product.Right) || Is(product.Right, y) && IsWidth(product.Left));
      return IsRow(sum.Left) && Is(sum.Right, inner.Counter) || IsRow(sum.Right) && Is(sum.Left, inner.Counter);
    }

    /// <summary>Whether a statement may leave the loop it stands in, and no loop around that.</summary>
    private static bool Breaks(IrStmt statement) => statement switch {
      IrBreak => true,
      IrSwitch or IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence => false,
      _ => IrTree.Blocks(statement).Any(block => block.Statements.Any(Breaks))
    };

    /// <summary>The counter in the type of an index.</summary>
    private static IrExpr Index(IrType type, IrLocal counter) => type == counter.Type ? new IrLocalRef(counter) : new IrConvert(type, new IrLocalRef(counter));

    private static IrBlock Replaced(IrBlock block, Func<IrExpr, IrExpr?> index) {
      IrExpr Expression(IrExpr expression) => index(expression) ?? (IrTree.Operands(expression) is { Count: > 0 } operands ? IrTree.With(expression, [.. operands.Select(Expression)]) : expression);
      IrBlock Block(IrBlock inner) => new([.. inner.Statements.Select(statement => IrPassSupport.Map(statement, Expression, Block))]);
      return Block(block);
    }

    private static string Text(IrExpr value) => value switch {
      IrConst constant => IrOperators.Number(constant.Type, constant.Value).ToString(System.Globalization.CultureInfo.InvariantCulture),
      IrLocalRef reference => reference.Local.Name,
      IrBinary product => $"{Text(product.Left)} * {Text(product.Right)}",
      _ => value.Type.ToString()
    };

  }

}
