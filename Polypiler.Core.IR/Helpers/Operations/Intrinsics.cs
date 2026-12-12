// SPDX-License-Identifier: MIT
namespace Polypiler.Core.IR;

/// <summary>
/// The operations of the IR that C# has no method for, as the helpers call them: each method is
/// imported as its operation (<see cref="HelperOperationSources.Intrinsics"/>), never as a function,
/// and its body computes the operation in .NET, so that the helpers run as ordinary C# as well.
/// </summary>
public static partial class HelperOperations {

  /// <summary>The operation <see cref="IrIntrinsicOp.RoundHalfUp"/>: ECMA-262's <c>Math.round</c>.</summary>
  /// <param name="value">The number.</param>
  public static double IntrinsicRoundHalfUp(double value) => RoundHalfUp(value);

  /// <summary>The operation <see cref="IrIntrinsicOp.ToInt32"/>: ECMA-262's <c>ToInt32</c>, which a helper takes a whole number within the range of <c>int</c> through.</summary>
  /// <param name="value">The number.</param>
  public static int IntrinsicToInt32(double value) => ToInt32(value);

  /// <summary>The operation <see cref="IrIntrinsicOp.ToUint32"/>: ECMA-262's <c>ToUint32</c>, which a helper takes a whole number within the range of <c>uint</c> through.</summary>
  /// <param name="value">The number.</param>
  public static uint IntrinsicToUint32(double value) => ToUint32(value);

  /// <summary>The operation <see cref="IrIntrinsicOp.HighWord"/>: the upper 32 bits of a <c>long</c>.</summary>
  /// <param name="value">The integer.</param>
  public static uint IntrinsicHighWord(long value) => (uint)((ulong)value >> 32);

  /// <summary>The operation <see cref="IrIntrinsicOp.JoinWords"/>: the <c>long</c> of a high and a low limb.</summary>
  /// <param name="high">The upper 32 bits.</param>
  /// <param name="low">The lower 32 bits.</param>
  public static long IntrinsicJoinWords(uint high, uint low) => (long)(((ulong)high << 32) | low);

  /// <summary>The operation <see cref="IrIntrinsicOp.UnitAtUnchecked"/>: the code unit at an index the caller has checked.</summary>
  /// <param name="text">The string.</param>
  /// <param name="index">The index, within the string.</param>
  public static ushort IntrinsicCodeUnitAt(string text, int index) => text[index];

  /// <summary>The operation <see cref="IrIntrinsicOp.SubstringUnchecked"/>: a range the caller has checked.</summary>
  /// <param name="text">The string.</param>
  /// <param name="start">The first code unit, within the string.</param>
  /// <param name="length">The number of code units, within the string.</param>
  public static string IntrinsicSubstring(string text, int start, int length) => text.Substring(start, length);

  /// <summary>The operation <see cref="IrIntrinsicOp.IndexOfUnchecked"/>: the first start of a needle at or after a position the caller has checked.</summary>
  /// <param name="text">The string searched.</param>
  /// <param name="needle">The string sought.</param>
  /// <param name="from">The first start looked at, within <c>[0, length]</c>.</param>
  public static int IntrinsicIndexOf(string text, string needle, int from) => text.IndexOf(needle, from, System.StringComparison.Ordinal);

}
