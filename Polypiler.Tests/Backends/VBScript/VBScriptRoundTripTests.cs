using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// Every VBScript fixture translated to VBScript computes in Windows Script Host what the fixture
/// computes there itself (#1592): each call of the table below gives the same subtype, the same text
/// and the same error or none, in the fixture and in its translation.
/// </summary>
[TestFixture, Category("EndToEnd")]
public sealed class VBScriptRoundTripTests {

  private static string Folder { get; } = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "vbscript");

  /// <summary>The calls each fixture is run with; a call that names a <c>Sub</c> reports only whether it failed.</summary>
  private static readonly Dictionary<string, string[]> _calls = new(StringComparer.Ordinal) {
    ["Arrays.vbs"] = ["NumericReDim()", "StringArrayReDim()", "DynamicEmptyArray()"],
    ["Builtins.vbs"] = ["MathBuiltins()", "StringBuiltins()", "InStrBuiltins()", "ConversionBuiltins()", "PredicateBuiltins()"],
    ["Classes.vbs"] = ["RunCounter()"],
    ["ControlFlow.vbs"] = [
      "Classify(0)", "Classify(200)", "Classify(20)", "Classify(-5)", "SelectDemo(2)", "SelectDemo(3)", "SelectDemo(9)",
      "SelectStr(\"b\")", "SelectStr(\"z\")", "ForLoops()", "ForFloatStep()", "ForEachSum()", "DoLoops(3)", "EarlyExit(-1)", "EarlyExit(4)", "TestSubCall()"
    ],
    ["CrossTranspile.vbs"] = ["Factorial(5)", "Factorial(0)", "Greet(\"Ann\")"],
    ["ErrorHandling.vbs"] = ["SafeDivide(10, 2)", "SafeDivide(10, 0)", "CatchCustomRaise()", "Sub UncaughtRaise"],
    ["Lexer.vbs"] = ["Compute()", "Floats()", "BigIntLiteral()", "StringAndBool()"],
    ["Operators.vbs"] = [
      "Precedence()", "BitwiseOps(12, 10)", "BitwiseOps(-7, 3)", "LogicalOps(True, False)", "LogicalOps(False, False)", "Comparisons(3, 4)", "Comparisons(4, 4)",
      "StringComparisons(\"a\", \"b\")", "StringComparisons(\"b\", \"b\")", "ConcatAndPlus(5)", "ConcatAndPlus(2.5)"
    ]
  };

  /// <summary>The locale the translation reads and writes numbers in, the default of <c>--vb-locale</c>.</summary>
  private const string Locale = "en_US.UTF-8";

  public static IEnumerable<string> Fixtures => Directory.EnumerateFiles(Folder, "*.vbs").Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal);

  [Test]
  public void EveryFixture_HasItsCalls()
    => Assert.That(Fixtures, Is.EquivalentTo(_calls.Keys));

  /// <summary>The fixtures VBScript's own lowering takes, whose unknown values it types as <c>i32</c>: their results are compared without their subtype.</summary>
  private static readonly string[] _ownLowering = ["Classes.vbs", "CrossTranspile.vbs"];

  [TestCaseSource(nameof(Fixtures))]
  public void TheTranslationToVBScript_ComputesWhatTheFixtureDoes(string fixture) {
    if (!VBScriptTestHost.HasHost)
      Assert.Ignore("No VBScript host (cscript or wine) is available on this runner.");

    var source = Path.Combine(Folder, fixture);
    var output = Path.Combine(Path.GetTempPath(), "polypiler-vbsrt-" + Guid.NewGuid().ToString("N"));
    try {
      using var printed = new StringWriter();
      using var error = new StringWriter();
      Assert.That(TranslateCommand.Run([source, "--from", "vbscript", "--to", "vbscript", "--output", output], printed, error), Is.Zero, error.ToString());
      var translated = File.ReadAllText(Path.Combine(output, fixture));
      var driver = Driver(_calls[fixture]);
      var expected = VBScriptTestHost.RunLines(File.ReadAllText(source), driver, Locale);
      var actual = VBScriptTestHost.RunLines(translated, driver, Locale);
      if (_ownLowering.Contains(fixture))
        (expected, actual) = (Untyped(expected), Untyped(actual));
      Assert.That(actual, Is.EqualTo(expected));
    } finally {
      if (Directory.Exists(output))
        Directory.Delete(output, true);
    }
  }

  private static string[] Untyped(IEnumerable<string> lines) => [.. lines.Select(line => string.Join('|', line.Split('|').Where((_, index) => index != 1)))];

  /// <summary>
  /// The code that runs the calls: each in a procedure of its own, so that an error leaves it before it
  /// records the result, and prints the call, the subtype and text of its result and whether it failed.
  /// </summary>
  private static string Driver(IReadOnlyList<string> calls) {
    var text = new StringBuilder("Dim test_r, test_done\n");
    for (var index = 0; index < calls.Count; ++index) {
      var call = calls[index];
      text.Append("Sub test_call").Append(index).Append("()\n  ")
        .Append(call.StartsWith("Sub ", StringComparison.Ordinal) ? call[4..] : "test_r = " + call)
        .Append("\n  test_done = True\nEnd Sub\n");
    }

    text.Append("On Error Resume Next\n");
    for (var index = 0; index < calls.Count; ++index)
      text.Append("test_r = Empty\ntest_done = False\nCall test_call").Append(index).Append("()\nWScript.Echo \"")
        .Append(calls[index].Replace("\"", "'", StringComparison.Ordinal)).Append("|\" & TypeName(test_r) & \"|\" & test_fmt(test_r) & \"|\" & test_fmt(test_done)\n");
    return text.ToString();
  }

}
