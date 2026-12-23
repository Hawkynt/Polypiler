using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR.Strings;

/// <summary>
/// The meaning of the operations of the encoded strings (#379), which the interpreter runs: a string is
/// an <see cref="IrText"/>, an integer a <see cref="long"/>, an array of code units a <see cref="byte"/>
/// or a <see cref="ushort"/> array. An operation that has no result for its operands throws the
/// <see cref="IrTrapException"/> it names.
/// </summary>
public static class StringEvaluators {

  /// <summary>Evaluates a node of a well-typed module on the values of its arguments.</summary>
  /// <param name="intrinsic">A node <see cref="StringOpcodes.Handles"/> accepts.</param>
  /// <param name="arguments">The values of its arguments.</param>
  /// <returns>The value of the node.</returns>
  /// <exception cref="IrTrapException">The operation traps.</exception>
  public static object Evaluate(IrIntrinsic intrinsic, IReadOnlyList<object> arguments) {
    ArgumentNullException.ThrowIfNull(intrinsic);
    ArgumentNullException.ThrowIfNull(arguments);
    IrText Text(int index) => (IrText)arguments[index];
    long Integer(int index) => (long)arguments[index];
    var encoding = intrinsic.Type.Encoding;
    switch (intrinsic.Op) {
      case IrIntrinsicOp.StrLen:
        return Length(Text(0), (IndexUnit)Integer(1));
      case IrIntrinsicOp.StrAt:
        return At(Text(0), Integer(1), (IndexUnit)Integer(2));
      case IrIntrinsicOp.StrSlice:
        return Slice(Text(0), Integer(1), Integer(2), (IndexUnit)Integer(3), (SliceBoundary)Integer(4));
      case IrIntrinsicOp.StrEq:
        return Text(0).Units.SequenceEqual(Text(1).Units);
      case IrIntrinsicOp.StrCmp:
        return (long)Compare(Text(0), Text(1));
      case IrIntrinsicOp.StrConcat:
        return new IrText(encoding!.Value, arguments.SelectMany(argument => ((IrText)argument).Units));
      case IrIntrinsicOp.StrFromUnits:
        return FromUnits(encoding!.Value, Units(arguments[0]), (UnitsPolicy)Integer(1));
      case IrIntrinsicOp.StrUnits:
        var text = Text(0);
        return text.Encoding == TextEncoding.Utf16Le ? text.Units.ToArray() : text.Units.Select(unit => (byte)unit).ToArray();
      case IrIntrinsicOp.StrFromScalar:
        return new IrText(encoding!.Value, Utf.Encode(encoding.Value, Integer(0)) ?? throw new IrTrapException(IrTrap.InvalidCast));
      default:
        return new IrText(encoding!.Value, arguments.Select(argument => (ushort)(long)argument));
    }
  }

  /// <summary>The length of a string in a unit.</summary>
  /// <param name="text">The string.</param>
  /// <param name="unit">The unit.</param>
  /// <returns>The count of code units, or of scalars and ill-formed subparts.</returns>
  public static long Length(IrText text, IndexUnit unit) {
    ArgumentNullException.ThrowIfNull(text);
    return unit == IndexUnit.CodeUnit ? text.Units.Length : Utf.Segments(text.Encoding, text.Units).Count;
  }

  /// <summary>The code unit or the scalar at an index.</summary>
  /// <param name="text">The string.</param>
  /// <param name="index">The index in the unit.</param>
  /// <param name="unit">The unit.</param>
  /// <returns>The code unit, or the scalar (U+FFFD for an ill-formed subpart).</returns>
  /// <exception cref="IrTrapException"><see cref="IrTrap.IndexOutOfRange"/>: the index is outside the string.</exception>
  public static long At(IrText text, long index, IndexUnit unit) {
    ArgumentNullException.ThrowIfNull(text);
    if (unit == IndexUnit.CodeUnit)
      return index >= 0 && index < text.Units.Length ? text.Units[(int)index] : throw new IrTrapException(IrTrap.IndexOutOfRange);

    var segments = Utf.Segments(text.Encoding, text.Units);
    return index >= 0 && index < segments.Count ? segments[(int)index].Scalar : throw new IrTrapException(IrTrap.IndexOutOfRange);
  }

