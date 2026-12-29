using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Net;

internal sealed partial class VbNetWriter {

  private const string Ordinal = "System.StringComparison.Ordinal";

  private static VnInvoke Call(string function, params VnExpression[] arguments) => new(new VnName(function), arguments);

  private static VnInvoke Method(VnExpression target, string method, params VnExpression[] arguments) => new(new VnMember(target, method), arguments);

  /// <summary>A code unit of the IR, an unsigned 16-bit integer, as a <c>Char</c>.</summary>
  private static VnInvoke Character(VnExpression unit) => Call("System.Convert.ToChar", unit);

  /// <summary>
  /// An index of an array: an <c>Integer</c> as it is, a narrower integer widened by Visual Basic, a
  /// wider or unsigned one through <c>PlyIndex</c>, which gives an index outside every array for a
  /// value outside <c>Integer</c>, so the access throws as the IR traps.
  /// </summary>
  private VnExpression Index(IrExpr index)
    => index.Type.Kind is IrTypeKind.U32 or IrTypeKind.I64 or IrTypeKind.U64 ? new VnInvoke(this.Helper(VbNetHelpers.Index(this.TypeName(index.Type))), [this.Expression(index)]) : this.Expression(index);

  /// <summary>
  /// The operations of the IR Visual Basic .NET writes itself: the floating-point ones legalization
  /// leaves to the backend, the string operations of <c>System.String</c> with ordinal comparison, the
  /// text of numbers and Booleans in the invariant culture, and the array operations of <c>System.Array</c>.
  /// </summary>
  private VnExpression Intrinsic(IrIntrinsic intrinsic) {
    var op = intrinsic.Op;
    if (IrViews.IsViewOperation(op))
      return this.ViewOperation(intrinsic);
    var isWritten = WritesInteger(intrinsic, this.Has);
    if (IrViews.IsEndianOnView(intrinsic) || (isWritten && IsByteAccess(op)))
      return this.EndianAccess(intrinsic);
    if (isWritten)
      return this.IntegerMember(intrinsic);

    var arguments = intrinsic.Arguments.Select(this.Expression).ToList();
    var first = intrinsic.Arguments.Count > 0 ? intrinsic.Arguments[0].Type : IrType.Void;
    if (first.IsFloat && this.FloatIntrinsic(op, first, arguments) is { } written)
      return written;
    if (first.IsInteger && op is IrIntrinsicOp.Min or IrIntrinsicOp.Max)
      return Call("System.Math." + op, arguments[0], arguments[1]);
    if (first.IsInteger && op == IrIntrinsicOp.Abs)
      return first.IsSigned ? Call("System.Math.Abs", arguments[0]) : arguments[0];

    switch (op) {
      case IrIntrinsicOp.BitsFloat when first.Representation == IrType.I64:
        return Call("System.BitConverter.Int64BitsToDouble", arguments[0]);
      case IrIntrinsicOp.BitsFloat when first.Representation == IrType.I32:
        return this.Has(VbNetCapabilities.SingleBits) ? Call("System.BitConverter.Int32BitsToSingle", arguments[0])
          : Call("System.BitConverter.ToSingle", Call("System.BitConverter.GetBytes", arguments[0]), new VnLiteral("0"));
      case IrIntrinsicOp.ArrayOf:
        return new VnNewArray(this.TypeName(intrinsic.Type.Element!), null, arguments);
      case IrIntrinsicOp.ArrayCopy:
        return Call("System.Array.Copy", [.. arguments]);
      case IrIntrinsicOp.ArrayClear:
        return new VnInvoke(this.Helper(VbNetHelpers.Clear), arguments);
      case IrIntrinsicOp.ArrayFill:
        return new VnInvoke(this.Helper(VbNetHelpers.Fill), arguments);
      case IrIntrinsicOp.FormatBoolDotNet:
        return new VnTernary(arguments[0], new VnString("True"), new VnString("False"));
      case IrIntrinsicOp.FormatBoolEcma:
        return new VnTernary(arguments[0], new VnString("true"), new VnString("false"));
      case IrIntrinsicOp.FormatDotNet or IrIntrinsicOp.FormatEcma when first.IsInteger:
        return Method(arguments[0], "ToString", new VnName(Invariant));
      case IrIntrinsicOp.FormatRadix when NumberTextOperations.RadixOf(intrinsic) is { } form:
        return this.Radix(first, arguments[0], form.Radix, form.MinDigits, form.Upper, form.Mode);
      case IrIntrinsicOp.RegexTest:
        return this.RegexTest(intrinsic, arguments[0]);
      case IrIntrinsicOp.ParseIntEcma when this.Has(VbNetCapabilities.ExactFloatParse):
        return new VnInvoke(this.Helper(VbNetHelpers.ParseInt), [arguments[0], arguments.Count > 1 ? arguments[1] : new VnLiteral("0")]);
      default:
        return this.StringIntrinsic(intrinsic, arguments) ?? this.Inexpressible(op.ToString());
    }
  }

