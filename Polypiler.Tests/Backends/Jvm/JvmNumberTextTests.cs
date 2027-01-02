using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.String;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Numbers read from text, written to it and rounded to digits on the JVM (#4600), run by <c>java -Xverify:all</c> and compared with the
/// C# compiler's build of the same source, with what node gives and with the recorded numbers of .NET.
/// </summary>
[TestFixture]
public sealed class JvmNumberTextTests {

  private static readonly IrLocal _text = L("s", IrType.String);
  private static readonly IrLocal _number = L("x", IrType.F64);

  private static IReadOnlyList<string> Outcomes(IrModule module, JvmProfile profile, IReadOnlyList<PrototypeCall> calls, Func<string, Type> results) {
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    var path = Path.Combine(Path.GetTempPath(), "polypiler-jvm-calls-" + Guid.NewGuid().ToString("N") + ".txt");
    JvmNumberTextCases.Write(path, calls);
    try {
      return JvmNumberTextCases.Outcomes(RunHarness(JvmEmitter.Emit(module, profile), JvmNumberTextCases.Program(module.Name, path)), calls, results);
    } finally {
      File.Delete(path);
    }
  }

  private static IrModule CSharp() => PrototypeFixture.Import("Numbers.cs", JvmNumberTextCases.Source) with { Name = "Numbers" };

  /// <summary>Test design 1 to 10: every call in every profile as .NET answers it.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void EveryCall_GivesWhatDotNetGives(string profile) {
    var compiled = GeneratedCSharp.CompileSource(JvmNumberTextCases.Source);
    var calls = JvmNumberTextCases.Calls;
    var outcomes = Outcomes(CSharp(), JvmProfile.Parse(profile), calls, method => compiled.Method(method).ReturnType);

    Assert.That(outcomes, Has.Count.EqualTo(calls.Count));
    var wrong = calls.Zip(outcomes, (call, outcome) => (call, outcome, expected: PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)))
      .Where(row => row.outcome != row.expected).Select(row => $"{row.call}: {row.outcome} for {row.expected}").ToList();
    Assert.That(wrong, Is.Empty);
  }

  /// <summary>Test design 1: the grammars of ECMA-262 as node reads them.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void EveryText_IsNodesNumber(string profile) {
    var file = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "prototype", "numtext", "parse.js");
    var module = JavaScriptFrontend.Import("parse.js", File.ReadAllText(file)).Module! with { Name = "Parse" };
    var calls = GoNumberTextCases.ScriptCalls;
    var outcomes = Outcomes(module, JvmProfile.Parse(profile), [.. calls.Select(entry => entry.Call)], _ => typeof(double));
    Assert.That(outcomes.Zip(calls, (outcome, entry) => $"{entry.Call}: {outcome}"), Is.EqualTo(calls.Select(entry => $"{entry.Call}: {entry.Value}")));
  }

  /// <summary>Test design 4: the 20,000 doubles and 10,000 floats of the reference vectors as .NET writes them, each of which reads back.</summary>
  [TestCase(false, 20000)]
  [TestCase(true, 10000)]
  public void EveryRecordedNumber_IsWrittenAsDotNetWroteIt(bool singles, int count) {
    var (numbers, texts) = GoNumberTextCases.Recorded(singles);
    Assert.That(texts, Has.Length.EqualTo(count));
    var (write, read) = singles ? ("OfSingle", "Single") : ("OfDouble", "Double");
    List<PrototypeCall> calls = [.. numbers.Cast<object>().Select(number => new PrototypeCall(write, [number])), .. texts.Select(text => new PrototypeCall(read, [text]))];
    var outcomes = Outcomes(CSharp(), JvmProfile.Default, calls, _ => typeof(double));
    Assert.That(outcomes.Take(count), Is.EqualTo(texts.Select(text => singles ? $"<{text}>" : text)));
    Assert.That(outcomes.Skip(count), Is.EqualTo(numbers.Cast<object>().Select(PrototypeFixture.Show)));
  }

  private static string Helpers(params IrFunction[] functions) => RunHarness(JvmEmitter.Emit(new IrModule("Texts", functions)), """
    public class Harness {
      public static void main(String[] args) {
        System.out.println(java.util.Arrays.stream(Texts.class.getDeclaredMethods()).map(m -> m.getName()).filter(m -> m.startsWith("$")).sorted().toList());
      }
    }
    """);

  /// <summary>Only what an operation needs is written, once for two calls.</summary>
  [Test]
  public void EachOperation_BringsItsHelpersOnce() {
    static IrStmt Read(IrIntrinsicOp op, IrType type, IrLocal text) => new IrReturn(new IrIntrinsic(op, type, [R(text)]));
    Assert.That(Helpers(Function("A", IrType.I32, [_text], Read(IrIntrinsicOp.ParseDotNet, IrType.I32, _text)), Function("B", IrType.U64, [_text], Read(IrIntrinsicOp.ParseDotNet, IrType.U64, _text))), Is.EqualTo("[$parseInteger]"));
    Assert.That(Helpers(Function("A", IrType.F64, [_text], Read(IrIntrinsicOp.ParseFloatEcma, IrType.F64, _text))), Is.EqualTo("[$isWs, $literalEnd, $parseFloatEcma, $strTrim]"));
    Assert.That(Helpers(Function("A", IrType.String, [_number], new IrReturn(NumberTextOperations.Fixed(IrIntrinsicOp.FixedDotNet, R(_number), 2)))), Is.EqualTo("[$fixedDotNet]"));
    static IrFunction Write(string name, IrIntrinsicOp op) => Function(name, IrType.String, [_number], new IrReturn(new IrIntrinsic(op, IrType.String, [R(_number)])));
    Assert.That(Helpers(Write("A", IrIntrinsicOp.FormatEcma), Write("B", IrIntrinsicOp.FormatDotNet)), Is.EqualTo("[$formatDotNet, $formatEcma, $scientific, $shortest]"));
    Assert.That(Helpers(Function("A", IrType.F64, [_number], new IrReturn(new IrIntrinsic(IrIntrinsicOp.RoundDigits, IrType.F64, [R(_number), I(2), I(0)])))), Is.EqualTo("[$roundDigits]"));
  }

  /// <summary>Test design 7: a missing text is a null reference, and a malformed one has the message of the IR's class.</summary>
  [Test]
  public void AMissingAndAMalformedText_Throw() {
    var module = new IrModule("Texts", [
      Function("Whole", IrType.I32, [_text], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ParseDotNet, IrType.I32, [R(_text)]))),
      Function("Real", IrType.F64, [_text], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ParseDotNet, IrType.F64, [R(_text)])))
    ]);
    Assert.That(RunHarness(JvmEmitter.Emit(module), """
      public class Harness {
        public static void main(String[] args) {
          for (String text : new String[] { null, "x", "2147483648" }) {
            try { System.out.println(Texts.Whole(text)); } catch (RuntimeException e) { System.out.println(e.getClass().getName() + (text == null ? "" : ": " + e.getMessage())); }
            try { System.out.println(Texts.Real(text)); } catch (RuntimeException e) { System.out.println(e.getClass().getName() + (text == null ? "" : ": " + e.getMessage())); }
          }
        }
      }
      """), Is.EqualTo($"""
      java.lang.NullPointerException
      java.lang.NullPointerException
      java.lang.NumberFormatException: {IrExceptionClass.DefaultMessage(IrExceptionClass.FormatException)}
      java.lang.NumberFormatException: {IrExceptionClass.DefaultMessage(IrExceptionClass.FormatException)}
      java.lang.ArithmeticException: {IrExceptionClass.DefaultMessage(IrExceptionClass.OverflowException)}
      2.147483648E9
      """.ReplaceLineEndings("\n")));
  }

  /// <summary>Visual Basic's text of a number (#4881): the numbers at each end of both forms, ties, names, and the 30,000 recorded ones.</summary>
  [Test]
  public void FormatVisualBasic_GivesWhatTheInterpreterGives() {
    var calls = GoVisualBasicTextCases.Calls;
    var outcomes = Outcomes(GoVisualBasicTextCases.Module, JvmProfile.Default, calls, _ => typeof(string));
    Assert.That(outcomes, Has.Count.EqualTo(calls.Count));
    var wrong = calls.Zip(outcomes, (call, outcome) => (call, outcome, expected: PrototypeFixture.InterpretedOutcome(GoVisualBasicTextCases.Module, call)))
      .Where(row => row.outcome != row.expected).Select(row => $"{row.call}: {row.outcome} for {row.expected}").Take(20).ToList();
    Assert.That(wrong, Is.Empty);
  }

  /// <summary>The texts of <c>CStr</c> that [MS-VBAL] and Microsoft's cscript state, not only the interpreter's.</summary>
  [Test]
  public void FormatVisualBasic_GivesTheDocumentedTexts() {
    (double Number, string Text)[] rows = [(0.00000015, "0.00000015"), (1e15, "1E+15"), (1e14, "100000000000000"), (-0.0, "0"), (1 / 3.0, "0.333333333333333"), (1e-16, "1E-16"), (1e100, "1E+100"), (double.NegativeInfinity, "-1.#INF"), (double.PositiveInfinity, "1.#INF"), (double.NaN, "-1.#IND")];
    Assert.That(Outcomes(GoVisualBasicTextCases.Module, JvmProfile.Java8, [.. rows.Select(row => new PrototypeCall("OfDouble", [row.Number])), new("OfSingle", [1.234567E-02f]), new("OfSingle", [0.5f])], _ => typeof(string)),
      Is.EqualTo(rows.Select(row => row.Text).Concat(["1,234567E-02", "0,5"])));
  }

}
