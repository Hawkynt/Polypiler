namespace Polypiler.Core.Backends.VisualBasic.Net;

/// <summary>
/// The arbitrary-precision integer (#3280): .NET's conversion of a <c>BigInteger</c> to <c>Double</c>
/// cuts the bits it does not keep, where the IR rounds to nearest, ties to even.
/// </summary>
public static partial class VbNetHelpers {

  /// <summary>The .NET type of an integer of any size, from .NET Framework 4 on.</summary>
  public const string BigInteger = "System.Numerics.BigInteger";

  /// <summary><c>PlyBigToDouble(x)</c>: the nearest <c>Double</c>, an infinity beyond the largest finite one.</summary>
  public const string BigToDouble = "PlyBigToDouble";

  /// <summary>
  /// What a <c>Long</c> holds is converted by the hardware. Of a larger magnitude of n bytes, which has
  /// 8n - 8 to 8n - 1 bits, the leading 55 to 62 are kept, the lowest set when a bit cut off was, so that
  /// the one rounding of the <c>Long</c> is the right one; the scaling after it is exact or overflows.
  /// </summary>
  private static VnMethod BigToDoubleDeclaration() {
    VnExpression x = N("x"), magnitude = N("magnitude"), cut = N("cut"), kept = N("kept");
    return Function(BigToDouble, "Double", [new("x", BigInteger, false)],
      When(B(B(x, ">=", N("Long.MinValue")), "AndAlso", B(x, "<=", N("Long.MaxValue"))), new VnReturn(Call("CDbl", Call("CLng", x)))),
      new VnDim("magnitude", BigInteger, Call(BigInteger + ".Abs", x)),
      new VnDim("cut", "Integer", B(B(new VnMember(new VnInvoke(new VnMember(magnitude, "ToByteArray"), []), "Length"), "*", L("8")), "-", L("63"))),
      new VnDim("kept", "Long", Call("CLng", B(magnitude, ">>", cut))),
      When(B(B(Call("CType", kept, N(BigInteger)), "<<", cut), "<>", magnitude), Set("kept", "=", B(kept, "Or", L("1L")))),
      new VnDim("result", "Double", B(Call("CDbl", kept), "*", Call("System.Math.Pow", L("2.0"), cut))),
      new VnReturn(new VnTernary(B(new VnMember(x, "Sign"), "<", L("0")), new VnUnary("-", N("result")), N("result"))));
  }

}
