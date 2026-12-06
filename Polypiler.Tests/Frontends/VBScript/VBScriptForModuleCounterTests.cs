using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Frontends.VisualBasic;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// A <c>For</c> loop whose counter is a variable of the module (#1860): a name the top level counts
/// with, declared or not, and a variable of the module a procedure counts with. The counter is the
/// variable itself, which the body and the procedures it calls read and write. Microsoft's cscript is
/// the reference; Wine's cscript answers every row alike.
/// </summary>
[TestFixture]
public sealed class VBScriptForModuleCounterTests {

  /// <summary>The script and the lines cscript echoes.</summary>
  private static readonly object[] _scripts = [
    // The top level counts with a name it never declares, and with a declared one.
    new object[] { "For i = 1 To 3 : s = s & i : Next\nWScript.Echo s & \"|\" & i\n", "123|4" },
    new object[] { "Dim i, s\nFor i = 1 To 3\n  s = s & i\nNext\nWScript.Echo s & \"|\" & i\n", "123|4" },
    new object[] { "Option Explicit\nDim i, s\nFor i = 1 To 3 : s = s & i : Next\nWScript.Echo s & \"|\" & i\n", "123|4" },
    // A procedure the body calls reads the counter; one that assigns it moves the loop on.
    new object[] { "Dim i, t\nSub S\n  t = t & i\nEnd Sub\nFor i = 1 To 3 : S : Next\nWScript.Echo t\n", "123" },
    new object[] { "Dim i, t\nSub Skip\n  i = i + 1\nEnd Sub\nFor i = 1 To 6 : t = t & i : Skip : Next\nWScript.Echo t & \"|\" & i\n", "135|7" },
    // The body assigns the counter.
    new object[] { "For i = 1 To 10 : i = i + 1 : s = s & i : Next\nWScript.Echo s & \"|\" & i\n", "246810|11" },
    // A procedure counts with a variable of the module.
    new object[] { "Dim g\nSub Run\n  For g = 1 To 2 : Next\nEnd Sub\nRun\nWScript.Echo g\n", "3" },
    new object[] { "g = 0\nFunction Sum(n)\n  For g = 1 To n : Sum = Sum + g : Next\nEnd Function\nWScript.Echo Sum(4) & \"|\" & g\n", "10|5" },
    // A module whose procedures pass a dynamic array and a counter by reference: the counter of the top level may hold an array, which adds no kind to its step (#1934).
    new object[] { "Sub Shuffle(ByRef r(), a(), b(), ByRef i, ByRef ai, ByRef bi, al, bl)\n  r(i) = a(ai) : ai = ai + 1 : If ai > al Then Do : i = i + 1 : r(i) = b(bi) : bi = bi + 1 : Loop until bi = bl\nEnd Sub\nFunction Merger(a(), b(), bl)\n  Dim res(), ai, bi, i : ReDim res(ubound(a) + bl) : ai = 0 : bi = 0\n  For i = 0 To ubound(res)\n    If a(ai) < b(bi) Then Shuffle res, a, b, i, ai, bi, ubound(a), bl Else Shuffle res, b, a, i, bi, ai, bl, ubound(a)\n  Next : Merger = res\nEnd Function\nDim i\nFor i = 1 To 3 : s = s & i : Next\nWScript.Echo s & \"|\" & i\n", "123|4" },
    // A loop that runs no pass, a negative step, Exit For, a fractional step.
    new object[] { "For i = 5 To 1 : s = s & i : Next\nWScript.Echo \"[\" & s & \"]\" & i\n", "[]5" },
    new object[] { "For i = 3 To 1 Step -1 : s = s & i : Next\nWScript.Echo s & \"|\" & i\n", "321|0" },
    new object[] { "For i = 1 To 9\n  If i = 2 Then Exit For\nNext\nWScript.Echo i\n", "2" },
    new object[] { "For i = 0 To 1 Step 0.5 : s = s & i & \" \" : Next\nWScript.Echo s & \"|\" & i\n", "0 0.5 1 |1.5" },
    // An error in the body under On Error Resume Next goes on with the loop.
    new object[] { "On Error Resume Next\nFor i = 1 To 3 : x = 1 / 0 : n = n + 1 : Next\nWScript.Echo n & \"|\" & i & \"|\" & Err.Number\n", "3|4|11" },
    // Nested loops over two variables of the module.
    new object[] { "For i = 1 To 2\n  For j = 1 To 2 : s = s & i & j & \" \" : Next\nNext\nWScript.Echo s & i & j\n", "11 12 21 22 33" }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string cscript)
    => Assert.That(Run(script), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints(string script, string cscript)
    => Assert.That(CScriptHost.Lines(script, "vbs-for-module", keepEmpty: true), Is.EqualTo((0, cscript)));

  /// <summary>A name that is no variable is still no counter.</summary>
  [TestCase("Const k = 1\nFor k = 1 To 2 : Next\n", "the counter 'k' is no numeric variable of the procedure or the module")]
  [TestCase("Sub P\nEnd Sub\nFor P = 1 To 2 : Next\n", "the counter 'P' is no numeric variable of the procedure or the module")]
  public void ANameThatIsNoVariable_IsRefused(string script, string message) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message));
  }

  /// <summary>VBA: a typed variable of the module counts a loop of a procedure, and keeps the value past the end.</summary>
  [Test]
  public void Vba_AModuleLongCounter_HoldsTheValuePastTheEnd() {
    var module = VisualBasicFrontendTests.Import("Option Explicit\nPrivate i As Long\nPublic Function F() As Long\n    Dim s As Long\n    For i = 1 To 3\n        s = s + i\n    Next\n    F = s * 10 + i\nEnd Function\n");
    Assert.That(VisualBasicFrontendTests.Run(module, "F"), Is.EqualTo("64"));
  }

  /// <summary>
  /// VBA: a Variant variable of the module is a counter too, which may hold whatever the module's
  /// other procedures leave in it: the loop is refused for the kinds VBA's typed lowering does not
  /// take in a counter, as a Variant local of unknown kinds is, and no longer as no variable.
  /// </summary>
  [Test]
  public void Vba_AModuleVariantCounter_IsRefusedForTheKindsItMayHold() {
    var result = Polypiler.Core.Frontends.VisualBasic.VisualBasicFrontend.Import("Test.bas", "Option Explicit\nPrivate v As Variant\nPublic Function F() As Long\n    For v = 3 To 1 Step -1\n    Next\nEnd Function\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("a For loop whose Variant counter 'v' may hold").And.None.Contains("no numeric variable"));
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
