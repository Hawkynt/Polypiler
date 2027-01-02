using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// The largest dividend of each remainder of a method by a constant, where it is never negative. A sum of two
/// remainders is below twice the divisor, so that a subtraction takes the place of the division HotSpot multiplies for.
/// Unlike <see cref="JvmValueBounds"/>, which has one bound of a local for the whole method, this asks what holds in
/// front of the statement: <c>a += b; a %= 65521;</c> leaves <c>a</c> below 65,521 for the next pass.
/// </summary>
internal sealed class JvmDividends {

  /// <summary>The most statements the analysis visits in a method; behind it nothing is known.</summary>
  private const long Budget = 20_000;

  private readonly Dictionary<IrExpr, ulong> _largest = new(ReferenceEqualityComparer.Instance);

  /// <summary>Nothing is known of any remainder.</summary>
  public JvmDividends() { }

  /// <summary>Finds the remainders of a method.</summary>
  /// <param name="parameters">The parameters.</param>
  /// <param name="locals">The locals.</param>
  /// <param name="body">The body, which writes every local but those a closure or a pointer leads to alone.</param>
  /// <param name="budget">The most statements an analysis visits.</param>
  public JvmDividends(IReadOnlyList<IrLocal> parameters, IReadOnlyList<IrLocal> locals, IrBlock body, long budget = Budget) {
    var nodes = IrTree.Nodes(body).ToList();
    if (!nodes.Any(node => DivisorOf(node) is not null) || nodes.Any(node => node is IrBlockValue or IrRef))
      return;

    // The first knows `i % 16` of an index below 4 to be below 4. The second has the whole range of each remainder from
    // the first pass of a loop on: a sum that grows pass by pass is given up before it reaches the divisor.
    foreach (var isWhole in new[] { false, true })
      foreach (var (remainder, largest) in new Walk(isWhole).Of(parameters, locals, body, budget))
        this._largest[remainder] = Math.Min(largest, this._largest.GetValueOrDefault(remainder, ulong.MaxValue));
  }

  /// <summary>The largest dividend of a remainder; <see langword="null"/> where it may be negative or nothing is known.</summary>
  /// <param name="remainder">A remainder of the method.</param>
  /// <returns>The value.</returns>
  public ulong? Of(IrBinary remainder) => this._largest.TryGetValue(remainder, out var largest) ? largest : null;

  /// <summary>Says that a remainder written in the place of another one, as with <c>int</c> for <c>long</c>, has the same dividend.</summary>
  /// <param name="remainder">The remainder of the method.</param>
  /// <param name="other">The one that is written.</param>
  public void Replace(IrBinary remainder, IrBinary other) {
    if (this._largest.TryGetValue(remainder, out var largest))
      this._largest[other] = largest;
  }

  /// <summary>The constant an integer is divided by for its remainder; <see langword="null"/> for any other expression or one not above zero.</summary>
  /// <param name="node">An expression.</param>
  /// <returns>The divisor.</returns>
  public static ulong? DivisorOf(IrExpr node) => node is IrBinary { Op: IrBinaryOp.Remainder, Type.Integral.IsInteger: true, Right: var right }
    && right switch { IrConst constant => constant.Value, IrConstRef { Constant.Type.Integral.IsInteger: true } named => named.Constant.Values[0], _ => (long?)null } is { } value
    && IrOperators.Number(right.Type.Integral, value) is var divisor && divisor > 0 ? (ulong)divisor : null;

  /// <summary>One analysis of a copy of the method, whose divisors are numbers.</summary>
  /// <param name="isWhole">Whether a remainder of what is never negative has every value below the divisor, whatever the dividend is.</param>
  private sealed class Walk(bool isWhole) {

    private readonly List<(IrExpr Remainder, IrExpr? Dividend, ProgramPoint Point)> _questions = [];

    /// <summary>The remainders of the statement that is copied, without a dividend where the state in front of it says nothing of them.</summary>
    private readonly List<(IrExpr Remainder, IrExpr? Dividend)> _here = [];

