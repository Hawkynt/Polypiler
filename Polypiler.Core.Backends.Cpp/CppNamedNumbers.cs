using System;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The integer constants of a module by their numbers (#4131, #4189): <c>const BLOCK_SIZE = 16</c> says as much as the 16 it
/// stands for, wherever a length, a divisor or the end of a loop is looked at. What is written keeps the name.
/// </summary>
internal sealed class CppNamedNumbers : CppMapper {

  private CppNamedNumbers() { }

  /// <summary>The number an expression is by itself: a literal, a constant of the module, or one of them in a type that holds it; <see langword="null"/> for any other.</summary>
  /// <param name="value">The expression.</param>
  public static Int128? Of(IrExpr value) => value switch {
    { Type: not { IsInteger: true, IsEnum: false } } => null,
    IrConst constant => IrOperators.Number(constant.Type, constant.Value),
    IrConstRef { Constant.Values: [var number] } named => IrOperators.Number(named.Type, number),
    IrConvert convert when Of(convert.Operand) is { } number && CppRangeWalk.Holds(convert.Type, number) => number,
    _ => null
  };

  /// <summary>The number an expression of nothing but constants gives, with the operators of integers; <see langword="null"/> where it may be another, or trap.</summary>
  /// <param name="value">The expression.</param>
  public static Int128? Computed(IrExpr value)
    => IrTree.Nodes(value).All(node => node is IrConst or IrConstRef or IrBinary or IrConvert { Contract: not IrConversion.Trap }) ? CppRangeWalk.OnlyNumber(value) : null;

  /// <summary>A function with the numbers in place of the names, statement by statement the one it was; itself where it names none.</summary>
  /// <param name="function">The function.</param>
  public static IrFunction Written(IrFunction function)
    => IrTree.Nodes(function.Body).Any(node => node is IrConstRef && Of(node) is not null) ? function with { Body = new CppNamedNumbers().Block(function.Body) } : function;

  protected override IrExpr Value(IrExpr expression)
    => expression is IrConstRef { Constant.Values: [var number] } && Of(expression) is not null ? new IrConst(expression.Type, number) : this.Inside(expression);

}
