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
/// end of the body and in front of every <c>continue</c>.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Whether the step of a loop writes a parameter passed by reference.</summary>
  private bool StepsReference(ForStatementSyntax loop) => loop.Incrementors
    .SelectMany(incrementor => incrementor.DescendantNodesAndSelf())
    .OfType<ExpressionSyntax>()
    .Select(expression => expression is AssignmentExpressionSyntax assignment ? assignment.Left : StepOf(expression))
    .Any(place => place is not null && this.VariableOf(place) is { IsReference: true });

  /// <summary>The <c>while</c> of a loop that steps a reference; a body that ends with a <c>continue</c> has taken the step already.</summary>
  private static IrWhile ReferenceLoop(IrExpr condition, IrBlock body, List<IrStmt> step)
    => new(condition, body.Statements is [.., IrContinue] ? body : new IrBlock([.. body.Statements, .. step]));

  /// <summary>Takes the step of the loop a <c>continue</c> goes on with, where that loop keeps it in its body.</summary>
  private void StepBeforeContinue(ContinueStatementSyntax source, List<IrStmt> into) {
    var left = source.Ancestors().TakeWhile(node => !IsLoop(node)).ToList();
    if (source.Ancestors().First(IsLoop) is not ForStatementSyntax loop || !this.StepsReference(loop))
      return;

    // What these end with runs before the step of C#, and an exception of the step is not theirs.
    if (left.Any(node => node is TryStatementSyntax or UsingStatementSyntax || node is BlockSyntax block && block.Statements.Any(IsUsing)))
      throw new UnsupportedException(source, "a continue out of a try or using in a for that steps a parameter passed by reference");

    foreach (var incrementor in loop.Incrementors)
      this.Effect(incrementor, into);
  }

  private static bool IsLoop(SyntaxNode node) => node is WhileStatementSyntax or DoStatementSyntax or ForStatementSyntax or CommonForEachStatementSyntax;

  private static bool IsUsing(StatementSyntax statement) => statement is LocalDeclarationStatementSyntax declaration && declaration.UsingKeyword.IsKind(SyntaxKind.UsingKeyword);

}
