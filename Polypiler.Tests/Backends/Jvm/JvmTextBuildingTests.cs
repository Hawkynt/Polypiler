using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Text built by count, from code units and in a radix on the JVM (#2927), run by <c>java -Xverify:all</c> and
/// compared with what node 22 and .NET write.
/// </summary>
[TestFixture]
public sealed class JvmTextBuildingTests {

  private static readonly IrType _units = IrType.Array(IrType.U16);
  private static readonly IrLocal _text = L("s", IrType.String);
  private static readonly IrLocal _filler = L("filler", IrType.String);
  private static readonly IrLocal _unit = L("unit", IrType.U16);
  private static readonly IrLocal _array = L("units", _units);
  private static readonly IrLocal _count = L("n", IrType.I32);
  private static readonly IrLocal _length = L("length", IrType.I32);

  private static IrFunction Text(string name, IrIntrinsicOp op, IrType result, IrLocal[] parameters, params IrExpr[] arguments)
    => Function(name, result, parameters, new IrReturn(new IrIntrinsic(op, result, arguments)));

  private static IrModule Module() => new("Texts", [
    Text("Repeat", IrIntrinsicOp.StrRepeat, IrType.String, [_text, _count], R(_text), R(_count)),
    Text("RepeatUnit", IrIntrinsicOp.StrRepeat, IrType.String, [_unit, _count], R(_unit), R(_count)),
    Text("Thrice", IrIntrinsicOp.StrRepeat, IrType.String, [_text], R(_text), I(3)),
    Text("Never", IrIntrinsicOp.StrRepeat, IrType.String, [_text], R(_text), I(0)),
    Text("Minus", IrIntrinsicOp.StrRepeat, IrType.String, [_text], R(_text), I(-1)),
    Text("Of", IrIntrinsicOp.StrFromCodeUnits, IrType.String, [_array], R(_array)),
    Text("OfRange", IrIntrinsicOp.StrFromCodeUnits, IrType.String, [_array, _count, _length], R(_array), R(_count), R(_length)),
    Text("Units", IrIntrinsicOp.StrToCodeUnits, _units, [_text], R(_text)),
    Text("PadStart", IrIntrinsicOp.StrPadStart, IrType.String, [_text, _count, _filler], R(_text), R(_count), R(_filler)),
    Text("PadEnd", IrIntrinsicOp.StrPadEnd, IrType.String, [_text, _count, _filler], R(_text), R(_count), R(_filler)),
    Text("CodePoint", IrIntrinsicOp.StrCodePointAt, IrType.I32, [_text, _count], R(_text), R(_count)),
    Text("Next", IrIntrinsicOp.StrNextCodePoint, IrType.I32, [_text, _count], R(_text), R(_count))
  ]);

  private static string Java(string text) {
    var written = new StringBuilder("\"");
    foreach (var unit in text)
      written.Append(unit is >= ' ' and <= '~' ? unit.ToString() : $"\\u{(int)unit:x4}");
    return written.Append('"').ToString();
  }

  /// <summary>Prints every expression on a line of its own, code units outside ASCII escaped, an exception as its class.</summary>
  private static string[] Lines(JvmProfile profile, IrModule module, IEnumerable<string> expressions, string setup = "") {
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    return RunHarness(JvmEmitter.Emit(module, profile), $$"""
      public class Harness {
        interface Call { Object run(); }
        static void show(Call call) {
          StringBuilder line = new StringBuilder();
          try {
            for (char unit : String.valueOf(call.run()).toCharArray())
              if (unit >= ' ' && unit <= '~') line.append(unit); else line.append('<').append(Integer.toHexString(unit)).append('>');
          } catch (IndexOutOfBoundsException e) {
            line.append("IndexOutOfBounds");
          } catch (RuntimeException e) {
            line.append(e.getClass().getSimpleName());
          }
          System.out.println(line + ";");
        }
        public static void main(String[] args) {
          {{setup}}
      {{string.Join("\n", expressions.Select(expression => $"    show(() -> {expression});"))}}
        }
      }
      """).Split('\n').Select(line => line[..^1]).ToArray();
  }

  private static void Agree(JvmProfile profile, params (string Call, string Expected)[] rows)
    => Assert.That(Lines(profile, Module(), rows.Select(row => $"Texts.{row.Call}")), Is.EqualTo(rows.Select(row => row.Expected)));

  private static IEnumerable<TestCaseData> Profiles() => JvmProfile.Names.Select(name => new TestCaseData(JvmProfile.Parse(name)).SetArgDisplayNames(name));

  /// <summary>Test design 1, 2, 3, 13 and 15: node's <c>repeat</c>; a negative count traps, also a constant one.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void StrRepeat_IsNodesRepeat(JvmProfile profile) => Agree(profile,
    ("Repeat(\"ab\", 3)", "ababab"), ("Repeat(\"ab\", 1)", "ab"), ("Repeat(\"ab\", 0)", ""), ("Repeat(\"\", 5)", ""),
    ("Repeat(\"ab\", -1)", "ArithmeticException"), ("Repeat(\"ab\", Integer.MIN_VALUE)", "ArithmeticException"), ("Repeat(null, 1)", "NullPointerException"),
    ("RepeatUnit('0', 7)", "0000000"), ("RepeatUnit((char)0xd83d, 2)", "<d83d><d83d>"), ("RepeatUnit('0', 0)", ""), ("RepeatUnit('0', -1)", "ArithmeticException"),
    ("Thrice(\"ab\")", "ababab"), ("Never(\"ab\")", ""), ("Minus(\"ab\")", "ArithmeticException"));

  /// <summary>A repetition longer than any array traps on Java 8 before it is built.</summary>
  [Test]
  public void StrRepeat_BeyondTheLongestText_TrapsOnJava8() => Agree(JvmProfile.Java8, ("Repeat(\"ab\", Integer.MAX_VALUE)", "ArithmeticException"));

  /// <summary>Test design 4, 5, 13 and 15: an array and its ranges as text, and back.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void CodeUnits_BecomeTextAndBack(JvmProfile profile) {
    const string Units = "new char[] { 'a', (char)0xd83d, 'z', 0 }";
    Agree(profile,
      ($"Of({Units})", "a<d83d>z<0>"), ("Of(new char[0])", ""), ("Of(null)", "NullPointerException"),
      ($"OfRange({Units}, 0, 4)", "a<d83d>z<0>"), ($"OfRange({Units}, 1, 2)", "<d83d>z"), ($"OfRange({Units}, 4, 0)", ""), ($"OfRange({Units}, 3, 1)", "<0>"),
      ($"OfRange({Units}, 3, 2)", "IndexOutOfBounds"), ($"OfRange({Units}, 5, 0)", "IndexOutOfBounds"), ($"OfRange({Units}, -1, 1)", "IndexOutOfBounds"),
      ($"OfRange({Units}, 1, -1)", "IndexOutOfBounds"), ($"OfRange({Units}, 1, Integer.MAX_VALUE)", "IndexOutOfBounds"), ("OfRange(null, 0, 0)", "NullPointerException"),
      ("Units(\"\").length", "0"), ("Units(\"a\\ud83dz\").length", "3"), ("Of(Texts.Units(\"a\\ud83dz\"))", "a<d83d>z"), ("Units(null)", "NullPointerException"));
  }

  /// <summary>A text, a length, a filler and what node's <c>padStart</c> and <c>padEnd</c> give.</summary>
  private static readonly (string Text, int Length, string Filler, string Start, string End)[] _pads = [
    ("7", 3, "0", "007", "700"), ("abc", 2, "0", "abc", "abc"), ("abc", 3, "0", "abc", "abc"), ("abc", 4, "0", "0abc", "abc0"),
    ("abc", 8, "xyz", "xyzxyabc", "abcxyzxy"), ("abc", 9, "xyz", "xyzxyzabc", "abcxyzxyz"), ("abc", 10, "xyz", "xyzxyzxabc", "abcxyzxyzx"),
    ("abc", 9, "", "abc", "abc"), ("", 2, "long", "lo", "lo"), ("abc", -1, "0", "abc", "abc"), ("abc", int.MinValue, "0", "abc", "abc"), ("", 0, "x", "", "")
  ];

  /// <summary>Test design 6, 7, 13 and 15.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void Padding_IsNodesPadding(JvmProfile profile) => Agree(profile, [
    .. _pads.Select(row => ($"PadStart({Java(row.Text)}, {row.Length}, {Java(row.Filler)})", row.Start)),
    .. _pads.Select(row => ($"PadEnd({Java(row.Text)}, {row.Length}, {Java(row.Filler)})", row.End)),
    ("PadStart(null, 1, \"0\")", "NullPointerException"), ("PadEnd(\"a\", 2, null)", "NullPointerException")
  ]);

  /// <summary>Test design 8, 9, 13 and 15: a pair, its low half and two lone surrogates.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void CodePoints_AreNodesCodePoints(JvmProfile profile) {
    const string Text = "\"a\\ud83d\\ude00\\ud83dz\\ude00\"";
    int[] points = [97, 128512, 56832, 55357, 122, 56832];
    int[] widths = [1, 2, 1, 1, 1, 1];
    Agree(profile, [
      .. points.Select((point, index) => ($"CodePoint({Text}, {index})", point.ToString(CultureInfo.InvariantCulture))),
      .. widths.Select((width, index) => ($"Next({Text}, {index})", width.ToString(CultureInfo.InvariantCulture))),
      ($"CodePoint({Text}, -1)", "IndexOutOfBounds"), ($"CodePoint({Text}, 6)", "IndexOutOfBounds"), ("CodePoint(\"\", 0)", "IndexOutOfBounds"),
      ($"Next({Text}, -1)", "IndexOutOfBounds"), ($"Next({Text}, 6)", "IndexOutOfBounds"), ("Next(null, 0)", "NullPointerException")
    ]);
  }

  private static IrModule RadixModule(IEnumerable<(IrType Type, long Value, int Radix, int Digits, bool Upper, RadixMode Mode)> rows)
    => new("Texts", [.. rows.Select((row, index) => {
      var value = L("x", row.Type);
      return Function($"R{index}", IrType.String, [value], new IrReturn(NumberTextOperations.Radix(R(value), row.Radix, row.Digits, row.Upper, row.Mode)));
    })]);

  private static string Argument(IrType type, long value) => type.Kind switch {
    IrTypeKind.I8 or IrTypeKind.U8 => $"(byte){value}",
    IrTypeKind.I16 => $"(short){value}",
    IrTypeKind.U16 => $"(char){value}",
    IrTypeKind.I32 or IrTypeKind.U32 => $"(int){value}L",
    _ => value == long.MinValue ? "Long.MIN_VALUE" : $"{value}L"
  };

  private static string[] Radixes(JvmProfile profile, IReadOnlyList<(IrType Type, long Value, int Radix, int Digits, bool Upper, RadixMode Mode)> rows, string setup = "")
    => Lines(profile, RadixModule(rows), rows.Select((row, index) => $"Texts.R{index}({Argument(row.Type, row.Value)})"), setup);

  /// <summary>Test design 10 and 15: the bits of every type as .NET's <c>Convert.ToString</c> writes them.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void FormatRadix_OfTwosComplement_IsDotNetsText(JvmProfile profile) {
    var rows = new List<(IrType, long, int, int, bool, RadixMode)>();
    var expected = new List<string>();
    void Add(IrType type, long value, Func<int, string> text) {
      foreach (var radix in new[] { 2, 8, 16 }) {
        rows.Add((type, value, radix, 0, false, RadixMode.TwoComplement));
        expected.Add(text(radix));
      }
    }

    foreach (var value in new sbyte[] { sbyte.MinValue, -1, 0, 1, sbyte.MaxValue })
      Add(IrType.I8, value, radix => Convert.ToString((byte)value, radix));
    foreach (var value in new byte[] { 0, 1, 128, byte.MaxValue })
      Add(IrType.U8, value, radix => Convert.ToString(value, radix));
    foreach (var value in new short[] { short.MinValue, -1, 0, 1, short.MaxValue })
      Add(IrType.I16, value, radix => Convert.ToString(value, radix));
    foreach (var value in new ushort[] { 0, 32768, ushort.MaxValue })
      Add(IrType.U16, value, radix => Convert.ToString((short)value, radix));
    foreach (var value in new[] { int.MinValue, -1, 0, 1, int.MaxValue })
      Add(IrType.I32, value, radix => Convert.ToString(value, radix));
    foreach (var value in new uint[] { 0, 0x80000000, uint.MaxValue })
      Add(IrType.U32, value, radix => Convert.ToString((int)value, radix));
    foreach (var value in new[] { long.MinValue, -1, 0, 1, long.MaxValue })
      Add(IrType.I64, value, radix => Convert.ToString(value, radix));
    foreach (var value in new[] { 0, long.MinValue, -1 })
      Add(IrType.U64, value, radix => Convert.ToString(value, radix));
    Assert.That(Radixes(profile, rows), Is.EqualTo(expected));
  }

  /// <summary>Integers, a radix and what node's <c>toString(radix)</c> gives, a <c>BigInt</c> for 64 bits.</summary>
  private static readonly (IrType Type, long Value, int Radix, string Text)[] _signed = [
    (IrType.I8, -128, 16, "-80"), (IrType.I8, 127, 36, "3j"), (IrType.U8, 255, 16, "ff"), (IrType.U8, 255, 10, "255"),
    (IrType.I16, -32768, 2, "-1000000000000000"), (IrType.U16, 65535, 8, "177777"),
    (IrType.I32, 0, 16, "0"), (IrType.I32, 1, 3, "1"), (IrType.I32, 2, 2, "10"), (IrType.I32, 35, 36, "z"), (IrType.I32, 36, 36, "10"), (IrType.I32, -1, 16, "-1"),
    (IrType.I32, int.MinValue, 16, "-80000000"), (IrType.I32, int.MinValue, 2, "-10000000000000000000000000000000"), (IrType.I32, int.MaxValue, 36, "zik0zj"), (IrType.I32, -46655, 36, "-zzz"),
    (IrType.I32, -255, 10, "-255"), (IrType.U32, uint.MaxValue, 36, "1z141z3"), (IrType.U32, uint.MaxValue, 10, "4294967295"),
    (IrType.I64, long.MinValue, 16, "-8000000000000000"), (IrType.I64, long.MinValue, 36, "-1y2p0ij32e8e8"), (IrType.I64, long.MaxValue, 36, "1y2p0ij32e8e7"),
    (IrType.U64, -1, 2, new string('1', 64)), (IrType.U64, -1, 10, "18446744073709551615"), (IrType.U64, -1, 36, "3w5e11264sgsf")
  ];

  /// <summary>Test design 10 and 15: the digits of the magnitude behind the sign.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void FormatRadix_OfSignAndMagnitude_IsNodesText(JvmProfile profile)
    => Assert.That(Radixes(profile, [.. _signed.Select(row => (row.Type, row.Value, row.Radix, 0, false, RadixMode.SignMagnitude))]), Is.EqualTo(_signed.Select(row => row.Text)));

  /// <summary>Test design 11 and 15: zeros up to the digits wanted, behind the sign, as .NET's <c>"x"</c> and <c>"D"</c> pad.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void FormatRadix_PadsTheDigits(JvmProfile profile) {
    int[] widths = [0, 1, 2, 3, 4, 99];
    var rows = widths.SelectMany(width => new[] {
      (IrType.I32, 0xABCL, 16, width, false, RadixMode.TwoComplement), (IrType.I32, 0xABCL, 16, width, true, RadixMode.TwoComplement),
      (IrType.I32, -123L, 10, width, false, RadixMode.SignMagnitude), (IrType.U64, 0L, 10, width, false, RadixMode.SignMagnitude)
    }).ToList();
    var expected = widths.SelectMany(width => new[] {
      0xABC.ToString($"x{width}", CultureInfo.InvariantCulture), 0xABC.ToString($"X{width}", CultureInfo.InvariantCulture),
      (-123).ToString($"D{width}", CultureInfo.InvariantCulture), 0.ToString($"D{width}", CultureInfo.InvariantCulture)
    });
    Assert.That(Radixes(profile, rows), Is.EqualTo(expected));
  }

  /// <summary>Test design 12: a Turkish default locale has no say in the letters.</summary>
  [Test]
  public void FormatRadix_InUpperCase_IgnoresTheDefaultLocale()
    => Assert.That(Radixes(JvmProfile.Default, [(IrType.I32, 18, 19, 0, true, RadixMode.SignMagnitude), (IrType.I32, 18, 19, 3, true, RadixMode.SignMagnitude)],
      "java.util.Locale.setDefault(new java.util.Locale.Builder().setLanguage(\"tr\").setRegion(\"TR\").build());"), Is.EqualTo(new[] { "I", "00I" }));

  /// <summary>Operands that branch and effects keep their order, and two calls share one helper.</summary>
  [Test]
  public void Operands_AreEvaluatedOnceAndInOrder() {
    var flag = L("flag", IrType.Bool);
    IrExpr Choose(IrExpr whenTrue, IrExpr whenFalse) => new IrConditional(R(flag), whenTrue, whenFalse);
    IrExpr Pad(IrIntrinsicOp op) => new IrIntrinsic(op, IrType.String, [
      Choose(new IrStrConst("a"), new IrStrConst("b")), Choose(I(3), I(4)), Choose(new IrStrConst("0"), new IrStrConst("1"))
    ]);
    var module = new IrModule("Texts", [
      Function("Both", IrType.String, [flag], new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [Pad(IrIntrinsicOp.StrPadStart), Pad(IrIntrinsicOp.StrPadEnd)])))
    ]);
    Assert.That(Lines(JvmProfile.Default, module, [
      "Texts.Both(true)", "Texts.Both(false)",
      "java.util.Arrays.stream(Texts.class.getDeclaredMethods()).filter(m -> m.getName().startsWith(\"$\")).count()"
    ]), Is.EqualTo(new[] { "00aa00", "111bb111", "1" }));
  }

  /// <summary>A constant count from 0 on needs no helper where the class library repeats a text itself.</summary>
  [TestCase("jvm/8", 1)]
  [TestCase("jvm/17", 0)]
  [TestCase("jvm/21", 0)]
  public void StrRepeat_OfAConstantCount_IsTheLibrarysFromJava17(string profile, int helpers) {
    var module = new IrModule("Texts", [Text("Thrice", IrIntrinsicOp.StrRepeat, IrType.String, [_text], R(_text), I(3))]);
    Assert.That(Lines(JvmProfile.Parse(profile), module, ["Texts.class.getDeclaredMethods().length - 1"]), Is.EqualTo(new[] { helpers.ToString(CultureInfo.InvariantCulture) }));
  }

  /// <summary>Every string operation of the IR has a form.</summary>
  [Test]
  public void EveryStringOperation_IsSupported() {
    IrExpr Operand(IrIntrinsicOp op, IrType type, int index)
      => op is IrIntrinsicOp.StrTrim or IrIntrinsicOp.StrTrimStart or IrIntrinsicOp.StrTrimEnd && index == 1 ? StringOperations.Set(WhitespaceSet.Ecma) : R(L($"p{index}", type));
    foreach (var op in StringOperations.Operations)
      foreach (var (result, arguments) in StringOperations.Signatures(op)) {
        var operands = arguments.Select((type, index) => Operand(op, type, index)).ToArray();
        var module = new IrModule("Texts", [Text("F", op, result, [.. arguments.Select((type, index) => operands[index] is IrLocalRef local ? local.Local : L($"p{index}", type))], operands)]);
        Assert.That(JvmEmitter.Check(module), Is.Empty, op.ToString());
      }
  }

  /// <summary>Test design 14: an operation that has no form yet is refused by name.</summary>
  [Test]
  public void FixedDotNet_StaysRefused() {
    var number = L("x", IrType.F64);
    var module = new IrModule("Texts", [Function("F", IrType.String, [number], new IrReturn(NumberTextOperations.Fixed(IrIntrinsicOp.FixedDotNet, R(number), 2)))]);
    Assert.That(JvmEmitter.Check(module).Select(problem => (problem.Code, problem.Message)),
      Is.EqualTo(new[] { (JvmEmitter.UnsupportedIntrinsicCode, "intrinsic 'FixedDotNet' is not supported by the JVM backend") }));
  }

}
