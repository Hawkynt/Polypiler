using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>list.Add(new Entry { Name = n })</c> (#4079): an object with an object initializer inside an expression is made in
/// a temporary in front of the statement, where C# always makes it and nothing it evaluates before could change or trap.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Whether an expression makes an object of a class of the source and stores the entries of an object initializer into it.</summary>
  private bool IsFilled(ExpressionSyntax? expression)
    => expression is BaseObjectCreationExpressionSyntax { Initializer.RawKind: (int)SyntaxKind.ObjectInitializerExpression } creation && this.ClassOf(model.GetTypeInfo(creation).Type) is not null;

  /// <summary>Whether a node is the object initializer of such an object, whose entries are lowered one by one, each with what goes in front of it.</summary>
  private bool IsFilled(BaseObjectCreationExpressionSyntax? creation, SyntaxNode node) => creation?.Initializer == node && this.IsFilled(creation);

  /// <summary>
  /// Makes such an object in front of the statement that begins with <paramref name="root"/>. The value of a
  /// variable, of an assignment to one and the root itself are made by <see cref="Initialized"/> where they are.
  /// </summary>
  private void MadeInFront(BaseObjectCreationExpressionSyntax creation, ExpressionSyntax root, List<IrStmt> into) {
    if (creation != root && creation.Parent is not (EqualsValueClauseSyntax or AssignmentExpressionSyntax { Left: IdentifierNameSyntax })
        && this.IsFilled(creation) && this.RunsFirst(creation, root, this.EffectsOf(creation)))
      this._stepped[creation] = this.Initialized(creation, into).Value;
  }

}