  /// <summary>A range of a string.</summary>
  /// <param name="text">The string.</param>
  /// <param name="start">The first index, in the unit.</param>
  /// <param name="length">The length, in the unit.</param>
  /// <param name="unit">The unit.</param>
  /// <param name="boundary">What a cut in code units inside a scalar does.</param>
  /// <returns>The string of the range.</returns>
  /// <exception cref="IrTrapException">
  /// <see cref="IrTrap.IndexOutOfRange"/>: the range is not within the string;
  /// <see cref="IrTrap.InvalidCast"/>: a cut falls inside a scalar under <see cref="SliceBoundary.Trap"/>.
  /// </exception>
  public static IrText Slice(IrText text, long start, long length, IndexUnit unit, SliceBoundary boundary) {
    ArgumentNullException.ThrowIfNull(text);
    var segments = Utf.Segments(text.Encoding, text.Units);
    var count = unit == IndexUnit.CodeUnit ? text.Units.Length : segments.Count;
    if (start < 0 || length < 0 || length > count - start)
      throw new IrTrapException(IrTrap.IndexOutOfRange);

    int Offset(long index) => index == segments.Count ? text.Units.Length : segments[(int)index].Start;
    var (from, to) = unit == IndexUnit.CodeUnit ? ((int)start, (int)(start + length)) : (Offset(start), Offset(start + length));
    // A cut inside a well-formed sequence splits a scalar; inside an ill-formed subpart nothing is split that was whole.
    bool Inside(int cut) => segments.Any(segment => segment.WellFormed && cut > segment.Start && cut < segment.Start + segment.Length);
    if (boundary == SliceBoundary.Trap && (Inside(from) || Inside(to)))
      throw new IrTrapException(IrTrap.InvalidCast);

    return new(text.Encoding, text.Units.Skip(from).Take(to - from));
  }

  /// <summary>The order of two strings by code unit: -1, 0 or 1, a proper prefix first.</summary>
  /// <param name="left">The first string.</param>
  /// <param name="right">The second string.</param>
  /// <returns>The sign of the comparison.</returns>
  public static int Compare(IrText left, IrText right) {
    ArgumentNullException.ThrowIfNull(left);
    ArgumentNullException.ThrowIfNull(right);
    var shared = Math.Min(left.Units.Length, right.Units.Length);
    for (var index = 0; index < shared; ++index)
      if (left.Units[index] != right.Units[index])
        return left.Units[index] < right.Units[index] ? -1 : 1;

    return left.Units.Length.CompareTo(right.Units.Length) switch { < 0 => -1, 0 => 0, _ => 1 };
  }

  /// <summary>A string of code units, checked as a policy says.</summary>
  /// <param name="encoding">The encoding.</param>
  /// <param name="units">The code units.</param>
  /// <param name="policy">The policy.</param>
  /// <returns>The string.</returns>
  /// <exception cref="IrTrapException"><see cref="IrTrap.InvalidCast"/>: the units are ill formed under <see cref="UnitsPolicy.Validate"/>.</exception>
  public static IrText FromUnits(TextEncoding encoding, IReadOnlyList<ushort> units, UnitsPolicy policy) => policy switch {
    UnitsPolicy.Validate => Utf.IsWellFormed(encoding, units) ? new(encoding, units) : throw new IrTrapException(IrTrap.InvalidCast),
    UnitsPolicy.Lossy => new(encoding, Utf.Lossy(encoding, units)),
    _ => new(encoding, units)
  };

  /// <summary>The code units of an array of <c>u8</c> or <c>u16</c>, as the interpreter or a caller hands it over.</summary>
  private static ushort[] Units(object array) => array switch {
    byte[] bytes => [.. bytes.Select(unit => (ushort)unit)],
    char[] characters => [.. characters.Select(unit => (ushort)unit)],
    _ => (ushort[])array
  };

}
