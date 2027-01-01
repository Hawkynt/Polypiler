using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Congruence;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.Analysis.Relational;
using Polypiler.Core.IR;
using Polypiler.Core.Recognize;

namespace Polypiler.Core.Optimize;

/// <summary>
/// The analyses of a function as it is now, answering for the places its expressions are evaluated at. Each runs
/// on the first question that needs it.
/// </summary>
/// <param name="function">The function, every alternative as its chosen part.</param>
internal sealed class FlowFacts(IrFunction function) {

  private readonly Lazy<RangeAnalysis> _ranges = new(() => new RangeAnalysis(function));
  private readonly Lazy<CongruenceAnalysis> _congruences = new(() => new CongruenceAnalysis(function));
  private readonly Lazy<RelationalAnalysis> _relations = new(() => new RelationalAnalysis(function));

  /// <summary>
  /// Whether the analyses see every write of the function: not one a call makes through a reference to a variable, nor
  /// one in the body of a block value.
  /// </summary>
  private readonly bool _isSeen = IrReferences.Bound(function).Count == 0 && !IrBlockValues.Holds(function);

  /// <summary>One step from a block to a statement of it and on to a block of that statement.</summary>
  /// <param name="Statement">The index of the statement.</param>
  /// <param name="Block">The index of the block in <see cref="IrStatements.Blocks"/>; not read at the statement asked for.</param>
  public readonly record struct Step(int Statement, int Block);

  /// <summary>The facts at the expressions a statement evaluates itself.</summary>
  /// <param name="path">The way from the body to the statement.</param>
  /// <returns>The facts.</returns>
  public IRuleFacts At(IReadOnlyList<Step> path) {
    var block = function.Body;
    foreach (var step in path.SkipLast(1))
      block = IrStatements.Blocks(block.Statements[step.Statement])[step.Block];

    var index = path[^1].Statement;
    return new Place(this, block.Statements[index], this._isSeen ? Points(block, index) : []);
  }

  /// <summary>
  /// The points whose facts together hold wherever a statement evaluates its own expressions: the one before it, and
  /// for the condition of a loop the end of what runs before it is evaluated again. None where a <c>continue</c> goes
  /// there past the end, or where an expression is evaluated after a part of the statement ran.
  /// </summary>
  private static IReadOnlyList<ProgramPoint> Points(IrBlock block, int index) {
    var before = new ProgramPoint(block, index);
    return block.Statements[index] switch {
      IrFor loop => [before, ProgramPoint.End(loop.Step)],
      IrWhile loop => Continues(loop.Body) ? [] : [before, ProgramPoint.End(loop.Body)],
      IrDoWhile loop => Continues(loop.Body) ? [] : [ProgramPoint.End(loop.Body)],
      IrTry => [],
      _ => [before]
    };
  }

  private static bool Continues(IrBlock body) => body.Statements.Any(statement => statement is IrContinue
    || statement is not (IrFor or IrWhile or IrDoWhile or IrForEachCollection or IrForEachSequence) && IrStatements.Blocks(statement).Any(Continues));

  private sealed class Place : IRuleFacts {

    private readonly FlowFacts _facts;
    private readonly IReadOnlyList<ProgramPoint> _points;
    private readonly HashSet<IrLocal> _written;

    public Place(FlowFacts facts, IrStmt statement, IReadOnlyList<ProgramPoint> points) {
      this._facts = facts;
      this._points = points;
      this._written = [.. IrStatements.Expressions(statement).SelectMany(IrTree.Nodes).SelectMany(node => node switch {
        IrStep { Target: IrLocalRef target } => (IEnumerable<IrLocal>)[target.Local],
        IrBind bind => [bind.Local],
        IrLambda lambda => lambda.Parameters,
        _ => []
      })];
    }

    public (BigInteger Min, BigInteger Max)? Range(IrExpr value) {
      if (value is IrConst { Type.IsInteger: true } constant)
        return ((BigInteger)IrOperators.Number(constant.Type, constant.Value), (BigInteger)IrOperators.Number(constant.Type, constant.Value));

      if (!value.Type.IsInteger || this.Ask(value, point => this._facts._ranges.Value.At(value, point)) is not { } ranges || ranges.Any(range => range.IsEmpty))
        return null;

      return ((BigInteger)ranges.Min(range => range.Min), (BigInteger)ranges.Max(range => range.Max));
    }

    // A congruence is of the unsigned reading: it holds for a signed value that is not negative, and in either reading for a
    // power of two. A sum, a difference and a product of multiples are ones where they do not leave their type.
    public bool IsMultiple(IrExpr value, BigInteger divisor) {
      if (value is IrConst { Type.IsInteger: true } constant)
        return ((BigInteger)IrOperators.Number(constant.Type, constant.Value) % divisor).IsZero;

      if (this.Range(value) is not { } range)
        return false;

      if ((range.Min.Sign >= 0 || divisor.IsPowerOfTwo) && this.Ask(value, point => this._facts._congruences.Value.At(value, point)) is { } known
        && known.All(fact => !fact.IsUnreachable && fact.IsMultipleOf(divisor)))
        return true;

      return value is IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply } binary && this.Fits(binary)
        && (binary.Op == IrBinaryOp.Multiply
          ? this.IsMultiple(binary.Left, divisor) || this.IsMultiple(binary.Right, divisor)
          : this.IsMultiple(binary.Left, divisor) && this.IsMultiple(binary.Right, divisor));
    }

    private bool Fits(IrBinary binary) {
      if (this.Range(binary.Left) is not { } left || this.Range(binary.Right) is not { } right)
        return false;

      BigInteger[] corners = binary.Op switch {
        IrBinaryOp.Add => [left.Min + right.Min, left.Max + right.Max],
        IrBinaryOp.Subtract => [left.Min - right.Max, left.Max - right.Min],
        _ => [left.Min * right.Min, left.Min * right.Max, left.Max * right.Min, left.Max * right.Max]
      };
      return corners.Min() >= IrOperators.Minimum(binary.Type) && corners.Max() <= IrOperators.Maximum(binary.Type);
    }

    public bool? Decide(IrExpr comparison) {
      var truths = this.Ask(comparison, point => {
        var truth = this._facts._ranges.Value.Decide(comparison, point);
        return truth == Truth.Unknown ? this._facts._relations.Value.Decide(comparison, point) : truth;
      });
      return truths is null || truths.Any(truth => truth != truths[0]) || truths[0] == Truth.Unknown ? null : truths[0] == Truth.True;
    }

    /// <summary>The answers at every point; none for a variable the statement itself writes, or where an analysis gives up.</summary>
    private List<T>? Ask<T>(IrExpr value, Func<ProgramPoint, T> question) {
      if (this._points.Count == 0 || IrTree.Nodes(value).OfType<IrLocalRef>().Any(reference => this._written.Contains(reference.Local)))
        return null;

      try {
        return [.. this._points.Select(question)];
      } catch (Exception exception) when (exception is FactBudgetException or ArgumentException) {
        return null;
      }
    }

  }

}
