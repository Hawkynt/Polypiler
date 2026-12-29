using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>Which rows have their value behind a statement, on every path through it.</summary>
internal sealed partial class RowFill {

  /// <summary>The rows that have their value at a point of the program.</summary>
  /// <param name="Below">The rows below this index have it.</param>
  /// <param name="Single">So have these.</param>
  /// <param name="IsAll">Whether all have it, or the point is never reached.</param>
  /// <param name="Round">The counter of the loop whose body the point lies in.</param>
  /// <param name="IsBelowGiven">Whether every row below the counter has it: an index below 0 traps before it reads one.</param>
  /// <param name="IsRoundGiven">Whether the row of this round has it.</param>
  private readonly record struct Given(int Below, ImmutableHashSet<int> Single, bool IsAll = false, ISymbol? Round = null, bool IsBelowGiven = false, bool IsRoundGiven = false) {

    public bool Has(int row) => this.IsAll || row < this.Below || this.Single.Contains(row);

    /// <summary>The rows, and those from one index to another.</summary>
    public Given With(int from, int to, int? count) {
      var below = from <= this.Below ? Math.Max(this.Below, to) : this.Below;
      var single = from <= this.Below ? this.Single : this.Single.Union(Enumerable.Range(from, to - from));
      while (single.Contains(below))
        single = single.Remove(below++);

      return this with { Below = below, Single = single, IsAll = below >= count };
    }

    /// <summary>The rows that have their value on both of two paths.</summary>
    public Given Meet(Given other) {
      if (this.IsAll)
        return other;

      if (other.IsAll)
        return this;

      var (here, there) = (this, other);
      return this with { Below = Math.Min(this.Below, other.Below), Single = [.. this.Single.Union(other.Single).Where(row => here.Has(row) && there.Has(row))], IsRoundGiven = this.IsRoundGiven && other.IsRoundGiven };
    }

  }

  /// <summary>The rows behind a statement, or <see langword="null"/> where it may read one that is missing, or leave while the array can be reached.</summary>
  private Given? After(StatementSyntax statement, Given given) {
    if (given.IsAll)
      return given;

    switch (statement) {
      case BlockSyntax block:
        foreach (var part in block.Statements) {
          if (this.After(part, given) is not { } next)
            return null;

          given = next;
        }

        return given;
      case IfStatementSyntax branch:
        return this.ReadsGiven(branch.Condition, given) && this.After(branch.Statement, given) is { } then && (branch.Else is { } other ? this.After(other.Statement, given) : given) is { } otherwise
          ? then.Meet(otherwise) : null;
      case ExpressionStatementSyntax { Expression: var expression }:
        return this.AfterValue(expression, given);
      case LocalDeclarationStatementSyntax { Declaration.Variables: var variables }:
        foreach (var variable in variables.Where(variable => variable.Initializer is not null)) {
          if (this.AfterValue(variable.Initializer!.Value, given) is not { } next)
            return null;

          given = next;
        }

        return given;
      case LocalFunctionStatementSyntax:
        return given;
      case ReturnStatementSyntax or ThrowStatementSyntax or ContinueStatementSyntax or BreakStatementSyntax:
        return this.ReadsGiven(statement, given) && this.MayLeave(statement, given) ? given with { IsAll = true } : null;
      case ForStatementSyntax loop when given.Round is null && this.AfterLoop(loop, given) is { } filled:
        return filled;
      default:
        return this.ReadsGiven(statement, given) && statement.DescendantNodesAndSelf().OfType<StatementSyntax>().All(part => this.MayLeave(part, given, statement)) ? given : null;
    }
  }

  /// <summary>The rows behind an expression whose stores into the array are evaluated always, the last one first.</summary>
  private Given? AfterValue(ExpressionSyntax value, Given given) {
    if (value is not AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } store)
      return this.ReadsGiven(value, given) ? given : null;

    if (this.IndexOf(store.Left) is not { } at)
      return this.ReadsGiven(store.Left, given) ? this.AfterValue(store.Right, given) : null;

    if (this.AfterValue(store.Right, given) is not { } behind)
      return null;

    if (given.Round is { } index && this.Is(at, index))
      return behind with { IsRoundGiven = true };

