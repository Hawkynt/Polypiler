// SPDX-License-Identifier: MIT
namespace Polypiler.Core.Backends.CSharp;

/// <summary>
/// The limb access of a test profile whose widest native integer is narrow (<see cref="CSharpProfile.Narrow8"/>,
/// ADR 0303): <see cref="Polypiler.Core.IR.IrIntrinsicOp.Limb"/> and
/// <see cref="Polypiler.Core.IR.IrIntrinsicOp.WithLimb"/> on the <c>uint</c> or <c>ulong</c> that holds
/// the limbs. They are the representation of such a profile, as a byte machine addresses one byte of a
/// value, and move bits without computing on them; a position outside the type or a width outside 1 to 8
/// reads 0 and writes nothing.
/// </summary>
public static class CSharpLimbHelpers {

  /// <summary>The limb of a <c>uint</c>.</summary>
  public static CSharpHelper Limb32 { get; } = Reading("Limb32", "uint", 32, "1u");

  /// <summary>The limb of a <c>ulong</c>.</summary>
  public static CSharpHelper Limb64 { get; } = Reading("Limb64", "ulong", 64, "1UL");

  /// <summary>A <c>uint</c> with one limb replaced.</summary>
  public static CSharpHelper WithLimb32 { get; } = Writing("WithLimb32", "uint", 32, "1u");

  /// <summary>A <c>ulong</c> with one limb replaced.</summary>
  public static CSharpHelper WithLimb64 { get; } = Writing("WithLimb64", "ulong", 64, "1UL");

  private static CSharpHelper Reading(string name, string type, int bits, string one) => new(name, "byte", type + " value, int position, int width", [
    $"if (position < 0 || position >= {bits} || width < 1 || width > 8) {{",
    "  return 0;",
    "}",
    $"return (byte)((value >> position) & (({one} << width) - {one}));"
  ]);

  private static CSharpHelper Writing(string name, string type, int bits, string one) => new(name, type, type + " value, int position, int width, byte limb", [
    $"if (position < 0 || position >= {bits} || width < 1 || width > 8) {{",
    "  return value;",
    "}",
    $"{type} mask = (({one} << width) - {one}) << position;",
    $"return (value & ~mask) | ((({type})limb << position) & mask);"
  ]);

}
