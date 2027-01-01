using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Views of an array that may be <c>null</c> (#4427): .NET converts one to an empty span, which is <c>a ?? []</c> here, as
/// <c>ViewOf</c> of the IR is of an array that is there. The choice is made between the views, not the arrays, so that a
/// view that is returned is never one of an array made for it. Where no <c>null</c> can arrive nothing is added.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The array fields and properties a constructor may leave <c>null</c>.</summary>
  private readonly List<ISymbol> _nullArrays = [];

  private Nullness? _arrayNullness;

  /// <summary>Follows the arrays of the files once their classes are declared. A parameter stated as <c>T[]?</c> that code outside of them gives may be <c>null</c> as well.</summary>
  private void FindNullArrays(IReadOnlyList<(string Path, BoundModel Model, CompilationUnitSyntax Root)> parts) {
    var stated = parts.SelectMany(part => part.Root.DescendantNodes().OfType<ParameterSyntax>().Where(parameter => parameter.Type is NullableTypeSyntax)
      .Select(parameter => part.Model.Inner.GetDeclaredSymbol(parameter)))
      .Where(symbol => symbol is IParameterSymbol { Type: IArrayTypeSymbol, ContainingSymbol.DeclaredAccessibility: Accessibility.Public });
    this._arrayNullness = Nullness.Of([.. parts.Select(part => part.Model.Inner)], [.. this._nullArrays, .. stated!], true);
  }

  /// <summary>An array as .NET views it: one that is <c>null</c> has no elements.</summary>
  private IrExpr Viewable(IrExpr array, ExpressionSyntax expression) {
    if (!this.IsNullArray(array, expression))
      return array;

    var (first, again) = this.Bound(array);
    return new IrConditional(new IrIsNull(first), BytesOf(array.Type, []), again);
  }

  private bool IsNullArray(IrExpr array, ExpressionSyntax expression)
    => array.Type.IsArray && array is not IrConstRef && this._arrayNullness?.MayBeNull(model.Of(expression.SyntaxTree).Inner, expression) == true;

  /// <summary>A view of an array, or of the part of it that a start and a length name; a view stays itself.</summary>
  /// <param name="array">The array, or a view of the type asked for.</param>
  /// <param name="expression">What the array is in the source.</param>
  /// <param name="view">The type of the view.</param>
  /// <param name="part">The start, or the start and the length, or nothing.</param>
  private IrExpr ViewOfArray(IrExpr array, ExpressionSyntax expression, IrType view, params IReadOnlyList<IrExpr> part) {
    IrExpr Of(IrExpr viewed) => part.Count == 0 ? ToView(viewed, view) : new IrIntrinsic(IrIntrinsicOp.ViewOf, view, [viewed, .. part]);
    if (!this.IsNullArray(array, expression))
      return Of(array);

    var empty = BytesOf(array.Type, []);
    if (array is IrNull)
      return Of(empty);
    // The start and the length stand in either view.
    if (!part.All(IsSimple))
      return Of(this.Viewable(array, expression));
    if (array is IrConditional choice && Bare(expression) is ConditionalExpressionSyntax written)
      return new IrConditional(choice.Condition, this.ViewOfArray(choice.WhenTrue, written.WhenTrue, view, part), this.ViewOfArray(choice.WhenFalse, written.WhenFalse, view, part));

    var (first, again) = this.Bound(array);
    return new IrConditional(new IrIsNull(first), Of(empty), Of(again));
  }

}