    public Dictionary<IrExpr, ulong> Of(IReadOnlyList<IrLocal> parameters, IReadOnlyList<IrLocal> locals, IrBlock body, long budget) {
      var largest = new Dictionary<IrExpr, ulong>(ReferenceEqualityComparer.Instance);
      var ranges = new RangeAnalysis(new("", false, IrType.Void, parameters, locals, this.Copy(body)), budget);
      try {
        // One that stands in several places has the largest dividend of them, and none where one of them has none.
        foreach (var place in this._questions.GroupBy(question => question.Remainder, (IEqualityComparer<IrExpr>)ReferenceEqualityComparer.Instance)) {
          var dividends = place.Select(question => Dividend(question.Dividend, question.Point, ranges)).ToList();
          if (dividends.All(dividend => dividend is not null))
            largest[place.Key] = dividends.Max()!.Value;
        }

        return largest;
      } catch (FactBudgetException) {
        return [];
      }
    }

    private static ulong? Dividend(IrExpr? dividend, ProgramPoint point, RangeAnalysis ranges)
      => dividend is not null && IrTree.Nodes(dividend).OfType<IrLocalRef>().All(read => ranges.Layout.Defined(read.Local, point))
        && ranges.At(dividend, point) is { IsEmpty: false } range && range.Min >= 0 && range.Max <= ulong.MaxValue ? (ulong)range.Max : null;

    /// <summary>A block of its own for each place: a point of the analysis is known by its block.</summary>
    private IrBlock Copy(IrBlock block) {
      var asked = new List<(IrExpr Remainder, IrExpr? Dividend, int Index)>();
      var statements = new List<IrStmt>();
      foreach (var statement in block.Statements) {
        var (copy, here) = this.Copy(statement);
        asked.AddRange(here.Select(question => (question.Remainder, question.Dividend, statements.Count)));
        statements.Add(copy);
      }

      var written = new IrBlock(statements);
      this._questions.AddRange(asked.Select(question => (question.Remainder, question.Dividend, new ProgramPoint(written, question.Index))));
      return written;
    }

    private (IrStmt Copy, List<(IrExpr Remainder, IrExpr? Dividend)> Here) Copy(IrStmt statement) {
      if (statement is IrBlock inner)
        return (this.Copy(inner), []);

      var expressions = IrTree.Expressions(statement);
      // The condition of a loop and the filter of a handler run where the state in front of the statement no longer
      // holds, and so does what stands behind a write in the statement itself.
      var isHere = statement is not (IrWhile or IrDoWhile or IrFor or IrTry) && expressions.All(expression => TreeDataflow<ValueRange>.Writes(expression).Count == 0);
      this._here.Clear();
      var written = expressions.Select(expression => this.Copy(expression, isHere)).ToList();
      var here = this._here.ToList();
      return (IrTree.With(statement, written, [.. IrTree.Blocks(statement).Select(this.Copy)]), here);
    }

    private IrExpr Copy(IrExpr expression, bool isHere) {
      // The body of a closure runs elsewhere and is a method of its own.
      if (expression is IrLambda)
        return expression;

      var written = IrTree.Operands(expression).Select(operand => this.Copy(operand, isHere)).ToList();
      if (DivisorOf(expression) is not { } divisor)
        return written.Count == 0 ? expression : IrTree.With(expression, written);

      this._here.Add((expression, isHere ? written[0] : null));
      var type = written[1].Type;
      var remainder = new IrBinary(IrBinaryOp.Remainder, written[0], new IrConst(type, unchecked((long)divisor)));
      // The analysis joins both sides of a choice: 0 to the divisor less one where the dividend is never negative.
      return isWhole ? new IrConditional(new IrConst(IrType.Bool, 1), remainder, new IrConst(type, unchecked((long)(divisor - 1)))) : remainder;
    }

  }

}
