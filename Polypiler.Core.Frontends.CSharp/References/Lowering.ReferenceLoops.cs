using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// A <c>for</c> that steps a parameter passed by reference and has a <c>continue</c> (#3056). The step of the
/// loop of the IR holds no store through a reference, so the loop is a <c>while</c> whose step stands at the
/// end of the body and in front of every <c>continue</c>. The same holds for a step in the condition of a
/// <c>while</c> or <c>do</c>, of such a parameter or of a field of <c>this</c> (#3099), and for an assignment to one (#3859).
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Whether the step of a loop writes a parameter passed by reference.</summary>
  private bool StepsReference(ForStatementSyntax loop) => loop.Incrementors
    .SelectMany(incrementor => incrementor.DescendantNodesAndSelf())
    .OfType<ExpressionSyntax>()
    .SelectMany(WrittenPlaces)
    .Any(place => this.VariableOf(place) is { IsReference: true });

  /// <summary>The <c>while</c> of a loop that steps a reference; a body that ends with a <c>continue</c> has taken the step already.</summary>
  private static IrWhile ReferenceLoop(IrExpr condition, IrBlock body, List<IrStmt> step)
    => new(condition, body.Statements is [.., IrContinue] ? body : new IrBlock([.. body.Statements, .. step]));

  /// <summary>Takes the step of the loop a <c>continue</c>, or a <c>goto</c> to the end of its body, goes on with, where that loop keeps it in its body.</summary>
  private void StepBeforeContinue(StatementSyntax source, SyntaxNode loop, List<IrStmt> into) {
    var left = source.Ancestors().TakeWhile(node => node != loop).ToList();
    IEnumerable<ExpressionSyntax> steps = loop switch {
      ForStatementSyntax counted when this.StepsReference(counted) => counted.Incrementors,
      DoStatementSyntax repeated when this.StepOfCondition(repeated) is { } step => [step],
      _ => []
    };
    if (!steps.Any())
      return;

    // What these end with runs before the step of C#, and an exception of the step is not theirs.
    if (left.Any(node => node is TryStatementSyntax or UsingStatementSyntax || node is BlockSyntax block && block.Statements.Any(IsUsing)))
      throw new UnsupportedException(source, loop is ForStatementSyntax ? "a continue out of a try or using in a for that steps a parameter passed by reference" : "a continue out of a try or using in a do whose condition takes a step");

    foreach (var step in steps)
      this.Effect(step, into);
  }

  /// <summary>A <c>while</c>; one whose condition takes steps takes them at the start of every pass, and ends where the condition does not hold.</summary>
  private IrWhile While(WhileStatementSyntax loop) {
    var steps = new List<IrStmt>();
    this.StepsInFront(loop.Condition, steps);
    var condition = this.Value(loop.Condition);
    var body = this.Body(loop.Statement);
    return steps.Count == 0
      ? new(condition, body)
      : new(new IrConst(IrType.Bool, 1), new IrBlock([.. steps, new IrIf(new IrUnary(IrUnaryOp.LogicalNot, condition), new IrBlock([new IrBreak()]), null), .. body.Statements]));
  }

  /// <summary>A <c>do</c>; the step its condition takes stands at the end of the body, and the condition reads what it left.</summary>
  private IrDoWhile DoWhile(DoStatementSyntax loop) {
    var body = this.Body(loop.Statement);
    if (this.StepOfCondition(loop) is not { } step)
      return new(body, this.Value(loop.Condition));

    var statements = body.Statements.ToList();
    if (statements is not [.., IrContinue])
      this.Effect(step, statements);

    this._stepped[step] = this.Value(WrittenPlaces(step).Single());
    return new(new IrBlock(statements), this.Value(loop.Condition));
  }

  /// <summary>
  /// The step the condition of a <c>do</c> takes, where that can stand in front of it: a prefix one or an assignment, of a number in
  /// a parameter passed by reference or in a field of <c>this</c>, with nothing beside it that runs code or writes. <see langword="null"/> for any other condition.
  /// </summary>
  private ExpressionSyntax? StepOfCondition(DoStatementSyntax loop) {
    // What an assignment evaluates is part of it.
    var nodes = loop.Condition.DescendantNodesAndSelf(node => node is not ExpressionSyntax inner || !this.IsStoredInFront(inner)).OfType<ExpressionSyntax>().ToList();
    if (nodes.Where(node => StepOf(node) is not null || this.IsStoredInFront(node)).ToList() is not [var step]
        || step is PostfixUnaryExpressionSyntax || !this.IsSteppedInFront(WrittenPlaces(step).Single()))
      return null;

    nodes.Remove(step);

    return !nodes.Any(this.RunsOrWrites) && this.RunsFirst(step, loop.Condition, this.EffectsOf(step)) ? step : null;
  }

  private bool RunsOrWrites(ExpressionSyntax node)
    => node is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or AwaitExpressionSyntax or AssignmentExpressionSyntax or CollectionExpressionSyntax
      || this.IsComputed(node)
      || model.GetSymbolInfo(node).Symbol is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator };

  private static bool IsLoop(SyntaxNode node) => node is WhileStatementSyntax or DoStatementSyntax or ForStatementSyntax or CommonForEachStatementSyntax;

  private static bool IsUsing(StatementSyntax statement) => statement is LocalDeclarationStatementSyntax declaration && declaration.UsingKeyword.IsKind(SyntaxKind.UsingKeyword);

}
