using System;
using System.Collections.Generic;

namespace Polypiler.Core.Backends.VBScript;

/// <summary>
/// The bits of a floating-point number and the number of its bits (#3550), IEEE 754-2019, 3.4. VBScript
/// has no cast of bits, so the exponent and the significand are taken apart by arithmetic. <c>Log</c>
/// only estimates the exponent, which the significand then corrects; every other step multiplies or
/// divides by a power of two and is exact. No power of two used here is
/// subnormal. An infinity is the largest <c>Double</c> of its sign and a NaN an error (#3389).
/// </summary>
internal static class VBScriptFloatBitHelpers {

  public const string Significand = "ply_float_parts";
  public const string Bits64 = "ply_f64_bits";
  public const string Bits32 = "ply_f32_bits";
  public const string Number = "ply_bits_float";
  public const string Number64 = "ply_bits_f64";
  public const string Number32 = "ply_bits_f32";

  /// <summary>The helpers each helper calls.</summary>
  public static IReadOnlyDictionary<string, string[]> Dependencies { get; } = new Dictionary<string, string[]>(StringComparer.Ordinal) {
    [Bits64] = [Significand, VBScriptHelpers.IsNegative, VBScriptHelpers.Join64],
    [Bits32] = [Significand, VBScriptHelpers.IsNegative],
    [Number] = [VBScriptHelpers.NaN],
    [Number64] = [Number, VBScriptHelpers.Lo32, VBScriptHelpers.Hi32],
    [Number32] = [Number]
  };

  /// <summary>The order the helpers are written in.</summary>
  public static IReadOnlyList<string> Order { get; } = [Significand, Bits64, Bits32, Number, Number64, Number32];

  /// <summary>The text of each helper.</summary>
  public static IReadOnlyDictionary<string, string> Bodies { get; } = new Dictionary<string, string>(StringComparer.Ordinal) {
    // The significand, in [1, 2), of a normal number above 0; its exponent goes to e.
    [Significand] = """
      Function ply_float_parts(ByVal x, ByRef e)
        e = Int(Log(x) / 0.6931471805599453)
        If e > 1023 Then e = 1023
        If e < -1022 Then e = -1022
        x = x / (2.0 ^ e)
        If x >= 2 Then
          x = x / 2.0
          e = e + 1
        ElseIf x < 1 Then
          x = x * 2.0
          e = e - 1
        End If
        ply_float_parts = x
      End Function
      """,
    [Bits64] = """
      Function ply_f64_bits(ByVal x)
        Dim m, e, hi
        m = Abs(CDbl(x))
        If m < 2.0 ^ (-1022) Then
          m = m * (2.0 ^ 537) * (2.0 ^ 537)
          hi = Int(m / 4294967296.0)
          m = m - hi * 4294967296.0
        Else
          m = ply_float_parts(m, e) * 1048576.0
          hi = Int(m)
          m = (m - hi) * 4294967296.0
          hi = hi + (e + 1022) * 1048576.0
        End If
        If ply_isneg(x) Then hi = hi + 2147483648.0
        ply_f64_bits = ply_join64(hi, m, True)
      End Function
      """,
    [Bits32] = """
      Function ply_f32_bits(ByVal x)
        Dim m, e
        m = Abs(CDbl(x))
        If m >= 2.0 ^ 128 Then
          m = 2139095040.0
        ElseIf m < 2.0 ^ (-126) Then
          m = m * (2.0 ^ 149)
        Else
          m = ply_float_parts(m, e) * 8388608.0
          m = m + (e + 126) * 8388608.0
        End If
        If ply_isneg(x) Then m = m - 2147483648.0
        ply_f32_bits = CLng(m)
      End Function
      """,
    // The number of an exponent field e with the bias b and a fraction m of 2^p steps.
    [Number] = """
      Function ply_bits_float(ByVal negative, ByVal e, ByVal m, ByVal p, ByVal b)
        If e = 2 * b + 1 Then
          If m > 0 Then m = ply_nan()
          m = 1.7976931348623157E+308
        ElseIf e = 0 Then
          m = m / p * (2.0 ^ (1 - b))
        Else
          m = (1.0 + m / p) * (2.0 ^ (e - b))
        End If
        If negative Then m = -m
        ply_bits_float = m
      End Function
      """,
    [Number64] = """
      Function ply_bits_f64(ByRef x)
        Dim hi, e, s
        hi = ply_hi32(x)
        s = hi >= 2147483648.0
        If s Then hi = hi - 2147483648.0
        e = Int(hi / 1048576.0)
        ply_bits_f64 = ply_bits_float(s, e, (hi - e * 1048576.0) * 4294967296.0 + ply_lo32(x), 4503599627370496.0, 1023)
      End Function
      """,
    [Number32] = """
      Function ply_bits_f32(ByVal x)
        Dim e, s
        x = CDbl(x)
        s = x < 0
        If s Then x = x + 2147483648.0
        e = Int(x / 8388608.0)
        ply_bits_f32 = ply_bits_float(s, e, x - e * 8388608.0, 8388608.0, 127)
      End Function
      """
  };

}
