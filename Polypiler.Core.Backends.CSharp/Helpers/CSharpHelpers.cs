// SPDX-License-Identifier: MIT
namespace Polypiler.Core.Backends.CSharp;

/// <summary>
/// The helpers the C# backend writes itself, for the forms that are no operation of the IR helper library:
/// a discard, <c>Array.Fill</c> and <c>Array.Clear</c>, and the copy of a range of an array and the cut of a string,
/// which check the range as the IR does and throw the <c>IndexOutOfRangeException</c> of its trap where .NET would
/// throw an <c>ArgumentException</c> (#2600).
/// </summary>
internal static class CSharpHelpers {

  private const string Base = "global::System.";

  /// <summary>Evaluates an expression for its effects where the language has no discard.</summary>
  public static CSharpHelper Ignore { get; } = new("Ignore", "void", "T value", [], "<T>");

  /// <summary><c>Array.Fill</c> as a loop.</summary>
  public static CSharpHelper Fill { get; } = new("Fill", "void", "T[] array, T value", [
    "for (int index = 0; index < array.Length; ++index) {",
    "  array[index] = value;",
    "}"
  ], "<T>");

  /// <summary>The range outside its array or its string: the trap <c>IndexOutOfRange</c> of the IR.</summary>
  private const string OutOfRange = "  throw new " + Base + "IndexOutOfRangeException();";

  /// <summary>
  /// <c>Array.Copy</c> of a range that the IR's check passed: both ranges inside their arrays, else
  /// <c>IndexOutOfRangeException</c>, before anything is copied, where .NET throws an
  /// <c>ArgumentOutOfRangeException</c> or an <c>ArgumentException</c>. The positions are <c>long</c>, which
  /// an <c>int</c> and a <c>uint</c> of the IR both convert to, as for the overload of <c>Array.Copy</c> it calls.
  /// </summary>
  public static CSharpHelper ArrayCopy { get; } = new("ArrayCopy", "void", "T[] source, long sourceIndex, T[] target, long targetIndex, long length", [
    "if (sourceIndex < 0 || targetIndex < 0 || length < 0 || sourceIndex > source.Length - length || targetIndex > target.Length - length) {",
    OutOfRange,
    "}",
    Base + "Array.Copy(source, sourceIndex, target, targetIndex, length);"
  ], "<T>");

  /// <summary><c>String.Substring(Int32, Int32)</c> of a range inside the string, else <c>IndexOutOfRangeException</c>, where .NET throws an <c>ArgumentOutOfRangeException</c>.</summary>
  public static CSharpHelper Substring { get; } = new("CheckedSubstring", "string", "string text, int start, int length", [
    "if (start < 0 || length < 0 || start > text.Length - length) {",
    OutOfRange,
    "}",
    "return text.Substring(start, length);"
  ]);

  /// <summary><c>String.Substring(Int32)</c> of a start inside <c>[0, length]</c>, else <c>IndexOutOfRangeException</c>, where .NET throws an <c>ArgumentOutOfRangeException</c>.</summary>
  public static CSharpHelper SubstringFrom { get; } = new("CheckedSubstringFrom", "string", "string text, int start", [
    "if (start < 0 || start > text.Length) {",
    OutOfRange,
    "}",
    "return text.Substring(start);"
  ]);

  /// <summary><c>Array.Clear</c> of a whole array, through the overload that takes a range.</summary>
  public static CSharpHelper Clear { get; } = new("Clear", "void", Base + "Array array", [
    Base + "Array.Clear(array, 0, array.Length);"
  ]);

}
