using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Patterns on a tuple written where it is tested, <c>(x, y) switch { (0, 1) => … }</c> (#3917). No tuple is made:
/// each part is an operand of its own, and a pattern the tests of its parts from left to right. C# evaluates every
/// part once before the first test, so one with work of its own is evaluated in front of the statement.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Whether an expression is a tuple that patterns test.</summary>
  private static bool IsTested(ExpressionSyntax expression) => expression is TupleExpressionSyntax && TesterOf(expression) is not null;

  /// <summary>The <c>switch</c> or the <c>is</c> an expression is the operand of, or <see langword="null"/>.</summary>
  private static CSharpSyntaxNode? TesterOf(ExpressionSyntax operand) => operand.Parent switch {
    ParenthesizedExpressionSyntax parenthesized => TesterOf(parenthesized),
    SwitchExpressionSyntax choice when choice.GoverningExpression == operand => choice,
    IsPatternExpressionSyntax test => test,
    SwitchStatementSyntax choice => choice,
    _ => null
  };

  /// <summary>Whether a part of a tuple has to be evaluated before the tests: it does something, may trap, or another part or a <c>when</c> clause may change it.</summary>
  private bool IsPartMoving(ExpressionSyntax part, TupleExpressionSyntax tuple) {
    if (model.GetConstantValue(part).HasValue)
      return false;

    IEnumerable<WhenClauseSyntax?> clauses = TesterOf(tuple) switch {
      SwitchExpressionSyntax choice => choice.Arms.Select(arm => arm.WhenClause),
      SwitchStatementSyntax choice => choice.Sections.SelectMany(section => section.Labels).Select(label => (label as CasePatternSwitchLabelSyntax)?.WhenClause),
      _ => []
    };
    return clauses.Any(MayWrite) || !this.IsStill(part, this.EffectsOf(tuple));
  }

  /// <summary>Evaluates the parts that need it in front of the statement that begins with <paramref name="root"/>, where C# evaluates them there.</summary>
  private void PartsInFront(TupleExpressionSyntax tuple, ExpressionSyntax root, List<IrStmt> into) {
    var parts = tuple.Arguments.Select(argument => argument.Expression).Where(part => this.IsPartMoving(part, tuple)).ToList();
    if (parts.Count == 0 || !this.RunsFirst(tuple, root, this.EffectsOf(tuple)))
      return;

    // The C# compiler reads a variable where it is tested, and the language what it was when its turn came.
    var written = this.EffectsOf(tuple).Variables;
    if (parts.FirstOrDefault(part => this.VariableOf(Bare(part)) is { } variable && written.Contains(variable)) is { } changed)
      throw new UnsupportedException(changed, "a variable in a tuple that another part of it changes");

    foreach (var part in parts) {
      var value = this.Value(part);
      RequireTested(value.Type, part);
      var kept = this.Local($"$t{this._localBase + this._locals.Count}", value.Type);
      into.Add(new IrDeclare(kept, value));
      this._parts[part] = kept;
    }
  }

  /// <summary>The variables of the parts evaluated in front.</summary>
  private readonly Dictionary<ExpressionSyntax, IrLocal> _parts = [];

  private Operand TupleOperand(TupleExpressionSyntax tuple) => new([.. tuple.Arguments.Select(argument => this.PartOperand(argument.Expression, tuple))]);

  private Operand PartOperand(ExpressionSyntax part, TupleExpressionSyntax tuple) {
    if (this._parts.TryGetValue(part, out var kept))
      return new Operand(new IrLocalRef(kept), () => Compared(new IrLocalRef(kept)), true);

    var value = this.Value(part);
    RequireTested(value.Type, part);
    if (this.IsPartMoving(part, tuple))
      throw new UnsupportedException(part, "a part of a tuple with work of its own, tested where it cannot be evaluated in front");

    return new Operand(value, () => Compared(this.Value(part)), true);
  }

  /// <summary>The tests of the parts of a tuple; a pattern that has none is no test.</summary>
  private IrExpr TupleTest(RecursivePatternSyntax pattern, Operand operand) {
    var tested = pattern.PositionalPatternClause!.Subpatterns.Select((part, index) => (part.Pattern, index)).Where(part => Tests(part.Pattern) > 0).ToList();
    if (tested.Count == 0 || operand.Parts.Count == 0)
      throw new UnsupportedException(pattern, "a positional pattern that tests no part of a tuple written in front of it");

    return tested.Select(part => this.Test(part.Pattern, operand.Parts[part.index])).Aggregate((left, right) => new IrBinary(IrBinaryOp.LogicalAnd, left, right));
  }

}
