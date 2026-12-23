using System.Globalization;
using System.Numerics;

namespace Polypiler.Core.Frontends.Arm32.Decoding;

/// <summary>
/// The names the disassembly text uses: registers, conditions and shifts, spelled as <c>llvm-mc</c> prints them (the
/// unified assembler language of the Arm ARM in lower case), and the expansion of a modified immediate (Arm ARM
/// A5.2.4).
/// </summary>
internal static class A32Tables {

  private static readonly string[] _conditions = ["eq", "ne", "hs", "lo", "mi", "pl", "vs", "vc", "hi", "ls", "ge", "lt", "gt", "le", ""];

  private static readonly string[] _shifts = ["lsl", "lsr", "asr", "ror", "rrx"];

  /// <summary>The suffix of a condition; empty for <see cref="ArmCondition.Al"/>.</summary>
  public static string Condition(ArmCondition condition) => _conditions[(int)condition];

  /// <summary>The text of a shift.</summary>
  public static string Shift(ArmShift shift) => _shifts[(int)shift];

  /// <summary>A register's name: <c>r0</c>..<c>r12</c>, <c>sp</c>, <c>lr</c>, <c>pc</c>.</summary>
  public static string Register(uint number) => number switch {
    13 => "sp",
    14 => "lr",
    15 => "pc",
    _ => "r" + number.ToString(CultureInfo.InvariantCulture)
  };

  /// <summary>A mnemonic with its <c>s</c> suffix and condition: <c>adds</c>, <c>addeq</c>, <c>addseq</c>.</summary>
  public static string Mnemonic(string name, bool setFlags, ArmCondition condition) => name + (setFlags ? "s" : "") + Condition(condition);

  /// <summary>A decimal immediate: <c>#12</c>, <c>#-8</c>.</summary>
  public static string Decimal(long value) => "#" + value.ToString(CultureInfo.InvariantCulture);

  /// <summary>The value of a modified immediate: the low byte rotated right by twice the top four bits (ARMExpandImm).</summary>
  public static uint ExpandImmediate(uint imm12) => BitOperations.RotateRight(imm12 & 0xFF, (int)(imm12 >> 8) * 2);

  /// <summary>
  /// The text of a modified immediate. Its value where the encoding is the one with the smallest rotation that gives
  /// that value (the encoding an assembler picks), signed unless <paramref name="unsigned"/>; otherwise the byte and
  /// the rotation, <c>#1, #28</c>, so that the text assembles back to the same word, as <c>llvm-mc</c> prints it.
  /// </summary>
  public static string ModifiedImmediate(uint imm12, bool unsigned) {
    var value = ExpandImmediate(imm12);
    var rotation = 0u;
    while (BitOperations.RotateLeft(value, (int)rotation * 2) > 0xFF)
      rotation++;
    if (rotation == imm12 >> 8)
      return unsigned ? Decimal(value) : Decimal((int)value);
    return $"{Decimal(imm12 & 0xFF)}, {Decimal((imm12 >> 8) * 2)}";
  }

}
