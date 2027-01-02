using System;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The part of O0030 for a float made of a few bits of a wide integer (#4488): <c>Number(x &amp; 0xFFn)</c> is one of an
/// integer of 32 bits, <c>(double)(std::int32_t)(x &amp; 255)</c>, by the bits the masks, the shifts and the types leave. The passes
/// behind it take a float made of such an integer for the integer.
/// </summary>
internal sealed class CppMaskedNumbers : CppMapper {

  /// <summary>The bits an integer that is made a float is narrowed to.</summary>
  private const int Most = 32;

  /// <summary>Whether the integers of 32 bits nothing took for a number are given up again.</summary>
  private readonly bool _isLast;

  private bool _isChanged;

  private CppMaskedNumbers(bool isLast) => this._isLast = isLast;

  /// <summary>Narrows the integers of a module that floats are made of.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) => Run(module, false);

  /// <summary>Widens such an integer that is one of 64 bits in the end without the one of 32 bits in between: that cuts nothing.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Settle(IrModule module) => Run(module, true);

  private static IrModule Run(IrModule module, bool isLast) {
    ArgumentNullException.ThrowIfNull(module);
    var functions = module.Functions.Select(function => {
      var mapper = new CppMaskedNumbers(isLast);
      var body = mapper.Block(function.Body);
      return mapper._isChanged ? function with { Body = body } : function;
    }).ToList();
    return functions.Zip(module.Functions).All(pair => ReferenceEquals(pair.First, pair.Second)) ? module : module with { Functions = functions };
  }

  protected override IrExpr Value(IrExpr expression) {
    expression = this.Inside(expression);
    if (this._isLast)
      return this.Widened(expression);

    if (expression is not IrConvert { Type.Kind: IrTypeKind.F64, Operand: { Type: { IsBigInt: true } or { IsInteger: true, IsEnum: false, Bits: 64 } } wide } number || wide is IrConst or IrBigConst || Bits(wide) is not { } bits || bits > Most)
      return expression;

    this._isChanged = true;
    // What was cut to 64 bits is cut to 32 at once: none of the bits above is set.
    while (wide is IrConvert { Operand: { Type: { IsBigInt: true } or { IsInteger: true, IsEnum: false } } inner } && Bits(inner) <= Most)
      wide = inner;
    var type = bits < Most ? IrType.I32 : IrType.U32;
    return number with { Operand = wide.Type == type ? wide : new IrConvert(type, wide) };
  }

  private IrExpr Widened(IrExpr expression) {
    if (expression is not IrConvert { Type: { IsInteger: true, IsEnum: false, Bits: 64 }, Operand: IrConvert { Type: { IsInteger: true, IsEnum: false, Bits: 32 }, Operand: { Type: { IsBigInt: true } or { IsInteger: true, IsEnum: false, Bits: 64 } } wide } narrow } widened || Bits(wide) is not { } bits || bits > (narrow.Type.IsSigned ? Most - 1 : Most))
      return expression;

    this._isChanged = true;
    return wide.Type == widened.Type ? wide : new IrConvert(widened.Type, wide);
  }

  /// <summary>The bits that hold every value of an integer, which is then not negative; <see langword="null"/> where none are known.</summary>
  /// <param name="value">The integer.</param>
  private static int? Bits(IrExpr value) => value switch {
    IrBigConst { Value.Sign: >= 0 } constant => (int)constant.Value.GetBitLength(),
    IrConst { Type: { IsInteger: true, IsEnum: false }, Value: >= 0 } constant => 64 - (int)long.LeadingZeroCount(constant.Value),
    IrConvert { Operand: { Type: { IsBigInt: true } or { IsInteger: true, IsEnum: false } } operand } conversion => Kept(conversion.Type, Bits(operand)),
    // The two's complement of a number that is not negative has no bit above its own, whatever the other one is.
    IrBinary { Op: IrBinaryOp.And } mask => Bits(mask.Left) is { } left && Bits(mask.Right) is { } right ? Math.Min(left, right) : Bits(mask.Left) ?? Bits(mask.Right),
    IrBinary { Op: IrBinaryOp.Or or IrBinaryOp.Xor } joined => Bits(joined.Left) is { } left && Bits(joined.Right) is { } right ? Math.Max(left, right) : null,
    IrBinary { Op: IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical, Right: IrConst { Value: >= 0 and < 64 and var count } } shift when Bits(shift.Left) is { } moved => Math.Max(0, moved - (int)count),
    _ => Kept(value.Type, null)
  };

  /// <summary>The bits an integer type leaves of a number of so many, or of any number, whether it cuts or traps; <see langword="null"/> where it may be negative.</summary>
  private static int? Kept(IrType type, int? bits) => type is not { IsInteger: true, IsEnum: false } ? bits
    : type.IsSigned ? bits < type.Bits ? bits : null
    : Math.Min(bits ?? type.Bits, type.Bits);

}
