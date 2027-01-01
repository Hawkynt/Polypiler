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
/// <c>Err</c> read as a value is its number, the default member of the object (#1935):
/// <c>If err = &amp;h80070006&amp; Then</c>, <c>err + 1</c>, <c>Hex(err)</c>. <c>TypeName</c> and
/// <c>IsObject</c> still see the object, <c>VarType</c> the type of its number (3). Passing the object to
/// a procedure or a member, or <c>Set</c> of it, is refused by name, since the translation keeps the
/// number. Microsoft's cscript is the reference; a row Wine's cscript answers otherwise carries its value and runs under cscript on
/// Windows alone.
/// </summary>
[TestFixture]
public sealed class VBScriptBareErrTests {

  /// <summary>The script, the lines cscript echoes, and what Wine's cscript echoes where it differs.</summary>
  private static readonly object?[] _scripts = [
    // The number in an operator, a built-in, a comparison, and the object to TypeName, VarType and IsObject.
    new object?[] { "On Error Resume Next\nx = 1/0\nWScript.Echo err & \"|\" & (err + 1) & \"|\" & Hex(err) & \"|\" & CStr(err) & \"|\" & (err = 11) & \"|\" & TypeName(err) & \"|\" & VarType(err) & \"|\" & IsObject(err)\n", "11|12|B|11|True|Object|3|True", "11|12|B|11|True|Object|9|True" },
    // A condition, an assignment, Not of 0 after Err.Clear, and WScript.Echo of the bare name.
    new object?[] { "On Error Resume Next\nx = 1/0\nIf err Then WScript.Echo \"set\"\ny = err\nWScript.Echo TypeName(y)\nErr.Clear\nIf Not err Then WScript.Echo \"clear\"\nWScript.Echo err\n", "set\nLong\nclear\n0", null },
    // In a procedure, and as the value of a Select Case.
    new object?[] { "Sub S()\n  On Error Resume Next\n  Err.Raise 5\n  WScript.Echo err * 2\nEnd Sub\nS\nOn Error Resume Next\nErr.Raise 70\nSelect Case err\n  Case 70: WScript.Echo \"seventy\"\nEnd Select\n", "10\nseventy", null },
    // The corpus's form: a number with the type character &.
    new object?[] { "On Error Resume Next\nErr.Raise 6\nIf err = &h6& Then WScript.Echo \"six\"\n", "six", null },
    // A variable or a constant of the script named err is the script's own.
    new object?[] { "Dim err\nerr = 5\nWScript.Echo err\nSub S()\n  Dim err\n  err = 4\n  WScript.Echo TypeName(err)\nEnd Sub\nS\nSub T()\n  Const err = 5\n  WScript.Echo TypeName(err) & err\nEnd Sub\nT\n", "5\nInteger\nInteger5", null }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string expected, string? wine) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    IrInterpreter.Instantiate(result.Module!, lines.Add).Call("Main");
    Assert.That(string.Join("\n", lines), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints(string script, string expected, string? wine) {
    if (!OperatingSystem.IsWindows() && wine is not null)
      Assert.Ignore($"Wine's VBScript gives {wine} where Microsoft's cscript, the reference, gives {expected}.");
    Assert.That(CScriptHost.Lines(script, "vbs-bare-err"), Is.EqualTo((0, expected)));
  }

  /// <summary>The object passed on is refused by name: to a procedure, to a method, to a default member, and by Set.</summary>
  [TestCase("Sub S(e)\nEnd Sub\nS Err\n")]
  [TestCase("Class K\n  Sub M(e)\n  End Sub\nEnd Class\nSet o = New K\no.M Err\n")]
  [TestCase("Class K\n  Public Default Function M(e)\n  End Function\nEnd Class\nSet o = New K\nx = o(Err)\n")]
  [TestCase("Set e = Err\n")]
  public void TheObjectPassedOn_IsRefusedByName(string script)
    => Assert.That(VBScriptFrontend.Import("t.vbs", script).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("the Err object passed as an object"));

  /// <summary>An argument that only reads the object, such as <c>Err.Number</c>, is taken.</summary>
  [Test]
  public void AnArgumentThatReadsTheObject_IsTaken()
    => Assert.That(VBScriptFrontend.Import("t.vbs", "Sub S(e)\n  WScript.Echo e\nEnd Sub\nS 1\nS Err.Number\n").Diagnostics, Is.Empty);

  /// <summary>A standard module reads Err as its number as well; TypeName gives the class ErrObject, as Microsoft's VBA reference names it.</summary>
  [TestCase("x = 1 / 0", "11|12|ErrObject|9")]
  public void AStandardModule_ReadsErrAsItsNumber(string statement, string expected) {
    var result = VisualBasicFrontend.Import("Test.bas", $"Public Function F() As String\n    On Error Resume Next\n    Dim x As Double\n    {statement}\n    F = Err & \"|\" & (Err + 1) & \"|\" & TypeName(Err) & \"|\" & VarType(Err)\nEnd Function\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(IrInterpreter.Instantiate(result.Module!, _ => { }).Call("F"), Is.EqualTo(expected));
  }

}