  /// <summary>
  /// The digits of an integer: the framework's own for a decimal number with a sign and for the
  /// hexadecimal bits, <c>PlyRadix</c> of the bits or the magnitude for any other radix.
  /// </summary>
  private VnInvoke Radix(IrType type, VnExpression value, int radix, int digits, bool upper, RadixMode mode) {
    var least = digits.ToString(CultureInfo.InvariantCulture);
    if (mode == RadixMode.SignMagnitude && radix == 10)
      return digits <= 1 ? Method(value, "ToString", new VnName(Invariant)) : Method(value, "ToString", new VnString("D" + least), new VnName(Invariant));
    if (mode == RadixMode.TwoComplement && radix == 16)
      return Method(value, "ToString", new VnString((upper ? "X" : "x") + least), new VnName(Invariant));

    var signed = mode == RadixMode.SignMagnitude && type.IsSigned;
    var bits = type.IsSigned && !signed ? this.Convert(type, Unsigned(type.Bits), value, IrConversion.Wrap) : value;
    return new(this.Helper(signed ? VbNetHelpers.RadixSigned : VbNetHelpers.Radix),
      [Call(signed ? "CLng" : "CULng", bits), new VnLiteral(radix.ToString(CultureInfo.InvariantCulture)), new VnLiteral(least), new VnLiteral(upper ? "True" : "False")]);
  }

  /// <summary>
  /// A floating-point operation the backend writes: through <c>System.Math</c>, the result of a
  /// <c>Single</c> rounded back with <c>CSng</c>; the minimum and maximum where the framework orders
  /// the zeros, otherwise <c>PlyMin</c>/<c>PlyMax</c>; <see langword="null"/> for any other.
  /// </summary>
  private VnExpression? FloatIntrinsic(IrIntrinsicOp op, IrType type, List<VnExpression> arguments) {
    var single = type.Representation == IrType.F32;
    VnExpression Rounded(VnExpression result) => single ? Call("CSng", result) : result;
    switch (op) {
      case IrIntrinsicOp.Sqrt:
        return Rounded(Call("System.Math.Sqrt", arguments[0]));
      case IrIntrinsicOp.Abs:
        return Call("System.Math.Abs", arguments[0]);
      case IrIntrinsicOp.Floor:
        return Rounded(Call("System.Math.Floor", arguments[0]));
      case IrIntrinsicOp.Ceiling:
        return Rounded(Call("System.Math.Ceiling", arguments[0]));
      case IrIntrinsicOp.Truncate:
        return Rounded(Call("System.Math.Truncate", arguments[0]));
      case IrIntrinsicOp.RoundEven:
        return Rounded(Call("System.Math.Round", arguments[0]));
      case IrIntrinsicOp.RoundAway:
        return Rounded(Call("System.Math.Round", arguments[0], new VnName("System.MidpointRounding.AwayFromZero")));
      case IrIntrinsicOp.RoundHalfUp:
        return Rounded(new VnInvoke(this.Helper(VbNetHelpers.RoundHalfUp), [single ? Call("CDbl", arguments[0]) : arguments[0]]));
      case IrIntrinsicOp.Min or IrIntrinsicOp.Max:
        var method = op == IrIntrinsicOp.Min ? "Min" : "Max";
        return this.Has(VbNetCapabilities.SignedZeroMinMax) ? Call("System.Math." + method, arguments[0], arguments[1])
          : new VnInvoke(this.Helper(op == IrIntrinsicOp.Min ? VbNetHelpers.Min : VbNetHelpers.Max), [arguments[0], arguments[1]]);
      case IrIntrinsicOp.Sign:
        return Call("System.Math.Sign", arguments[0]);
      case IrIntrinsicOp.FloatBits when single:
        return this.Has(VbNetCapabilities.SingleBits) ? Call("System.BitConverter.SingleToInt32Bits", arguments[0])
          : Call("System.BitConverter.ToInt32", Call("System.BitConverter.GetBytes", arguments[0]), new VnLiteral("0"));
      case IrIntrinsicOp.FloatBits:
        return Call("System.BitConverter.DoubleToInt64Bits", arguments[0]);
      case IrIntrinsicOp.FormatDotNet when this.Has(VbNetCapabilities.ShortestFloatText):
        return Method(arguments[0], "ToString", new VnName(Invariant));
      case IrIntrinsicOp.FormatEcma when this.Has(VbNetCapabilities.ShortestFloatText):
        return new VnInvoke(this.Helper(VbNetHelpers.FormatEcma), [arguments[0]]);
      case IrIntrinsicOp.FixedEcma when this.Has(VbNetCapabilities.ShortestFloatText):
        return new VnInvoke(this.Helper(VbNetHelpers.Fixed), arguments);
      case IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32:
        return new VnInvoke(this.Helper(VbNetHelpers.Word(op == IrIntrinsicOp.ToInt32 ? "Integer" : "UInteger", this.Checks)), [arguments[0]]);
      default:
        return null;
    }
  }

