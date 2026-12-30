using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Views of an array that may be <c>null</c> (#4427): .NET converts one to an empty span, which is <c>a ?? []</c> here, as
/// <c>ViewOf</c> of the IR is of an array that is there. Where no <c>null</c> can arrive nothing is added.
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
    if (!array.Type.IsArray || array is IrConstRef || this._arrayNullness?.MayBeNull(model.Of(expression.SyntaxTree).Inner, expression) != true)
      return array;

    var (first, again) = this.Bound(array);
    return new IrConditional(new IrIsNull(first), BytesOf(array.Type, []), again);
  }

}
