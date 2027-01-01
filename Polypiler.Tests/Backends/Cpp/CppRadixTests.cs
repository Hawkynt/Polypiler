using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The digits of an integer in a radix (#3266), <c>FormatRadix</c> of <c>docs/reference/number-text.md</c>:
/// every row runs in every C++ standard against the interpreter, and rows whose text .NET 10 and node
/// write are given by hand.
/// </summary>
[TestFixture]
public sealed class CppRadixTests {

  private sealed record Row(IrType Type, long Value, int Radix, int Digits, bool Upper, RadixMode Mode);

  private static readonly (IrType Type, long[] Values)[] _values = [
    (IrType.I8, [sbyte.MinValue, -1, 0, sbyte.MaxValue]), (IrType.U8, [0, 10, byte.MaxValue]),
    (IrType.I16, [short.MinValue, -1, 0, short.MaxValue]), (IrType.U16, [0, ushort.MaxValue]),
    (IrType.I32, [int.MinValue, -1, 0, 0xABC, int.MaxValue]), (IrType.U32, [0, uint.MaxValue]),
    (IrType.I64, [long.MinValue, -1, 0, long.MaxValue]), (IrType.U64, [0, 35, -1])
  ];

  private static IrModule Module(IReadOnlyList<Row> rows)
    => new("Texts", [.. rows.Select((row, index) => {
      var value = L("value", row.Type);
      return Function($"R{index}", IrType.String, [value], new IrReturn(NumberTextOperations.Radix(R(value), row.Radix, row.Digits, row.Upper, row.Mode)));
    })]);

  private static string Argument(Row row)
    => row.Type == IrType.U64 ? unchecked((ulong)row.Value).ToString(CultureInfo.InvariantCulture) + "u"
      : row.Value == long.MinValue ? "std::numeric_limits<std::int64_t>::min()"
      : row.Value.ToString(CultureInfo.InvariantCulture);

  private static object Host(Row row) => row.Type.Kind switch {
    IrTypeKind.I8 => (sbyte)row.Value,
    IrTypeKind.U8 => (byte)row.Value,
    IrTypeKind.I16 => (short)row.Value,
    IrTypeKind.U16 => (ushort)row.Value,
    IrTypeKind.I32 => (int)row.Value,
    IrTypeKind.U32 => (uint)row.Value,
    IrTypeKind.I64 => row.Value,
    _ => unchecked((ulong)row.Value)
  };

  /// <summary>What every C++ standard writes, checked against the interpreter.</summary>
  private static string[] Texts(IReadOnlyList<Row> rows) {
    var module = Module(rows);
    var expected = rows.Select((row, index) => (string)Eval(module, $"R{index}", Host(row))!).ToArray();
    var driver = $$"""
      #include "texts.hpp"
      #include <iostream>
      #include <limits>

      int main() {
      {{string.Join('\n', rows.Select((row, index) => $"  std::cout << texts::r{index}({Argument(row)}) << '\\n';"))}}
      }
      """;
    CompileAndRunAllStandards(module, driver, output => Assert.That(output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'), Is.EqualTo(expected)));
    return expected;
  }

  [Test, Category("Slow")]
  public void TwosComplement_WritesTheBitsOfTheType()
    => Texts([.. from type in _values from value in type.Values from radix in new[] { 2, 8, 16 } select new Row(type.Type, value, radix, 0, false, RadixMode.TwoComplement)]);

  [Test, Category("Slow")]
  public void SignAndMagnitude_WritesTheSignInFrontOfTheDigits()
    => Texts([.. from type in _values from value in type.Values from radix in new[] { 2, 10, 16, 36 } select new Row(type.Type, value, radix, 0, false, RadixMode.SignMagnitude)]);

  [Test, Category("Slow")]
  public void Padding_StandsBetweenTheSignAndTheDigits()
    => Texts([.. from width in new[] { 0, 1, 2, 3, 4, 99 }
      from row in new[] {
        new Row(IrType.I32, 0xABC, 16, width, false, RadixMode.TwoComplement), new Row(IrType.I32, 0xABC, 16, width, true, RadixMode.TwoComplement),
        new Row(IrType.I32, -123, 10, width, false, RadixMode.SignMagnitude), new Row(IrType.U64, 0, 10, width, false, RadixMode.SignMagnitude)
      }
      select row]);

  [Test, Category("Slow")]
  public void TheTextsOfDotNetAndNode_AreTheSame()
    => Assert.That(Texts([
      new(IrType.I32, -5, 16, 8, false, RadixMode.TwoComplement), new(IrType.I32, -5, 10, 3, false, RadixMode.SignMagnitude),
      new(IrType.I8, -1, 16, 0, true, RadixMode.TwoComplement), new(IrType.I16, -1, 8, 0, false, RadixMode.TwoComplement),
      new(IrType.I32, -255, 16, 0, true, RadixMode.SignMagnitude), new(IrType.I32, 35, 36, 0, false, RadixMode.SignMagnitude),
      new(IrType.I64, long.MinValue, 2, 0, false, RadixMode.SignMagnitude), new(IrType.I32, 10, 10, 0, true, RadixMode.SignMagnitude)
    ]), Is.EqualTo(new[] { "fffffffb", "-005", "FF", "177777", "-FF", "z", "-1" + new string('0', 63), "10" }));

  [TestCase(0, false, "ply_to_radix<16>(value)")]
  [TestCase(1, false, "ply_to_radix<16>(value)")]
  [TestCase(2, false, "ply_to_radix<16, 2>(value)")]
  [TestCase(0, true, "ply_to_radix<16, 1, true>(value)")]
  public void TheArguments_AreLeftOutWhereTheySayNothing(int digits, bool upper, string call) {
    var module = Module([new(IrType.I32, 0, 16, digits, upper, RadixMode.SignMagnitude)]);
    var code = CppEmitter.Emit(module, CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
    Assert.That(code, Does.Contain($"return {call};"));
  }

}
