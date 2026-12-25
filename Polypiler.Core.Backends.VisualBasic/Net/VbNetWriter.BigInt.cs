using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Net;

/// <summary>
/// The arbitrary-precision integer of the IR (#3280): <c>System.Numerics.BigInteger</c>, whose operators
/// truncate, floor and trap as <see cref="IrBigInts"/> states them. Only its conversion to <c>Double</c>,
/// which cuts the bits it does not keep, goes through a helper.
/// </summary>
internal sealed partial class VbNetWriter {

  /// <summary>The fields of the constants no <c>Long</c> holds, by value.</summary>
  private readonly Dictionary<BigInteger, string> _bigConstants = [];

  private static bool FitsLong(BigInteger value) => value >= long.MinValue && value <= long.MaxValue;

  /// <summary>
  /// The fields of the constants no <c>Long</c> holds, each value parsed once, in the order of first
  /// use. As the regular expressions, they are named before any procedure is written and declared
  /// before every other field, whose initial value may read one.
  /// </summary>
  private List<VnField> BigFields(IrModule module) {
    var fields = new List<VnField>();
    foreach (var value in module.Functions.SelectMany(function => IrTree.Nodes(function.Body))
      .Concat(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes))
      .OfType<IrBigConst>().Select(constant => constant.Value).Where(value => !FitsLong(value)).Distinct()) {
      var name = this.Take($"Big{fields.Count + 1}");
      this._bigConstants[value] = name;
      fields.Add(new("Private ReadOnly", name, this.TypeName(IrType.BigInt),
        Call(VbNetHelpers.BigInteger + ".Parse", new VnString(value.ToString(CultureInfo.InvariantCulture)), new VnName(Invariant))));
    }

    return fields;
  }

  /// <summary>A constant: a named one of the type, one made of an <c>Integer</c> or a <c>Long</c>, or its field.</summary>
  private VnExpression BigConstant(BigInteger value) {
    var type = this.TypeName(IrType.BigInt);
    if (value.IsZero || value.IsOne || value == BigInteger.MinusOne)
      return new VnName(VbNetHelpers.BigInteger + (value.IsZero ? ".Zero" : value.IsOne ? ".One" : ".MinusOne"));
    if (!FitsLong(value))
      return this.Outer(this._bigConstants[value]);

    return new VnNew(type, [Literal(value >= int.MinValue && value <= int.MaxValue ? IrType.I32 : IrType.I64, (long)value)]);
  }

  /// <summary>
  /// A conversion from or to the type. To a fixed width a trapping one is the conversion function, which
  /// throws outside the type with integer checks on and off; a wrapping one first keeps the bits of the
  /// width, unless a mask has already, and is then a conversion between fixed widths.
  /// </summary>
  private VnExpression BigConvert(IrConvert conversion) {
    var to = conversion.Type;
    var operand = this.Expression(conversion.Operand);
    var type = this.TypeName(IrType.BigInt);
    if (to.IsBigInt)
      return Call("CType", operand, new VnName(type));
    if (to.IsFloat)
      return new VnInvoke(this.Helper(VbNetHelpers.BigToDouble), [operand]);
    if (conversion.Contract == IrConversion.Trap)
      return Call(Conversion(to), operand);

    // With integer checks on the low bits of a signed type are taken from a ULong, as between fixed widths.
    var unsigned = Unsigned(to.Bits);
    var low = Call(Conversion(unsigned), IsMasked(conversion.Operand, IrOperators.Maximum(unsigned))
      ? operand : new VnBinary(operand, "And", new VnName(this.TypeName(unsigned) + ".MaxValue")));
    return this.Convert(unsigned, to, low, IrConversion.Wrap);
  }

  /// <summary>Whether a mask bounds an integer: it is an <c>&amp;</c> with a constant from 0 to the limit.</summary>
  private static bool IsMasked(IrExpr expression, BigInteger limit)
    => expression is IrBinary { Op: IrBinaryOp.And } and && new[] { and.Left, and.Right }.Any(side => side is IrBigConst mask && mask.Value.Sign >= 0 && mask.Value <= limit);

}
