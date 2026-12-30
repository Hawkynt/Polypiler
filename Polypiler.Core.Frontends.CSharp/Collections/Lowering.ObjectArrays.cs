using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Arrays of objects, <c>C[]</c> of a class or an interface of the source (#4474): the elements are references, as the
/// rows of an array of arrays are. An array is made with its elements, or <c>new C[n]</c> is given all of them before
/// one can be read (<see cref="RowFill"/>); an array of a derived class is not one of the base class here, as .NET
/// checks every store into it.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Whether a type is a class or an interface the module declares for one of the source, not the type parameter of a template.</summary>
  private bool IsObjectOfSource(IrType type) => type.IsObject && type.ClassType is not { IsLibrary: true } && !this.IsStandIn(type);

  /// <summary>An element of an array literal: an object of a derived class is one of the class of the elements.</summary>
  private static IrExpr InArray(IrExpr element, IrType type) => type.IsObject && element.Type != type ? new IrCast(type, element) : element;

  /// <summary>Refuses an array of a derived class where one of a base class or an interface is expected.</summary>
  private static void RefuseDerivedArray(BoundType info, ExpressionSyntax expression) {
    if (info is { Type: IArrayTypeSymbol { ElementType: { IsReferenceType: true } from }, ConvertedType: IArrayTypeSymbol { ElementType: var to } } && !SymbolEqualityComparer.Default.Equals(from, to))
      throw new UnsupportedException(expression, $"an array of {from.ToDisplayString(NullableFlowState.None)} as an array of {to.ToDisplayString(NullableFlowState.None)}, whose stores .NET checks");
  }

}
