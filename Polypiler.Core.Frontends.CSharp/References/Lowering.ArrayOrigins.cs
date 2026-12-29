using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// References that walk an array without its checks (#4281): <c>MemoryMarshal.GetArrayDataReference(a)</c> is the element
/// 0 of <c>a</c>, <c>Unsafe.Add(ref r, i)</c> the element <c>i</c> behind the one <c>r</c> names, and
/// <c>Unsafe.ReadUnaligned</c> and <c>WriteUnaligned</c> read and write a number in the bytes from there on. Every
/// access is one of the array: where .NET would leave it, which has no defined behavior, the module traps.
/// </summary>
internal sealed partial class Lowering {

  private const string UnsafeClass = "System.Runtime.CompilerServices.Unsafe";

  /// <summary>The method of <c>MemoryMarshal</c> or <c>Unsafe</c> an expression calls that gives a reference, or <see langword="null"/>.</summary>
  private IMethodSymbol? ReferenceMethod(ExpressionSyntax expression)
    => expression is InvocationExpressionSyntax && model.GetSymbolInfo(expression).Symbol is IMethodSymbol { IsGenericMethod: true, ReturnsByRef: true } method
      && (method.ContainingType.ToDisplayString(), method.Name) is (Marshal, "GetArrayDataReference") or (UnsafeClass, "Add" or "Subtract")
      ? method
      : null;

  /// <summary>The element of an array such a call names, or <see langword="null"/> for any other expression.</summary>
  private IrArrayLoad? ElementBehind(ExpressionSyntax expression) {
    if (this.ReferenceMethod(expression) is not { } method)
      return null;

    var arguments = ((InvocationExpressionSyntax)expression).ArgumentList.Arguments;
    var type = this.Map(method.TypeArguments[0], expression);
    if (!IsScalar(type))
      throw new UnsupportedException(expression, $"{method.ContainingType.Name}.{method.Name} of the type {method.TypeArguments[0].ToDisplayString()}");

    if (method.Name == "GetArrayDataReference")
      return new(this.Read(arguments[0].Expression), new IrConst(IrType.I32, 0));

    var from = this.ElementOfArray(arguments[0].Expression, NoElement(method));
    var offset = this.OffsetOf(arguments[1].Expression, method);
    var isStart = from.Index is IrConst { Value: 0 };
    return new(from.Array, isStart && method.Name == "Add" ? offset : new IrBinary(method.Name == "Add" ? IrBinaryOp.Add : IrBinaryOp.Subtract, from.Index, offset));
  }

  /// <summary>
  /// The element of an array a reference names that is handed to a method of <c>Unsafe</c> or to a parameter that walks (#4295). An element written there, <c>ref a[i]</c>,
  /// is refused: its index is checked by itself. So is one of a span, behind whose end the array it is a part of may go on.
  /// </summary>
  private IrArrayLoad ElementOfArray(ExpressionSyntax reference, string refusal) {
    var place = Bare(reference);
    return (place is IdentifierNameSyntax ? this.ElementNamed(place) : this.ElementBehind(place)) is { Array.Type.IsArray: true } element
      ? element
      : throw new UnsupportedException(reference, refusal);
  }

  private static string NoElement(IMethodSymbol method) => $"Unsafe.{method.Name} of a reference other than one into an array";

  /// <summary>The number of elements a reference moves by. A native integer is read where it is another integer converted.</summary>
  private IrExpr OffsetOf(ExpressionSyntax expression, IMethodSymbol method) {
    var number = Bare(expression);
    while (number is CastExpressionSyntax cast && IsNative(model.GetTypeInfo(cast).Type))
      number = Bare(cast.Expression);

    var info = model.GetTypeInfo(number);
    if (IsNative(info.Type) || number == Bare(expression) && IsNative(info.ConvertedType))
      throw new UnsupportedException(expression, $"Unsafe.{method.Name} by a native integer");

    return this.ArrayIndex(number);

    static bool IsNative(ITypeSymbol? type) => type?.SpecialType is SpecialType.System_IntPtr or SpecialType.System_UIntPtr;
  }

  /// <summary>Whether a <c>ref</c> variable can name an element of a type: a number, a truth value or an enum.</summary>
  private static bool IsScalar(IrType type) => type.IsNumeric || type.IsEnum || type == IrType.Bool;

  /// <summary>Declares a <c>ref</c> variable that such a call gives its place; nothing is checked, as .NET checks nothing.</summary>
  private void OriginDeclaration(ILocalSymbol symbol, VariableDeclaratorSyntax variable, ExpressionSyntax call, List<IrStmt> into) {
    this.StepsInFront(call, into);
    var outer = this._moving;
    this._moving = [.. outer, .. this.MovedInScope(variable), .. this.CursorFieldsIn(call)];
    var element = this.ElementBehind(call)!;
    this._elements[symbol] = new(this.Once(element.Array, into), this.Once(element.Index, into));
    this._moving = outer;
  }

  /// <summary><c>Unsafe.ReadUnaligned&lt;T&gt;(ref r)</c> of a number of more than one byte in an array of bytes, the lowest first as on every host .NET 10 runs on.</summary>
  private IrExpr? UnalignedLoad(ExpressionSyntax expression, IrType type)
    => this.UnalignedAccess(expression, "ReadUnaligned") is { } bytes
      ? this.Marshalled((InvocationExpressionSyntax)expression, "Unsafe.ReadUnaligned", type, IrIntrinsicOp.LoadLittle, [bytes.Array, bytes.Index])
      : null;

  /// <summary><c>Unsafe.WriteUnaligned(ref r, v)</c>, always a statement; <see langword="false"/> for any other call.</summary>
  private bool UnalignedStore(InvocationExpressionSyntax invocation, List<IrStmt> into) {
    if (this.UnalignedAccess(invocation, "WriteUnaligned") is not { } bytes)
      return false;

    var value = this.Value(invocation.ArgumentList.Arguments[1].Expression);
    into.Add(new IrExprStmt(this.Marshalled(invocation, "Unsafe.WriteUnaligned", value.Type, IrIntrinsicOp.StoreLittle, [bytes.Array, bytes.Index, value])));
    return true;
  }

  /// <summary>The first byte such an access reads or writes, or <see langword="null"/> where an expression is no call of the method.</summary>
  private IrArrayLoad? UnalignedAccess(ExpressionSyntax expression, string name) {
    if (expression is not InvocationExpressionSyntax call || model.GetSymbolInfo(call).Symbol is not IMethodSymbol { Parameters: [{ RefKind: not RefKind.None }, ..] } method
        || method.Name != name || method.ContainingType.ToDisplayString() != UnsafeClass)
      return null;

    return this.ElementOfArray(call.ArgumentList.Arguments[0].Expression, NoElement(method));
  }

}
