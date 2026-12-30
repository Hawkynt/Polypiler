using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Arrays of arrays, <c>T[][]</c> of any depth (#2939): the rows are references, so a row stored twice is
/// one row. An array is made with its rows, or <c>new T[n][]</c> is given all of them before one can be read
/// (<see cref="RowFill"/>, #3122); any other, whose rows .NET fills with <c>null</c>, and the operations of
/// <c>System.Array</c> on whole rows are refused by name.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Whether elements of a type are rows of the subset: arrays of numbers, truth values or strings, or of such rows.</summary>
  private static bool IsRow(IrType element) => element.IsArray && (element.Element!.IsNumeric || element.Element == IrType.Bool || element.Element.IsString || IsRow(element.Element));

  /// <summary>Refuses <c>new T[n][]</c>, one of whose rows may be read before it is given, and <c>new C[n]</c> with such an object (#4474).</summary>
  private void RequireRows(ArrayCreationExpressionSyntax creation, IrType type) {
    var isObjects = this.IsObjectOfSource(type.Element!) && !this.IsHeldValue(type.Element!);
    if ((type.Element!.IsArray || isObjects) && !RowFill.IsComplete(model.Inner, creation))
      throw new UnsupportedException(creation, $"{creation.WithoutTrivia()}, an array of {(isObjects ? "objects without its elements" : "arrays without its rows")}, which .NET fills with null");
  }

  /// <summary>Refuses an operation of <c>System.Array</c>, such as <c>Array.Fill</c>, that writes or copies whole rows or objects.</summary>
  private void RefuseWholeRows(IMethodSymbol method, List<ExpressionSyntax> operands) {
    if (method.ContainingType.SpecialType == SpecialType.System_Array
        && operands.FirstOrDefault(operand => model.GetTypeInfo(operand).Type is IArrayTypeSymbol { ElementType: IArrayTypeSymbol or { TypeKind: TypeKind.Class or TypeKind.Interface, SpecialType: SpecialType.None } }) is { } rows)
      throw new UnsupportedException(rows, $"Array.{method.Name} on an array of {(model.GetTypeInfo(rows).Type is IArrayTypeSymbol { ElementType: IArrayTypeSymbol } ? "arrays" : "objects")}");
  }

}
