using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// <c>Erase</c> of a parameter (#1914): the array it holds is released - <c>IsArray</c> stays true,
/// <c>UBound</c> is error 9 - in the procedure and, passed by reference, in the local of the caller;
/// one that holds no array is error 13. Wine's cscript prints what each row expects.
/// </summary>
[TestFixture]
public sealed class VBScriptEraseParameterTests {

  private const string Clear = "Sub Clear(d)\n  Erase d\nEnd Sub\n";

  /// <summary>The script and the lines cscript echoes.</summary>
  private static readonly object[] _scripts = [
    // ByRef: the caller's local is released; a ReDim gives it elements again.
    new object[] { Clear + "Sub L()\n  Dim t, n\n  t = Array(\"p\", \"r\")\n  Clear t\n  WScript.Echo IsArray(t) & VarType(t)\n  On Error Resume Next\n  n = UBound(t)\n  WScript.Echo \"ubound \" & Err.Number\n  Err.Clear\n  t = Array(1, 2)\n  WScript.Echo \"again \" & UBound(t)\nEnd Sub\nL\n", "True8204\nubound 9\nagain 1" },
    // ByVal: released in the procedure, the caller's array kept.
    new object[] { "Sub ClearV(ByVal d)\n  Erase d\n  WScript.Echo \"in \" & IsArray(d) & VarType(d)\n  On Error Resume Next\n  n = UBound(d)\n  WScript.Echo \"in ubound \" & Err.Number\nEnd Sub\nSub L()\n  Dim t\n  t = Array(1)\n  ClearV t\n  WScript.Echo \"after byval \" & UBound(t)\nEnd Sub\nL\n", "in True8204\nin ubound 9\nafter byval 0" },
    // The empty array, released too.
    new object[] { Clear + "Sub L()\n  Dim e, n\n  e = Array()\n  Clear e\n  On Error Resume Next\n  n = UBound(e)\n  WScript.Echo \"empty \" & Err.Number\nEnd Sub\nL\n", "empty 9" },
    // A released array passed on is released in the next procedure, and erased again without an error.
    new object[] { Clear + "Sub Twice(d)\n  On Error Resume Next\n  n = UBound(d)\n  WScript.Echo \"before \" & Err.Number\n  Err.Clear\n  Erase d\n  WScript.Echo \"erase again \" & Err.Number\nEnd Sub\nSub L()\n  Dim t\n  t = Array(\"p\")\n  Clear t\n  Twice t\nEnd Sub\nL\n", "before 9\nerase again 0" },
    // A procedure that passes its parameter on to one that erases it releases the caller's local too.
    new object[] { Clear + "Sub Via(d)\n  Clear d\nEnd Sub\nSub L()\n  Dim t, n\n  t = Array(\"p\")\n  Via t\n  On Error Resume Next\n  n = UBound(t)\n  WScript.Echo \"via \" & Err.Number\nEnd Sub\nL\n", "via 9" },
    // A scalar: 13, the value kept.
    new object[] { Clear + "Sub L()\n  Dim s\n  s = 4\n  On Error Resume Next\n  Clear s\n  WScript.Echo \"scalar \" & Err.Number & \"|\" & s\nEnd Sub\nL\nx = Array()\n", "scalar 13|4" }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string expected) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    IrInterpreter.Instantiate(result.Module!, lines.Add).Call("Main");
    Assert.That(string.Join("\n", lines), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints(string script, string expected)
    => Assert.That(CScriptHost.Lines(script, "vbs-erase-parameter"), Is.EqualTo((0, expected)));

  /// <summary>A variable of the module, or an element, passed by reference to a procedure that may erase it, has no flag to keep the release: refused.</summary>
  [TestCase("q = Array(1)\nClear q\n", "the module-level variable 'q' passed by reference to 'Clear'")]
  [TestCase("Sub L()\n  Dim a(1)\n  a(0) = Array(1)\n  Clear a(0)\nEnd Sub\nL\n", "an element passed by reference to 'Clear'")]
  public void AReleaseNoLocalKeeps_IsRefused(string script, string construct) {
    var result = VBScriptFrontend.Import("t.vbs", Clear + script);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(construct));
  }

}
