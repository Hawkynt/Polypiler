using System.Globalization;

namespace Polypiler.Core.Frontends.AArch64.Decoding;

/// <summary>
/// The names the disassembly text uses: registers, conditions, shifts, extensions, prefetch operations and
/// hints. The spellings are those <c>llvm-mc</c> prints (the preferred disassembly of the Arm ARM in lower
/// case); the named hints and prefetch operations are the ones the pinned <c>llvm-mc</c> names without
/// further target features, copied as constants.
/// </summary>
internal static class A64Tables {

  private static readonly string[] _conditions = ["eq", "ne", "hs", "lo", "mi", "pl", "vs", "vc", "hi", "ls", "ge", "lt", "gt", "le", "al", "nv"];

  private static readonly string[] _shifts = ["lsl", "lsr", "asr", "ror"];

  private static readonly string[] _extends = ["uxtb", "uxth", "uxtw", "uxtx", "sxtb", "sxth", "sxtw", "sxtx"];

  // prfop = type:target:policy (Arm ARM C6.2.248): PLD, PLI, PST; L1, L2, L3, SLC; KEEP, STRM. 24 is IR.
  private static readonly string[] _prefetches = [
    "pldl1keep", "pldl1strm", "pldl2keep", "pldl2strm", "pldl3keep", "pldl3strm", "pldslckeep", "pldslcstrm",
    "plil1keep", "plil1strm", "plil2keep", "plil2strm", "plil3keep", "plil3strm", "plislckeep", "plislcstrm",
    "pstl1keep", "pstl1strm", "pstl2keep", "pstl2strm", "pstl3keep", "pstl3strm", "pstslckeep", "pstslcstrm", "ir"];

  /// <summary>The text of a condition.</summary>
  public static string Condition(int code) => _conditions[code];

  /// <summary>The text of a shift.</summary>
  public static string Shift(A64Shift shift) => _shifts[(int)shift];

  /// <summary>The text of an extension.</summary>
  public static string Extend(A64Extend extend) => _extends[(int)extend];

  /// <summary>A register's name: <c>x0</c>..<c>x30</c> or <c>w0</c>..<c>w30</c>, and for 31 <c>sp</c>/<c>wsp</c> or <c>xzr</c>/<c>wzr</c>.</summary>
  public static string Register(int number, bool is64, bool stackPointer)
    => number == 31 ? (stackPointer ? (is64 ? "sp" : "wsp") : (is64 ? "xzr" : "wzr")) : (is64 ? "x" : "w") + number.ToString(CultureInfo.InvariantCulture);

  /// <summary>A decimal immediate: <c>#12</c>, <c>#-8</c>.</summary>
  public static string Decimal(long value) => "#" + value.ToString(CultureInfo.InvariantCulture);

  /// <summary>A hexadecimal immediate: <c>#0xff</c>.</summary>
  public static string Hex(ulong value) => "#0x" + value.ToString("x", CultureInfo.InvariantCulture);

  /// <summary>The immediate of an exception-generating instruction: <c>#0</c> for zero, hexadecimal otherwise.</summary>
  public static string ExceptionImmediate(ulong value) => value == 0 ? "#0" : Hex(value);

  /// <summary>A prefetch operation: its name where it has one, <c>#n</c> otherwise.</summary>
  public static string Prefetch(int operation) => operation < _prefetches.Length ? _prefetches[operation] : Decimal(operation);

  /// <summary>A hint: its name where the pinned <c>llvm-mc</c> gives one without target features, <c>hint #n</c> otherwise.</summary>
  public static string Hint(int number) => number switch {
    0 => "nop",
    1 => "yield",
    2 => "wfe",
    3 => "wfi",
    4 => "sev",
    5 => "sevl",
    6 => "dgh",
    20 => "csdb",
    48 => "stshh keep",
    49 => "stshh strm",
    50 => "shuh",
    51 => "shuh ph",
    52 => "stcph",
    _ => "hint " + Decimal(number)
  };

}
