using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Tests.String;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The text operations of JavaScript on the JVM (#2894): <see cref="IrIntrinsicOp.FormatEcma"/> of a double,
/// <see cref="IrIntrinsicOp.ParseIntEcma"/> and <see cref="IrIntrinsicOp.RegexTest"/>, run by <c>java -Xverify:all</c>
/// and compared with what node writes, parses and matches.
/// </summary>
[TestFixture]
public sealed class JvmEcmaTextTests {

  private static readonly IrLocal _number = L("x", IrType.F64);
  private static readonly IrLocal _text = L("s", IrType.String);
  private static readonly IrLocal _radix = L("radix", IrType.I32);

  private static IrModule FormatModule() => new("Ecma", [
    Function("Format", IrType.String, [_number], new IrReturn(new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [R(_number)])))
  ]);

  private static IrModule ParseModule() => new("Ecma", [
    Function("Parse", IrType.F64, [_text], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [R(_text)]))),
    Function("ParseRadix", IrType.F64, [_text, _radix], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [R(_text), R(_radix)])))
  ]);

  private static IrModule RegexModule(params (string Pattern, string Flags)[] patterns)
    => new("Ecma", [.. patterns.Select((row, index) => Function($"T{index}", IrType.Bool, [_text], new IrReturn(RegexOperations.Test(R(_text), row.Pattern, row.Flags))))]);

  /// <summary>A Java string literal, every code unit outside printable ASCII an octal or <c>\u</c> escape that javac reads inside the literal.</summary>
  private static string Java(string text) {
    var written = new StringBuilder("\"");
    foreach (var unit in text)
      written.Append(unit switch {
        '"' or '\\' => "\\" + unit,
        < ' ' => "\\" + Convert.ToString(unit, 8).PadLeft(3, '0'),
        <= '~' => unit.ToString(),
        _ => $"\\u{(int)unit:x4}"
      });
    return written.Append('"').ToString();
  }

  private static string Lines(JvmProfile profile, IrModule module, IEnumerable<string> expressions) {
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    return RunHarness(JvmEmitter.Emit(module, profile), $$"""
      public class Harness {
        public static void main(String[] args) {
      {{string.Join("\n", expressions.Select(expression => $"    System.out.println({expression});"))}}
        }
      }
      """);
  }

  private static IEnumerable<TestCaseData> Profiles() => JvmProfile.Names.Select(name => new TestCaseData(JvmProfile.Parse(name)).SetArgDisplayNames(name));

  /// <summary>Test design 1: every double of the reference vectors, 20,000 of every magnitude, as node writes it.</summary>
  [Test]
  public void FormatEcma_WritesTheReferenceVectorsOfNode() {
    var output = RunHarness(JvmEmitter.Emit(FormatModule()), $$"""
      import java.nio.file.*;
      public class Harness {
        public static void main(String[] args) throws Exception {
          int count = 0, wrong = 0;
          for (String line : Files.readAllLines(Paths.get({{Java(NumberTextModules.VectorsPath)}}))) {
            String[] parts = line.trim().split(" ");
            if (!parts[0].equals("f64")) continue;
            ++count;
            String text = Ecma.Format(Double.longBitsToDouble(Long.parseUnsignedLong(parts[1], 16)));
            if (!text.equals(parts[3]) && ++wrong <= 10) System.out.println(parts[1] + " " + text + " for " + parts[3]);
          }
          System.out.println(count + " " + wrong);
        }
      }
      """);
    Assert.That(output, Is.EqualTo("20000 0"));
  }

  /// <summary>Doubles by their Java spelling and what node 22 prints for them.</summary>
  private static readonly (string Value, string Text)[] _formats = [
    ("0.0", "0"), ("-0.0", "0"), ("7.0", "7"), ("-7.0", "-7"), ("0.5", "0.5"), ("-1.5", "-1.5"), ("0.1 + 0.2", "0.30000000000000004"),
    ("Double.NaN", "NaN"), ("Double.POSITIVE_INFINITY", "Infinity"), ("Double.NEGATIVE_INFINITY", "-Infinity"),
    ("1e-7", "1e-7"), ("-1.5e-7", "-1.5e-7"), ("1e-6", "0.000001"), ("9.99999999999999e-7", "9.99999999999999e-7"), ("1.5e-6", "0.0000015"),
    ("1e20", "100000000000000000000"), ("1e21", "1e+21"), ("-1e21", "-1e+21"), ("999999999999999900000.0", "999999999999999900000"), ("1.25e21", "1.25e+21"),
    ("9007199254740991.0", "9007199254740991"), ("9007199254740992.0", "9007199254740992"), ("9007199254740994.0", "9007199254740994"), ("-9007199254740994.0", "-9007199254740994"),
    ("4294967296.0", "4294967296"), ("9223372036854775807.0", "9223372036854776000"), ("123456789012345680000.0", "123456789012345680000"),
    ("Double.MIN_VALUE", "5e-324"), ("-Double.MIN_VALUE", "-5e-324"), ("Double.MIN_VALUE * 2", "1e-323"), ("Double.MIN_VALUE * 3", "1.5e-323"),
    ("Double.MIN_NORMAL", "2.2250738585072014e-308"), ("Double.MIN_NORMAL - Double.MIN_VALUE", "2.225073858507201e-308"),
    ("Double.MAX_VALUE", "1.7976931348623157e+308"), ("0x1p-44", "5.684341886080802e-14"), ("2e23", "2e+23"), ("1.0 / 3", "0.3333333333333333")
  ];

  /// <summary>Test design 2, 3, 4 and 12: the limits of the notations, of the integer path and of the doubles, in every profile.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void FormatEcma_AtItsLimits_IsNodesText(JvmProfile profile)
    => Assert.That(Lines(profile, FormatModule(), _formats.Select(row => $"Ecma.Format({row.Value})")), Is.EqualTo(string.Join('\n', _formats.Select(row => row.Text))));

  private static IrModule FixedModule(params int[] digits) => new("Ecma", [
    .. digits.Distinct().Select(count => Function($"Fixed{count}", IrType.String, [_number], new IrReturn(NumberTextOperations.Fixed(IrIntrinsicOp.FixedEcma, R(_number), count))))
  ]);

  /// <summary>A double by its Java spelling, the digits, and what <c>toFixed</c> of node 22 writes.</summary>
  private static readonly (string Value, int Digits, string Text)[] _fixed = [
    ("123.456", 15, "123.456000000000003"), ("0.5", 0, "1"), ("1.5", 0, "2"), ("2.5", 0, "3"), ("-2.5", 0, "-3"), ("0.125", 2, "0.13"), ("-0.125", 2, "-0.13"),
    ("1.005", 2, "1.00"), ("8.345", 2, "8.35"), ("1.45", 1, "1.4"), ("9.995", 2, "9.99"), ("99.5", 0, "100"),
    ("0.0", 0, "0"), ("-0.0", 2, "0.00"), ("-0.001", 2, "-0.00"), ("-0.4", 0, "-0"),
    ("0.1", 100, "0.1000000000000000055511151231257827021181583404541015625" + new string('0', 45)), ("Double.MIN_VALUE", 0, "0"), ("Double.MIN_VALUE", 100, "0." + new string('0', 100)),
    ("1000000000000000128.0", 1, "1000000000000000128.0"), ("1e20", 2, "100000000000000000000.00"), ("999999999999999900000.0", 0, "999999999999999868928"), ("999999999999999900000.0", 3, "999999999999999868928.000"),
    ("1e21", 2, "1e+21"), ("-1e21", 0, "-1e+21"), ("Double.MAX_VALUE", 2, "1.7976931348623157e+308"),
    ("Double.NaN", 2, "NaN"), ("Double.POSITIVE_INFINITY", 1, "Infinity"), ("Double.NEGATIVE_INFINITY", 1, "-Infinity")
  ];

  /// <summary><c>toFixed</c> (#2967), test design 1 to 7 and 9: ties, signs, the limits of the digits and of the magnitude, in every profile.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void FixedEcma_AtItsLimits_IsNodesText(JvmProfile profile)
    => Assert.That(Lines(profile, FixedModule([.. _fixed.Select(row => row.Digits)]), _fixed.Select(row => $"Ecma.Fixed{row.Digits}({row.Value})")), Is.EqualTo(string.Join('\n', _fixed.Select(row => row.Text))));

  /// <summary><c>toFixed</c>, test design 8: every double of the reference vectors with 0, 2 and 100 digits; the CRC-32 is that of the texts node 22.24.0 writes.</summary>
  [Test]
  public void FixedEcma_OfTheReferenceVectors_IsNodesText() {
    var output = RunHarness(JvmEmitter.Emit(FixedModule(0, 2, 100)), $$"""
      import java.nio.file.*;
      public class Harness {
        public static void main(String[] args) throws Exception {
          int count = 0;
          java.util.zip.CRC32 sum = new java.util.zip.CRC32();
          for (String line : Files.readAllLines(Paths.get({{Java(NumberTextModules.VectorsPath)}}))) {
            String[] parts = line.trim().split(" ");
            if (!parts[0].equals("f64")) continue;
            ++count;
            double x = Double.longBitsToDouble(Long.parseUnsignedLong(parts[1], 16));
            sum.update((Ecma.Fixed0(x) + " " + Ecma.Fixed2(x) + " " + Ecma.Fixed100(x) + "\n").getBytes("US-ASCII"));
          }
          System.out.println(count + " " + Long.toHexString(sum.getValue()));
        }
      }
      """);
    Assert.That(output, Is.EqualTo("20000 fe3d4aa5"));
  }

  /// <summary><c>toFixed</c>, test design 10: two calls share one helper, which brings the text of a large number and its shortest digits.</summary>
  [Test]
  public void FixedEcma_CalledTwice_HasOneHelper()
    => Assert.That(Lines(JvmProfile.Default, FixedModule(1, 2), ["java.util.Arrays.stream(Ecma.class.getDeclaredMethods()).map(m -> m.getName()).filter(m -> m.startsWith(\"$\")).sorted().toList()"]),
      Is.EqualTo("[$fixedEcma, $formatEcma, $shortest]"));

  /// <summary>A text, a radix (<see langword="null"/> for none) and what node 22 gives, as Java prints the double.</summary>
  private static readonly (string Text, int? Radix, string Value)[] _parses = [
    ("", null, "NaN"), ("12", null, "12.0"), ("12px", null, "12.0"), ("px", null, "NaN"), ("-", null, "NaN"), ("+5", null, "5.0"), ("-7", null, "-7.0"), ("-0", null, "-0.0"),
    ("\t\u00A0\uFEFF42", null, "42.0"), ("\u00851", null, "NaN"), ("\u0663", null, "NaN"), ("1\uFF12", null, "1.0"),
    ("0x1F", null, "31.0"), ("0X1f", 16, "31.0"), ("-0x10", null, "-16.0"), ("0x", null, "NaN"), ("0x10", 10, "0.0"), ("0", null, "0.0"), ("0b1", null, "0.0"), ("0x1", 36, "1189.0"),
    ("1", 1, "NaN"), ("1", 37, "NaN"), ("1", -1, "NaN"), ("102", 2, "2.0"), ("zz", 36, "1295.0"), ("z", 35, "NaN"), ("7a", 0, "7.0"),
    ("9999999999", null, "9.999999999E9"), ("99999999999", null, "9.9999999999E10"), ("zzzzzzzzzz", 36, "3.656158440062975E15"),
    ("9007199254740993", null, "9.007199254740992E15"), ("ffffffffffffffff", 16, "1.8446744073709552E19"), ("-ffffffffffffffff", 16, "-1.8446744073709552E19"),
    ("11111111111111111111111111111111111111111111111111111", 2, "9.007199254740991E15"), ("777777777777777777777", 8, "9.223372036854776E18"),
    ("vvvvvvvvvvvvv", 32, "3.6893488147419103E19"), ("zzzzzzzzzzzzzz", 36, "6.140942214464815E21"), ("000000000000066666666666666", 7, "6.78223072848E11")
  ];

  /// <summary>Test design 5, 6, 7 and 12: every class of text and radix, in every profile.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void ParseIntEcma_IsNodesNumber(JvmProfile profile) {
    var calls = _parses.Select(row => row.Radix is { } radix ? $"Ecma.ParseRadix({Java(row.Text)}, {radix})" : $"Ecma.Parse({Java(row.Text)})");
    Assert.That(Lines(profile, ParseModule(), calls), Is.EqualTo(string.Join('\n', _parses.Select(row => row.Value))));
  }

  /// <summary>Test design 5 and 6: the texts of every parser in the radices of the shared module, a number beyond the largest double and long runs of digits, bit by bit.</summary>
  [Test]
  public void ParseIntEcma_OfTheSharedTexts_AgreesBitByBit() {
    var texts = NumberTextModules.Texts.Append(new string('9', 400)).Append("1" + new string('0', 60) + "1").ToList();
    int[] radices = [0, 2, 3, 7, 10, 16, 32, 36];
    var calls = texts.SelectMany(text => radices.Select(radix => (text, radix))).ToList();
    var expected = calls.Select(call => BitConverter.DoubleToInt64Bits(NumberTextOperations.ParseIntEcma(call.text, call.radix) is var value && double.IsNaN(value) ? BitConverter.Int64BitsToDouble(0x7FF8000000000000) : value));
    var output = Lines(JvmProfile.Default, ParseModule(), calls.Select(call => $"Double.doubleToLongBits(Ecma.ParseRadix({Java(call.text)}, {call.radix}))"));
    Assert.That(output, Is.EqualTo(string.Join('\n', expected.Select(bits => bits.ToString(CultureInfo.InvariantCulture)))));
  }

  /// <summary>Test design 8, 9 and 12: every pattern on every subject as node matches it, in every profile.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void RegexTest_MatchesWhatNodeMatches(JvmProfile profile) {
    var table = RegularExpressionTestTests.NodeTable;
    var module = RegexModule([.. table.Select(row => (row.Pattern, row.Flags))]);
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    var output = RunHarness(JvmEmitter.Emit(module, profile), $$"""
      public class Harness {
        public static void main(String[] args) throws Exception {
          String[] subjects = { {{string.Join(", ", RegularExpressionTestTests.NodeSubjects.Select(Java))}} };
          for (int row = 0; row < {{table.Count}}; ++row) {
            StringBuilder line = new StringBuilder();
            for (String subject : subjects) line.append((boolean)Ecma.class.getMethod("T" + row, String.class).invoke(null, subject) ? '1' : '0');
            System.out.println(line);
          }
        }
      }
      """);
    Assert.That(output.Split('\n'), Is.EqualTo(table.Select(row => row.Matches)));
  }

  /// <summary>Test design 9: the empty pattern matches every text, a repeated empty alternative ends, and a long text is walked once.</summary>
  [Test]
  public void RegexTest_OfEmptyAndRepeatedPatterns_Ends() {
    var module = RegexModule(("", ""), ("^(?:a|)*$", ""), ("^(a*)*$", ""));
    var output = Lines(JvmProfile.Default, module, [
      "Ecma.T0(\"\")", "Ecma.T0(\"x\")", "Ecma.T1(\"aaa\")", "Ecma.T1(\"aab\")", "Ecma.T2(new String(new char[5000]).replace('\\0', 'a') + 'b')"
    ]);
    Assert.That(output, Is.EqualTo("true\ntrue\ntrue\nfalse\nfalse"));
  }

  private const string TooManyStates = "a regular expression with too many states is not supported by the JVM backend";

  private static void IsRefusedForItsStates(string pattern) {
    var module = RegexModule((pattern, ""));
    Assert.That(JvmEmitter.Check(module).Select(problem => (problem.Code, problem.Message)), Is.EqualTo(new[] { (JvmEmitter.UnsupportedIntrinsicCode, TooManyStates) }));
    Assert.That(() => JvmEmitter.Emit(module), Throws.ArgumentException.With.Message.Contains(TooManyStates));
  }

  /// <summary>Test design 10: the last pattern whose states fit and the first whose do not.</summary>
  [Test]
  public void RegexTest_WithTooManyStates_IsRefused() {
    Assert.That(Lines(JvmProfile.Default, RegexModule(("a{4095}", ""), (@"\W{4095}", "")), ["Ecma.T0(\"a\")", "Ecma.T1(\"a\")"]), Is.EqualTo("false\nfalse"));
    foreach (var pattern in new[] { "a{4096}", "a{5000}" })
      IsRefusedForItsStates(pattern);
  }

  /// <summary>Test design 10: ranges that no string constant holds.</summary>
  [Test, Category("Slow")]
  public void RegexTest_WithMoreRangesThanAConstantHolds_IsRefused()
    => IsRefusedForItsStates("[" + string.Concat(Enumerable.Range(0, 11000).Select(index => (char)(0x3000 + 2 * index))) + "]");

  /// <summary>Test design 11: a text that is null traps as a null reference does.</summary>
  [Test]
  public void NullTexts_AreNullPointerExceptions() {
    var module = new IrModule("Ecma", [.. ParseModule().Functions, .. RegexModule(("a", "")).Functions]);
    var output = RunHarness(JvmEmitter.Emit(module), """
      public class Harness {
        public static void main(String[] args) {
          try { Ecma.Parse(null); } catch (NullPointerException e) { System.out.println("parse"); }
          try { Ecma.T0(null); } catch (NullPointerException e) { System.out.println("test"); }
        }
      }
      """);
    Assert.That(output, Is.EqualTo("parse\ntest"));
  }

  /// <summary>Two functions that write a double share one helper, beside one that writes an integer without it.</summary>
  [Test]
  public void FormatEcma_InTwoFunctions_SharesOneHelper() {
    var integer = L("n", IrType.I32);
    IrStmt Return(IrExpr value) => new IrReturn(new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [value]));
    var module = new IrModule("Ecma", [
      Function("Format", IrType.String, [_number], Return(R(_number))),
      Function("Half", IrType.String, [_number], Return(Bin(IrBinaryOp.Divide, R(_number), new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(2))))),
      Function("Whole", IrType.String, [integer], Return(R(integer)))
    ]);
    Assert.That(Lines(JvmProfile.Default, module, [
      "Ecma.Format(1e21)", "Ecma.Half(3)", "Ecma.Whole(-7)",
      "java.util.Arrays.stream(Ecma.class.getDeclaredMethods()).filter(m -> m.getName().equals(\"$formatEcma\")).count()"
    ]), Is.EqualTo("1e+21\n1.5\n-7\n1"));
  }

}
