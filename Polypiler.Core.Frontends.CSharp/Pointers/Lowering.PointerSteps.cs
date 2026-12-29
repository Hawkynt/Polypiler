using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Steps of pointers whose value is used, as in <c>*p++ = v</c> (#3727). A postfix step of a pointer its
/// expression names once stands behind the statement, <c>*p = v; p++</c>; any other stands in front of it, where
/// nothing C# evaluates before it reads the pointer. Only the function sees the variable, so an exception that
/// leaves the function hides whether the step was taken; in a <c>try</c> the rules of the other steps hold.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>
  /// Takes a step of a pointer variable in front of the statement that begins with <paramref name="root"/>, or
  /// leaves it to <paramref name="behind"/>; <see langword="false"/> where it can stand in neither place.
  /// </summary>
  private bool PointerStepBeside(ExpressionSyntax step, IrLocal pointer, ExpressionSyntax root, List<IrStmt> into, List<ExpressionSyntax>? behind) {
    var isSeen = step.Ancestors().Any(node => node is TryStatementSyntax);
    var whole = step.AncestorsAndSelf().TakeWhile(node => node is not (StatementSyntax or VariableDeclaratorSyntax)).OfType<ExpressionSyntax>().Last();
    var isAlone = this.Names(whole, pointer).Count() == 1;
    var isPostfix = step is PostfixUnaryExpressionSyntax;
    if (behind is not null && isPostfix && isAlone && !isSeen && this.RunsFirst(step, root, _ => true, _ => true)) {
      behind.Add(step);
      this._stepped[step] = new IrLocalRef(pointer);
      return true;
    }

    if (!(isSeen ? this.RunsFirst(step, root, this.EffectsOf(step)) : this.RunsFirst(step, root, part => !this.Names(part, pointer).Any(), _ => true)))
      return false;

    // Another step of the same pointer would change a value that is the variable itself.
    if (!isPostfix)
      this.PointerStep(step, into);

    var value = pointer;
    if (isPostfix || !isAlone) {
      value = this.Local($"$t{this._localBase + this._locals.Count}", pointer.Type);
      into.Add(new IrDeclare(value, new IrLocalRef(pointer)));
    }

    if (isPostfix)
      this.PointerStep(step, into);

    this._stepped[step] = new IrLocalRef(value);
    return true;
  }

  /// <summary>Where an expression names a pointer variable, other than in a step that is taken already.</summary>
  private IEnumerable<ExpressionSyntax> Names(ExpressionSyntax expression, IrLocal pointer) => expression
    .DescendantNodesAndSelf(node => !(node is ExpressionSyntax inner && this._stepped.ContainsKey(inner)))
    .OfType<IdentifierNameSyntax>()
    .Where(name => this.VariableOf(name) == pointer);

  /// <summary>Takes the steps left behind a statement.</summary>
  private void StepsBehind(List<ExpressionSyntax> behind, List<IrStmt> into) {
    foreach (var step in behind)
      this.PointerStep(step, into);
  }

  private void PointerStep(ExpressionSyntax step, List<IrStmt> into) => this.PointerStep(StepOf(step)!, IsIncrement(step), into);

}
