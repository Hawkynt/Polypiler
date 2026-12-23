using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.Frontends.VisualBasic.Lowering;
using Polypiler.Core.IR;
using Polypiler.Tests.Frontends.VisualBasic;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// The built-in constants (#1866): <c>vbCrLf</c>, <c>vbTab</c> and the rest of Microsoft's list, known in
/// every scope with the value and the kind cscript gives them, unless the script declares the name
/// itself. Microsoft's cscript is the reference; Wine's cscript answers every row alike.
/// </summary>
[TestFixture]
public sealed class VBScriptConstantsTests {

  /// <summary>The script and the lines cscript echoes.</summary>
  private static readonly object[] _scripts = [
    // The strings: their lengths, the codes of their characters, and vbNewLine as vbCrLf.
    new object[] { "WScript.Echo Len(vbCrLf) & \"|\" & Asc(vbCr) & \"|\" & Asc(vbLf) & \"|\" & Asc(vbTab) & \"|\" & Asc(vbFormFeed) & \"|\" & Asc(vbVerticalTab) & \"|\" & Asc(vbNullChar) & \"|\" & Len(vbNullString) & \"|\" & Len(vbNewLine) & \"|\" & (vbNewLine = vbCrLf)\n", "2|13|10|9|12|11|0|0|2|True" },
    // The kinds: String, Long for the colors and vbObjectError, Integer for the rest.
    new object[] { "WScript.Echo VarType(vbCrLf) & VarType(vbTab) & \"|\" & VarType(vbRed) & VarType(vbObjectError) & \"|\" & VarType(vbSunday) & VarType(vbYes)\n", "88|33|22" },
    new object[] { "Function F()\n  F = vbBlack & \" \" & vbRed & \" \" & vbGreen & \" \" & vbYellow & \" \" & vbBlue & \" \" & vbMagenta & \" \" & vbCyan & \" \" & vbWhite & \" \" & vbObjectError\nEnd Function\nWScript.Echo F()\n", "0 255 65280 65535 16711680 16711935 16776960 16777215 -2147221504" },
    // Any letter case; the comparisons as the argument of a string function.
    new object[] { "WScript.Echo \"\" & (VBCRLF = vbcrlf) & \"|\" & VbTextCompare & vbBinaryCompare\n", "True|10" },
    new object[] { "WScript.Echo StrComp(\"a\", \"A\", vbBinaryCompare) & InStr(1, \"xAb\", \"a\", vbTextCompare)\n", "12" },
    // The tristate, the kinds, the days, the formats, the message box.
    new object[] { "WScript.Echo vbUseDefault & vbTrue & vbFalse & \"|\" & vbString & vbArray & vbByte & \"|\" & vbSaturday & vbFirstFullWeek & vbShortTime & \"|\" & vbYesNo + vbQuestion + vbDefaultButton2 & \"|\" & vbSystemModal & vbNo\n", "-2-10|8819217|734|292|40967" },
    new object[] { "Function F()\n  Dim a\n  a = Split(\"x\" & vbCrLf & \"y\", vbCrLf)\n  F = UBound(a) & a(1)\nEnd Function\nWScript.Echo F()\n", "1y" },
    // Under Option Explicit.
    new object[] { "Option Explicit\nWScript.Echo \"a\" & vbTab & \"b\"\n", "a\tb" },
    // A name the script declares itself is its own variable.
    new object[] { "Dim vbTab\nvbTab = 5\nWScript.Echo vbTab\n", "5" },
    new object[] { "Option Explicit\nSub S\n  Dim vbCr\n  vbCr = 2\n  WScript.Echo vbCr\nEnd Sub\nS\nWScript.Echo Asc(vbCr)\n", "2\n13" }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string cscript)
    => Assert.That(Run(script), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints(string script, string cscript)
    => Assert.That(CScriptHost.Lines(script, "vbs-constants", keepEmpty: true), Is.EqualTo((0, cscript)));

  /// <summary>A constant is no variable: cscript refuses to assign one, and so does the frontend.</summary>
  [TestCase("vbTab = 1\n", "'vbTab' is no variable that can be assigned")]
  [TestCase("Option Explicit\nvbTab = 1\n", "'vbTab' is no variable that can be assigned")]
  [TestCase("Sub S\n  vbCrLf = \"\"\nEnd Sub\nS\n", "'vbCrLf' is no variable that can be assigned")]
  [TestCase("For vbRed = 1 To 2 : Next\n", "the counter 'vbRed' is no numeric variable")]
  public void AnAssignmentToAConstant_IsRefused(string script, string message) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message));
  }

  [TestCase("vbCrLf", "\r\n")]
  [TestCase("VBNULLCHAR", "\0")]
  [TestCase("vbNullString", "")]
  public void TheTable_GivesAString(string name, string text) {
    var constant = VbaIntrinsicConstants.Of(name)!.Value;
    Assert.That((constant.Type, ((IrStrConst)constant.Expr).Value, VbaIntrinsicConstants.IsConstant(name)), Is.EqualTo((VbaType.String, text, true)));
  }

  [TestCase("vbWhite", 16777215L, "Long")]
  [TestCase("vbobjecterror", -2147221504L, "Long")]
  [TestCase("vbArray", 8192L, "Integer")]
  [TestCase("vbUseDefault", -2L, "Integer")]
  public void TheTable_GivesANumber(string name, long value, string kind) {
    var constant = VbaIntrinsicConstants.Of(name)!.Value;
    Assert.That((constant.Type.Kind.ToString(), ((IrConst)constant.Expr).Value, VbaIntrinsicConstants.IsConstant(name)), Is.EqualTo((kind, value, true)));
  }

  [TestCase("vbDatabaseCompare")]
  [TestCase("vb")]
  [TestCase("CrLf")]
  public void ANameOutsideTheList_IsNoConstant(string name)
    => Assert.That((VbaIntrinsicConstants.IsConstant(name), VbaIntrinsicConstants.Of(name)), Is.EqualTo((false, (VbaValue?)null)));

  /// <summary>VBA knows the same constants.</summary>
  [Test]
  public void Vba_KnowsTheConstants() {
    var module = VisualBasicFrontendTests.Import("Option Explicit\nPublic Function F() As Long\n    F = Len(\"a\" & vbTab & \"b\" & vbCrLf) * 100 + vbYes\nEnd Function\n");
    Assert.That(VisualBasicFrontendTests.Run(module, "F"), Is.EqualTo("506"));
  }

  /// <summary>The lines the script writes, run in the interpreter.</summary>
  private static string Run(string script) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    IrInterpreter.Instantiate(result.Module!, lines.Add).Call("Main");
    return string.Join("\n", lines);
  }

}
