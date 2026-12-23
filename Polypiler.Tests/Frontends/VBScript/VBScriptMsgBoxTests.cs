using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// <c>MsgBox</c> as a statement and omitted arguments (#1923). cscript opens a modal dialog for
/// <c>MsgBox</c>, which no console oracle shows: the host model writes the prompt as
/// <c>WScript.Echo</c> writes a value, after the other arguments are evaluated and dropped. Its value
/// and <c>InputBox</c>'s are refused. An argument left out before a comma parses; a script procedure
/// and a built-in function given one are refused, as cscript passes them a value of the subtype Error.
/// </summary>
[TestFixture]
public sealed class VBScriptMsgBoxTests {

  private static string Run(string script) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    IrInterpreter.Instantiate(result.Module!, lines.Add).Call("Main");
    return string.Join("\n", lines);
  }

  /// <summary>The prompt of each kind, as Echo writes it, in a statement and in parentheses; one and five arguments.</summary>
  [TestCase("MsgBox \"x\"\n", "x")]
  [TestCase("MsgBox(\"y\")\n", "y")]
  [TestCase("MsgBox 1 + 2, , \"t\"\n", "3")]
  [TestCase("MsgBox True, 0, \"t\", \"h.hlp\", 7\n", "-1")]
  [TestCase("v = Null\nMsgBox v\n", "null")]
  [TestCase("msgbox 2.5\n", "2.5")]
  public void TheStatement_WritesThePrompt(string script, string expected)
    => Assert.That(Run(script), Is.EqualTo(expected));

  /// <summary>The prompt is evaluated first, the buttons and the title after it, in order; then the prompt is written.</summary>
  [Test]
  public void TheArguments_AreEvaluatedInOrder_ThePromptWrittenLast() {
    var script = "Function P(s)\n  WScript.Echo \"p\" & s\n  P = s\nEnd Function\nMsgBox P(\"1\"), P(0), P(\"3\")\n";
    Assert.That(Run(script), Is.EqualTo("p1\np0\np3\n1"));
  }

  /// <summary>A procedure of the script named MsgBox is called, as the script's own name hides the built-in.</summary>
  [Test]
  public void AProcedureNamedMsgBox_IsTheScriptsOwn()
    => Assert.That(Run("Sub MsgBox(s)\n  WScript.Echo \"own \" & s\nEnd Sub\nMsgBox \"x\"\n"), Is.EqualTo("own x"));

  /// <summary>"S (1), 2" passes (1) and 2, as Wine's cscript runs it ("12"); the comma after the parentheses leaves nothing out.</summary>
  [Test]
  public void AParenthesizedFirstArgument_GoesOnAfterTheComma()
    => Assert.That(Run("Sub S(a, b)\n  WScript.Echo a & b\nEnd Sub\nS (1), 2\n"), Is.EqualTo("12"));

  /// <summary>An omitted first argument parses, an omitted last one is cscript's syntax error.</summary>
  [Test]
  public void AnOmittedArgument_ParsesBeforeAComma() {
    Assert.That(VBScriptFrontend.Import("t.vbs", "Sub S(a, b)\nEnd Sub\nS , 2\n").Diagnostics.Select(diagnostic => diagnostic.Message), Has.None.Contains("syntax error"));
    Assert.That(VBScriptFrontend.Import("t.vbs", "MsgBox \"a\",\n").Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("syntax error"));
    Assert.That(VBScriptFrontend.Import("t.vbs", "x = Mid(\"ab\", 1, )\n").Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("syntax error"));
  }

  /// <summary>
  /// Err.Raise with an omitted source takes its default, which Wine's cscript does not: only Microsoft's
  /// cscript on Windows settles it.
  /// </summary>
  private static readonly object[] _windows = [
    new object[] { "On Error Resume Next\nErr.Raise 5, , \"d\"\nWScript.Echo Err.Number & \"|\" & Err.Description\n", "5|d" }
  ];

  [TestCaseSource(nameof(_windows))]
  [Category("EndToEnd")]
  public void AnOmittedArgumentOfErrRaise_IsWhatCScriptPrints_OnWindows(string script, string expected) {
    if (!OperatingSystem.IsWindows())
      Assert.Ignore("Wine's cscript raises 13 here; Microsoft's cscript on Windows is the reference.");
    Assert.That(CScriptHost.Lines(script, "vbs-omitted"), Is.EqualTo((0, expected)));
  }

  /// <summary>
  /// A built-in given an omitted argument raises 13 (type mismatch) in Microsoft's cscript and in Wine's
  /// alike, not the default Microsoft documents: the value of the subtype Error is no number or string.
  /// The translation refuses the form by name (#1923).
  /// </summary>
  [TestCase("On Error Resume Next\nx = Replace(\"aXaXa\", \"a\", \"b\", , 2)\nWScript.Echo Err.Number\n", "13")]
  [TestCase("On Error Resume Next\nx = InStr(, \"abc\", \"c\")\nWScript.Echo Err.Number\n", "13")]
  [TestCase("On Error Resume Next\nx = Split(\"a b c\", , 2)\nWScript.Echo Err.Number\n", "13")]
  [Category("EndToEnd")]
  public void AnOmittedArgumentOfABuiltin_IsATypeMismatchInCScript(string script, string expected)
    => Assert.That(CScriptHost.Lines(script, "vbs-omitted"), Is.EqualTo((0, expected)));

  /// <summary>What is refused, by name.</summary>
  [TestCase("x = MsgBox(\"q\", 4, \"t\")\n", "MsgBox as a value")]
  [TestCase("x = InputBox(\"q\")\n", "InputBox as a value")]
  [TestCase("MsgBox , 1\n", "MsgBox without a prompt")]
  [TestCase("MsgBox 1, 2, 3, 4, 5, 6\n", "MsgBox takes at most 5 arguments")]
  [TestCase("Function F(a, b, c)\n  F = c\nEnd Function\nx = F(1, , 3)\n", "an omitted argument of 'F'")]
  [TestCase("Sub S(a, b)\nEnd Sub\nS , 2\n", "an omitted argument of 'S'")]
  [TestCase("x = Replace(\"aXa\", \"a\", \"b\", , 1)\n", "an omitted argument of the built-in function 'Replace'")]
  [TestCase("x = Array(1, , 2)\n", "an omitted argument")]
  public void ADialogAnswerOrAnOmittedArgument_IsRefused(string script, string construct)
    => Assert.That(VBScriptFrontend.Import("t.vbs", script).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(construct));

}
