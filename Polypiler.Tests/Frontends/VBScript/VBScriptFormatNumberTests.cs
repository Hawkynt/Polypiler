using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// <c>FormatNumber</c> (#1937): the 15 significant digits <c>CStr</c> writes, rounded half away from zero
/// at the digits asked for, with the regional settings' separators, a leading zero, a minus sign and
/// groups of three. An omitted digits or tristate is the regional setting. Wine's cscript prints what
/// each row expects; the rows where Wine slips run under Microsoft's cscript on Windows alone.
/// </summary>
[TestFixture]
public sealed class VBScriptFormatNumberTests {

  /// <summary>The script and the lines cscript echoes.</summary>
  private static readonly object[] _scripts = [
    // The default digits and grouping, digits asked for, and the integer kinds.
    new object[] { "WScript.Echo FormatNumber(1234567.891) & \"|\" & FormatNumber(1234567.891, 4) & \"|\" & FormatNumber(5) & \"|\" & FormatNumber(CLng(123456)) & \"|\" & FormatNumber(CInt(-1234), 1) & \"|\" & FormatNumber(1234, 0) & \"|\" & FormatNumber(123, 0)\n",
      "1,234,567.89|1,234,567.8910|5.00|123,456.00|-1,234.0|1,234|123" },
    // Half away from zero on the 15 digits: a tie in binary, a tie in 15 digits alone, and a carry.
    new object[] { "WScript.Echo FormatNumber(0.125, 2) & \"|\" & FormatNumber(1.005, 2) & \"|\" & FormatNumber(2.675, 2) & \"|\" & FormatNumber(2.5, 0) & \"|\" & FormatNumber(-2.5, 0) & \"|\" & FormatNumber(3.5, 0) & \"|\" & FormatNumber(123456.5, 0) & \"|\" & FormatNumber(99.995, 2)\n",
      "0.13|1.01|2.68|3|-3|4|123,457|100.00" },
    // Each tristate off, on and by default, by number, by Boolean and omitted.
    new object[] { "WScript.Echo FormatNumber(0.5, 2, 0) & \"|\" & FormatNumber(-0.5, 2, 0) & \"|\" & FormatNumber(-1234.5, 2, , -1) & \"|\" & FormatNumber(1234.5, 2, , , 0) & \"|\" & FormatNumber(-1234.5, 2, -1, -1, -1) & \"|\" & FormatNumber(-1234.5, 2, -2, -2, -2) & \"|\" & FormatNumber(-1234.5, 1, True, False, True) & \"|\" & FormatNumber(0, 2, 0) & \"|\" & FormatNumber(0.5, 2, -1)\n",
      ".50|-.50|(1,234.50)|1234.50|(1,234.50)|-1,234.50|-1,234.5|.00|0.50" },
    // A text, Empty, digits with a fraction, Currency, and the kind of the result.
    new object[] { "WScript.Echo FormatNumber(\"12.5\", 1) & \"|\" & FormatNumber(Empty, 1) & \"|\" & FormatNumber(123, 2.6) & \"|\" & FormatNumber(CCur(1.23456), 3) & \"|\" & FormatNumber(CCur(-0.5), 0) & \"|\" & TypeName(FormatNumber(1))\n",
      "12.5|0.0|123.000|1.235|-1|String" },
    // Small numbers CStr writes with an exponent, a long fraction, and twelve integer digits.
    new object[] { "WScript.Echo FormatNumber(0.000123456, 6) & \"|\" & FormatNumber(1.5E-7, 8) & \"|\" & FormatNumber(1.5E-7, 6) & \"|\" & FormatNumber(5E-7, 6) & \"|\" & FormatNumber(123456789012, 2) & \"|\" & FormatNumber(1/3, 20)\n",
      "0.000123|0.00000015|0.000000|0.000001|123,456,789,012.00|0.33333333333333300000" },
    // The corpus's forms: a Variant of a procedure, a padded column, and the omitted tristates.
    new object[] { "Function F(x)\n  F = Right(Space(8) & FormatNumber(x, 2), 8)\nEnd Function\nDim m(1)\nm(0) = 1234.5678\nv = 2 / 3\nWScript.Echo F(v) & \"|\" & FormatNumber(m(0), 6, , , 0) & \"|\" & FormatNumber(m(0), 0, , , False)\n",
      "    0.67|1234.567800|1235" },
    // A text of no number is error 13 where the call runs.
    new object[] { "On Error Resume Next\nx = FormatNumber(\"abc\", 1)\nWScript.Echo Err.Number\n", "13" }
  ];

  /// <summary>The rows where Wine's cscript slips: it leaves out the group separator after a carry into a new group.</summary>
  private static readonly object[] _windows = [
    new object[] { "WScript.Echo FormatNumber(999.996, 2) & \"|\" & FormatNumber(-999.5, 0)\n", "1,000.00|-1,000" }
  ];

  [TestCaseSource(nameof(_scripts))]
  [TestCaseSource(nameof(_windows))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string expected)
    => Assert.That(Run(script), Is.EqualTo(expected));

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints(string script, string expected)
    => Assert.That(CScriptHost.Lines(script, "vbs-format-number"), Is.EqualTo((0, expected)));

  [TestCaseSource(nameof(_windows))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints_OnWindows(string script, string expected) {
    if (!OperatingSystem.IsWindows())
      Assert.Ignore("Wine's cscript leaves out the group separator after a carry; Microsoft's cscript on Windows is the reference.");
    Assert.That(CScriptHost.Lines(script, "vbs-format-number"), Is.EqualTo((0, expected)));
  }

  /// <summary>An omitted number, a wrong count of arguments, and an omitted argument of another built-in are refused.</summary>
  [TestCase("x = FormatNumber(, 2)\n", "an omitted argument of the built-in function 'FormatNumber'")]
  [TestCase("x = FormatNumber()\n", "FormatNumber takes 1 or 2 or 3 or 4 or 5 arguments, not 0")]
  [TestCase("x = FormatNumber(1, 2, 3, 4, 5, 6)\n", "FormatNumber takes 1 or 2 or 3 or 4 or 5 arguments, not 6")]
  [TestCase("x = InStr(, \"ab\", \"b\")\n", "an omitted argument of the built-in function 'InStr'")]
  public void TheCall_IsRefusedByName(string script, string message)
    => Assert.That(VBScriptFrontend.Import("t.vbs", script).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message));

  /// <summary>A standard module formats as a script does, with the separators of its locale.</summary>
  [TestCase("en-US", "1,234,567.89|(1,234.50)|.50")]
  [TestCase("de-DE", "1.234.567,89|(1.234,50)|,50")]
  public void AStandardModule_UsesTheSeparatorsOfItsLocale(string locale, string expected) {
    VisualBasicLocale.TryParse(locale, out var regional);
    var result = VisualBasicFrontend.Import("Test.bas", "Public Function F() As String\n    Dim d As Double\n    d = 1234567.891\n    F = FormatNumber(d) & \"|\" & FormatNumber(-1234.5, 2, -2, True) & \"|\" & FormatNumber(0.5, 2, False)\nEnd Function\n",
      new VisualBasicImportOptions { Locale = regional! });
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(IrInterpreter.Instantiate(result.Module!, _ => { }).Call("F"), Is.EqualTo(expected));
  }

  private static string Run(string script) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    IrInterpreter.Instantiate(result.Module!, lines.Add).Call("Main");
    return string.Join("\n", lines);
  }

}