    return Constant(model, at) is >= 0 and var row ? behind.With(row, row + 1, this._count) : null;
  }

  /// <summary>
  /// Whether a statement may end the path it is on: a <c>return</c> or a <c>throw</c> leaves the only name of a
  /// local array behind, and the object whose constructor throws, but not the one whose constructor returns.
  /// A <c>continue</c> behind the store ends a round of the loop that gives the rows; any other jump out of
  /// the statements has to leave the block that declares the array.
  /// </summary>
  private bool MayLeave(StatementSyntax statement, in Given given, SyntaxNode? within = null) {
    switch (statement) {
      case ReturnStatementSyntax:
        return place.Root is ILocalSymbol || statement.Ancestors().TakeWhile(outer => outer != within).Any(outer => outer is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax);
      case GotoStatementSyntax:
        return false;
      case ContinueStatementSyntax or BreakStatementSyntax:
        var target = statement.Ancestors().First(outer => IsLoop(outer) || statement is BreakStatementSyntax && outer is SwitchStatementSyntax);
        if (within is not null && within.Contains(target))
          return true;

        return given.Round is null ? place.IsFresh : statement is ContinueStatementSyntax && given.IsRoundGiven;
      default:
        return true;
    }
  }

  private static bool IsLoop(SyntaxNode node) => node is ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax;

  /// <summary>The rows behind a <c>for</c> that gives those of its rounds, or <see langword="null"/> where it does not give them all.</summary>
  private Given? AfterLoop(ForStatementSyntax loop, in Given given) {
    if (this.RangeOf(loop) is not { } range || range.From > given.Below && range.To is null)
      return null;

    var written = model.AnalyzeDataFlow(loop.Statement)!;
    if (written.WrittenInside.Concat(written.Captured).Contains(range.Index, SymbolEqualityComparer.Default))
      return null;

    var before = given;
    if (loop.Declaration is { } declaration && !declaration.Variables.All(variable => this.ReadsGiven(variable, before)) || !this.ReadsGiven(loop.Condition!, before))
      return null;

    var round = given with { Round = range.Index, IsBelowGiven = !range.IsDown && range.From <= given.Below };
    if (this.After(loop.Statement, round) is not { } behind || !(behind.IsAll || behind.IsRoundGiven))
      return null;

    var next = round with { IsRoundGiven = true };
    if (!loop.Incrementors.All(step => this.ReadsGiven(step, next)))
      return null;

    return range.To is { } to ? given.With(range.From, to, this._count) : given with { IsAll = true };
  }

  /// <summary>
  /// The counter of a <c>for</c>, its first row, and the row behind its last one where that is not the end of
  /// the array; <see langword="null"/> for any loop that does not run over the rows one by one.
  /// </summary>
  private (ISymbol Index, int From, int? To, bool IsDown)? RangeOf(ForStatementSyntax loop) {
    if (loop.Condition is not BinaryExpressionSyntax condition)
      return null;

    // The counter is on the left of <, <=, > or >=.
    var (tested, bound, kind) = condition.Kind() switch {
      SyntaxKind.LessThanExpression when !this.IsCounter(loop, condition.Left) => (condition.Right, condition.Left, SyntaxKind.GreaterThanExpression),
      SyntaxKind.LessThanOrEqualExpression when !this.IsCounter(loop, condition.Left) => (condition.Right, condition.Left, SyntaxKind.GreaterThanOrEqualExpression),
      SyntaxKind.GreaterThanExpression when !this.IsCounter(loop, condition.Left) => (condition.Right, condition.Left, SyntaxKind.LessThanExpression),
      SyntaxKind.GreaterThanOrEqualExpression when !this.IsCounter(loop, condition.Left) => (condition.Right, condition.Left, SyntaxKind.LessThanOrEqualExpression),
      var plain => (condition.Left, condition.Right, plain)
    };
    if (!this.IsCounter(loop, tested) || model.GetSymbolInfo(tested).Symbol is not { } index || this.StartOf(loop, index) is not { } start)
      return null;

    var steps = loop.Incrementors.Where(step => model.AnalyzeDataFlow(step)!.WrittenInside.Contains(index, SymbolEqualityComparer.Default)).ToArray();
    if (steps is not [PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax])
      return null;

    var isDown = steps[0].Kind() is SyntaxKind.PreDecrementExpression or SyntaxKind.PostDecrementExpression;
    if (isDown) {
      if (!(kind == SyntaxKind.GreaterThanOrEqualExpression && Constant(model, bound) == 0 || kind == SyntaxKind.GreaterThanExpression && Constant(model, bound) == -1))
        return null;

      if (this._count is { } known && Constant(model, start) is { } last)
        return last >= 0 && last < known ? (index, 0, last + 1, true) : null;

      return start is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.SubtractExpression } before && Constant(model, before.Right) == 1 && this.IsCount(before.Left, loop) ? (index, 0, null, true) : null;
    }

    if (Constant(model, start) is not (>= 0 and var from))
      return null;

    switch (kind) {
      case SyntaxKind.LessThanExpression or SyntaxKind.LessThanOrEqualExpression when this._count is { } known && Constant(model, bound) is { } end:
        var to = kind == SyntaxKind.LessThanExpression ? end : end < known ? end + 1 : known + 1;
        return to > from && to <= known ? (index, from, to, false) : null;
      case SyntaxKind.LessThanExpression:
        return this.IsCount(bound, loop) ? (index, from, null, false) : null;
      case SyntaxKind.LessThanOrEqualExpression:
        return Bare(count) is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } sum
          && (Constant(model, sum.Right) == 1 && this.IsCount(bound, loop, sum.Left) || Constant(model, sum.Left) == 1 && this.IsCount(bound, loop, sum.Right)) ? (index, from, null, false) : null;
      default:
        return null;
    }
  }

  /// <summary>Whether an expression is a variable the head of a loop gives its first value.</summary>
  private bool IsCounter(ForStatementSyntax loop, ExpressionSyntax expression) => model.GetSymbolInfo(expression).Symbol is ILocalSymbol symbol && this.StartOf(loop, symbol) is not null;

  /// <summary>The value the head of a loop gives a variable.</summary>
  private ExpressionSyntax? StartOf(ForStatementSyntax loop, ISymbol index) {
    if (loop.Declaration is { } declaration)
      return declaration.Variables.FirstOrDefault(variable => SymbolEqualityComparer.Default.Equals(model.GetDeclaredSymbol(variable), index))?.Initializer?.Value;

    return loop.Initializers is [AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } start] && this.Is(start.Left, index) ? start.Right : null;
  }

}
