using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Arrays of truth values, <c>bool[]</c> (#3194): arrays like those of numbers, but for the block operations, which
/// the IR has for numbers only. <c>Array.Fill</c> and <c>Array.Clear</c> of a whole array are a loop over its
/// elements; a copy, and an operation on a part, are refused by name.
/// </summary>
internal sealed partial class Lowering {

  private static bool IsTruthArray(ITypeSymbol? type) => type is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Boolean };

  /// <summary>Lowers <c>Array.Fill(array, value)</c>, <c>Array.Clear(array)</c> and <c>Fill</c> and <c>Clear</c> of a span, of truth values, as a statement; <see langword="false"/> for any other call.</summary>
  private bool TruthFill(InvocationExpressionSyntax invocation, List<IrStmt> into) {
    if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method || invocation.ArgumentList.Arguments.Any(argument => argument.NameColon is not null))
      return false;

    var operands = invocation.ArgumentList.Arguments.Select(argument => argument.Expression).ToList();
    if (IsTruthSpan(method.ContainingType) && method.Name is "Fill" or "Clear")
      operands.Insert(0, ((MemberAccessExpressionSyntax)invocation.Expression).Expression);
    else if (method.ContainingType.SpecialType != SpecialType.System_Array || (method.Name, method.Parameters.Length) is not (("Fill", 2) or ("Clear", 1)) || !IsTruthArray(model.GetTypeInfo(operands[0]).Type))
      return false;

    IrExpr value = new IrConst(IrType.Bool, 0);
    var array = this.Written(operands[0]);
    if (operands.Count == 1)
      array = this.Once(array, into);
    else {
      // The array is evaluated before the value, which may assign the variable it is read from; a span is handed over by its address and read behind.
      var outer = this._moving;
      this._moving = IsTruthSpan(method.ContainingType) ? [] : [.. this.EffectsOf(operands[1]).Variables];
      array = this.Once(array, into);
      this._moving = outer;
      value = this.Once(this.Value(operands[1]), into);
    }

    this.CountedRun(array, new IrArrayLength(array), (index, _) => new IrStore(array, index, value), into);
    return true;
  }

  /// <summary>Refuses a block operation of the base library on truth values that is no loop of <see cref="TruthFill"/>.</summary>
  private static void RefuseTruthBlock(BoundModel semantics, IMethodSymbol method, List<ExpressionSyntax> operands) {
    if (method.ContainingType.ToDisplayString() is not ("System.Array" or "System.Buffer")
        || operands.FirstOrDefault(operand => IsTruthArray(semantics.GetTypeInfo(operand).Type)) is not { } array)
      return;

    var isPart = method.Name is "Fill" or "Clear" && method.Parameters.Length > 2;
    throw new UnsupportedException(array, $"{method.ContainingType.Name}.{method.Name} of {(isPart ? "a part of " : "")}bool[]");
  }

}