  /// <summary>A string operation of the IR through <c>System.String</c>, comparing by code unit; <see langword="null"/> for one it has no form of.</summary>
  private VnExpression? StringIntrinsic(IrIntrinsic intrinsic, List<VnExpression> arguments) {
    bool Unit(int index) => intrinsic.Arguments[index].Type.Representation == IrType.U16;
    VnExpression Needle(int index) => Unit(index) ? Character(arguments[index]) : arguments[index];
    switch (intrinsic.Op) {
      case IrIntrinsicOp.StrConcat:
        return Call("System.String.Concat", [.. arguments]);
      case IrIntrinsicOp.StrLength:
        return new VnMember(arguments[0], "Length");
      case IrIntrinsicOp.StrCodeUnitAt:
        return Call("System.Convert.ToUInt16", Method(arguments[0], "Chars", arguments[1]));
      case IrIntrinsicOp.StrFromCodeUnit:
        return new VnNew("System.String", [Character(arguments[0]), new VnLiteral("1")]);
      case IrIntrinsicOp.StrRepeat when Unit(0):
        return new VnNew("System.String", [Character(arguments[0]), arguments[1]]);
      case IrIntrinsicOp.StrRepeat:
        return new VnInvoke(this.Helper(VbNetHelpers.Repeat), arguments);
      case IrIntrinsicOp.StrSubstring:
        return Method(arguments[0], "Substring", [.. arguments.Skip(1)]);
      case IrIntrinsicOp.StrEquals:
        return Call("System.String.Equals", arguments[0], arguments[1]);
      case IrIntrinsicOp.StrCompareOrdinal:
        return Call("System.Math.Sign", Call("System.String.CompareOrdinal", arguments[0], arguments[1]));
      case IrIntrinsicOp.StrIndexOf when Unit(1):
        return Method(arguments[0], "IndexOf", [Needle(1), .. arguments.Skip(2)]);
      case IrIntrinsicOp.StrIndexOf:
        return Method(arguments[0], "IndexOf", [arguments[1], .. arguments.Skip(2), new VnName(Ordinal)]);
      case IrIntrinsicOp.StrStartsWith when !Unit(1):
        return Method(arguments[0], "StartsWith", arguments[1], new VnName(Ordinal));
      case IrIntrinsicOp.StrEndsWith when !Unit(1):
        return Method(arguments[0], "EndsWith", arguments[1], new VnName(Ordinal));
      case IrIntrinsicOp.StrContains when !Unit(1):
        return Method(arguments[0], "Contains", arguments[1]);
      case IrIntrinsicOp.StrContains:
        return new VnBinary(Method(arguments[0], "IndexOf", Needle(1)), ">=", new VnLiteral("0"));
      case IrIntrinsicOp.StrReplaceAll:
        return Method(arguments[0], "Replace", Needle(1), Needle(2));
      case IrIntrinsicOp.StrLastIndexOf when Unit(1):
        return Method(arguments[0], "LastIndexOf", [Needle(1), .. arguments.Skip(2)]);
      case var trim when IsTrim(intrinsic, WhitespaceSet.Ecma):
        return Method(arguments[0], trim.ToString()["Str".Length..], this.Outer(this._shared[WhiteSpace]));
      case var trim when IsTrim(intrinsic, WhitespaceSet.DotNet) && this.Has(VbNetCapabilities.WhiteSpaceTrim):
        return Method(arguments[0], trim.ToString()["Str".Length..]);
      case IrIntrinsicOp.StrFromCodeUnits:
        return new VnInvoke(this.Helper(arguments.Count == 1 ? VbNetHelpers.FromCodeUnits : VbNetHelpers.FromCodeUnitRange), arguments);
      case IrIntrinsicOp.StrSplit:
        return this.Split(intrinsic, arguments);
      case IrIntrinsicOp.StrPadStart or IrIntrinsicOp.StrPadEnd:
        return this.Pad(intrinsic, arguments);
      case IrIntrinsicOp.StrReplaceFirst:
        return new VnInvoke(this.Helper(VbNetHelpers.ReplaceFirst), arguments);
      case IrIntrinsicOp.StrJoin:
        return Call("System.String.Join", arguments[0], arguments[1]);
      default:
        return null;
    }
  }

}
