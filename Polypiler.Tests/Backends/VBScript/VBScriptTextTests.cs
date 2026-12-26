using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>The test of a regular expression (#3379) and <c>parseInt</c> (#3380) in VBScript, held to values of ECMA-262, to the interpreter and to cscript.</summary>
[TestFixture]
public sealed class VBScriptTextTests {

  /// <summary>A text as a VBScript expression of ASCII characters.</summary>
  private static string Text(string text) => text.Length == 0 ? "\"\"" : string.Join(" & ", text.Select(unit => $"ChrW({(int)unit})"));

  private static IrFunction Matches(string name, string pattern, string flags = "") {
    var subject = L("s", IrType.String);
    return Function(name, IrType.Bool, [subject], new IrReturn(RegexOperations.Test(R(subject), pattern, flags)));
  }

  private static readonly (string Pattern, string Flags, string Subject, bool Expected)[] _tests = [
    ("^[0-9A-Fa-f]*$", "", "09aF", true), ("^[0-9A-Fa-f]*$", "", "", true), ("^[0-9A-Fa-f]*$", "", "0g", false),
    ("^[0-9A-Fa-f]*$", "", "09aF\n", false), ("a$", "", "a\nb", false), ("b", "", "abc", true),
    ("^.$", "", "\u2028", false), ("^.$", "", "\n", false), ("^.$", "", "\u0085", true), ("^.$", "", "\0", true), ("^.$", "", "\uD83D", true),
    (@"^\s$", "", "\u00A0", true), (@"^\s$", "", "\uFEFF", true), (@"^\s$", "", "\u2028", true), (@"^\s$", "", "\u0085", false), (@"^\S$", "", "x", true),
    (@"^\d+$", "", "0129", true), (@"^\d+$", "", "\u0660", false), (@"^\w$", "", "_", true), (@"^\W$", "", "-", true),
    ("^kelvin$", "i", "KeLvIn", true), ("^k$", "i", "\u212A", false), ("^[^a-c]$", "i", "B", false), ("^[^a-c]$", "i", "D", true),
    ("^(?:ab|c)(d)?$", "", "cd", true), ("^(?:ab|c)(d)?$", "", "abc", false), ("^a{2,3}?$", "", "aaa", true), ("^a{2,3}?$", "", "aaaa", false),
    ("[]", "", "abc", false), ("[^]", "", "\n", true), (@"^\$\\z\.$", "", @"$\z.", true)
  ];

  private static IrModule Tests() => new("M", [.. _tests.Select((test, index) => Matches($"T{index}", test.Pattern, test.Flags))]);

  [Test]
  public void EveryTest_IsWrittenAndTheInterpreterAgrees() {
    var module = Tests();
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    Assert.Multiple(() => {
      for (var index = 0; index < _tests.Length; ++index)
        Assert.That(IrInterpreter.Call(module, $"T{index}", [_tests[index].Subject]), Is.EqualTo(_tests[index].Expected), $"/{_tests[index].Pattern}/{_tests[index].Flags} {Text(_tests[index].Subject)}");
    });
  }

  [Test]
  [Category("EndToEnd")]
  public void EveryTest_RunsAsEcmaScriptAnswers() {
    var lines = RunLines(Emit(Tests()), string.Join('\n', _tests.Select((test, index) => $"WScript.Echo test_fmt(T{index}({Text(test.Subject)}))")));
    Assert.That(lines.Select((line, index) => $"{index} {_tests[index].Pattern} {line}"), Is.EqualTo(_tests.Select((test, index) => $"{index} {test.Pattern} {test.Expected}")));
  }

  [Test]
  public void OnePatternIsOneObject_MadeBeforeTheGlobalThatTestsIt() {
    var global = new IrGlobal("ready", IrType.Bool, RegexOperations.Test(new IrStrConst("7"), @"\d", ""));
    var module = new IrModule("M", [Matches("ply_rx1", "a"), Matches("B", "a"), Matches("C", "a", "i"), Function("G", IrType.Bool, [], new IrReturn(new IrGlobalRef(global)))], []) { Globals = [global] };
    var script = Emit(module);
    Assert.Multiple(() => {
      Assert.That(script.Split("= ply_regex(\""), Has.Length.EqualTo(4), "three patterns");
      Assert.That(script, Does.Contain("Function ply_rx1_v(").And.Contain("ply_rx1_v = ply_rx1.Test(s)"));
      Assert.That(script.IndexOf("= ply_regex(\"[0-9]\")", StringComparison.Ordinal), Is.GreaterThan(0).And.LessThan(script.IndexOf("ready = ", StringComparison.Ordinal)));
    });
  }

  [Test]
  [Category("EndToEnd")]
  public void AGlobalInitializedWithATest_HoldsItsAnswer() {
    var global = new IrGlobal("ready", IrType.Bool, RegexOperations.Test(new IrStrConst("7"), @"\d", ""));
    var module = new IrModule("M", [Function("G", IrType.Bool, [], new IrReturn(new IrGlobalRef(global)))], []) { Globals = [global] };
    Assert.That(RunLines(Emit(module), "WScript.Echo test_fmt(G())"), Is.EqualTo(new[] { "True" }));
  }

  [Test]
  public void APatternOutsideTheSubset_IsRefused()
    => Assert.That(VBScriptEmitter.Check(new("M", [Matches("F", @"\ba")])).Select(problem => problem.Message), Has.Some.Contains("RegexTest"));

  /// <summary><c>P(s, r)</c> is <c>parseInt(s, r)</c>, <c>N(s)</c> without a radix, <c>S</c> and <c>U</c> under <c>ToInt32</c> and <c>ToUint32</c>.</summary>
  private static IrModule Numbers() {
    var (text, radix) = (L("s", IrType.String), L("r", IrType.I32));
    IrExpr Parse(params IrExpr[] arguments) => new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, arguments);
    return new("M", [
      Function("P", IrType.F64, [text, radix], new IrReturn(Parse(R(text), R(radix)))),
      Function("N", IrType.F64, [text], new IrReturn(Parse(R(text)))),
      Function("S", IrType.I32, [text], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [Parse(R(text), I(16))]))),
      Function("U", IrType.U32, [text], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ToUint32, IrType.U32, [Parse(R(text), I(16))])))
    ]);
  }

  /// <summary>Texts whose number ECMA-262 fixes, and those of a radix V8 approximates, whose number is the interpreter's.</summary>
  private static readonly (string Text, int Radix, double? Expected)[] _numbers = [
    ("ff", 16, 255), ("FF", 16, 255), ("42", 10, 42), ("101", 2, 5), ("0x1F", 0, 31), ("0X1f", 16, 31), ("0x1F", 10, 0), ("010", 0, 10),
    (" \t\u00A0\u2003\uFEFF-12px", 10, -12), ("+7", 10, 7), ("z", 36, 35), ("Zz", 36, 1295), ("12", 2, 1), ("7.9", 10, 7), ("1\u0660", 10, 1),
    ("9007199254740991", 10, 9007199254740991), ("9007199254740992", 10, 9007199254740992), ("9007199254740993", 10, 9007199254740992),
    ("9007199254740995", 10, 9007199254740996), ("90071992547409930000000000000000000001", 10, 9.007199254740994e37),
    ("20000000000001", 16, 9007199254740992), ("20000000000003", 16, 9007199254740996), ("200000000000010000001", 16, 2417851639229258886283264.0),
    ("-ffffffffffffffff", 16, -18446744073709551616.0), ("123456789012345678901234567890", 10, 1.2345678901234568e29),
    ("7777777777777777777777", 8, 73786976294838206464.0), ("vvvvvvvvvvvvvvv", 32, null), ("3333333333333333333333333333333", 4, null),
    ("22222222222222222222222222222222222222222", 3, null), ("0006666666666666666666666666", 7, null), ("zzzzzzzzzzzzzzzzzzzz", 36, null)
  ];

  /// <summary>A number in full: the text of 15 digits and what is left beside it, so that neighbouring doubles differ.</summary>
  private const string Exact = """
    Function test_exact(ByVal v)
      Dim e, text, limb
      If v < 0 Then
        test_exact = "-" & test_exact(-v)
        Exit Function
      End If
      text = ""
      Do
        limb = v - Int(v / 16777216.0) * 16777216.0
        text = CStr(CLng(limb)) & " " & text
        v = Int(v / 16777216.0)
      Loop While v > 0
      test_exact = Trim(text)
    End Function
    """;

  private static string ExactOf(double value) {
    if (value < 0)
      return "-" + ExactOf(-value);
    var limbs = new List<string>();
    var rest = new System.Numerics.BigInteger(value);
    do {
      limbs.Insert(0, (rest % 16777216).ToString(CultureInfo.InvariantCulture));
      rest /= 16777216;
    } while (!rest.IsZero);
    return string.Join(' ', limbs);
  }

  [Test]
  public void EveryNumber_IsWrittenAndTheInterpreterAgrees() {
    var module = Numbers();
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    Assert.Multiple(() => {
      foreach (var (text, radix, expected) in _numbers.Where(number => number.Expected is not null))
        Assert.That(IrInterpreter.Call(module, "P", [text, radix]), Is.EqualTo(expected), $"{text} {radix}");
    });
  }

  [Test]
  [Category("EndToEnd")]
  public void EveryNumber_IsTheNearestDoubleUnderCscript() {
    var module = Numbers();
    var lines = RunLines(Emit(module), Exact + "\n" + string.Join('\n', _numbers.Select(number => $"WScript.Echo test_exact(P({Text(number.Text)}, {number.Radix}))")));
    Assert.That(lines.Zip(_numbers, (line, number) => $"{number.Text}: {line}"),
      Is.EqualTo(_numbers.Select(number => $"{number.Text}: {ExactOf(number.Expected ?? (double)IrInterpreter.Call(module, "P", [number.Text, number.Radix])!)}")));
  }

  [Test]
  [Category("EndToEnd")]
  public void RandomDigits_AreReadAsTheInterpreterReadsThem() {
    var module = Numbers();
    var random = new Random(3380);
    var cases = Enumerable.Range(0, 300).Select(_ => {
      var radix = random.Next(2, 37);
      var digits = new StringBuilder();
      for (var count = random.Next(1, 60); count > 0; --count)
        digits.Append("0123456789abcdefghijklmnopqrstuvwxyz"[random.Next(radix)]);
      return (Text: digits.ToString(), Radix: radix);
    }).ToList();
    var lines = RunLines(Emit(module), Exact + "\n" + string.Join('\n', cases.Select(one => $"WScript.Echo test_exact(P(\"{one.Text}\", {one.Radix}))")));
    Assert.That(lines, Is.EqualTo(cases.Select(one => ExactOf((double)IrInterpreter.Call(module, "P", [one.Text, one.Radix])!))));
  }

  [Test]
  [Category("EndToEnd")]
  public void ATextWithoutADigit_RaisesOrIsZeroUnderToInt32() {
    string[] texts = ["", "-", "0x", "zz", "\u0085" + "1"];
    const string Report = "Sub test_try(ByVal s, ByVal r)\n  Dim v\n  On Error Resume Next\n  v = P(s, r)\n  WScript.Echo Err.Source\nEnd Sub\n";
    var driver = Report + string.Join('\n', texts.Select(text => $"test_try {Text(text)}, 16\nWScript.Echo S({Text(text)}) & U({Text(text)})"))
      + "\ntest_try \"1\", 1\ntest_try \"1\", 37\nWScript.Echo N(\"0x1F\") & \" \" & S(\"-ffffffff\") & \" \" & U(\"-1\")";
    Assert.That(RunLines(Emit(Numbers()), driver), Is.EqualTo(texts.SelectMany(_ => new[] { "OverflowException", "00" })
      .Concat(["OverflowException", "OverflowException", "31 1 4294967295"])));
  }

}
