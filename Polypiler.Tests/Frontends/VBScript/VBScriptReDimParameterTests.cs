using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// <c>ReDim</c> of a parameter (#1909): a parameter is a <c>Variant</c>, which <c>ReDim</c> gives a new
/// array of <c>Empty</c> elements from 0 and <c>ReDim Preserve</c> what fits of the array it holds, error
/// 13 where it holds none; one passed by reference carries the array back to the caller. Wine's cscript
/// prints what each row expects.
/// </summary>
[TestFixture]
public sealed class VBScriptReDimParameterTests {

  private const string Grow = "Sub Grow(d)\n  ReDim Preserve d(UBound(d) + 1)\n  d(UBound(d)) = \"n\"\nEnd Sub\n";

  /// <summary>The script and the lines cscript echoes.</summary>
  private static readonly object[] _scripts = [
    // ReDim Preserve of a parameter passed by reference, a variable of the script and a local passed.
    new object[] { Grow + "a = Array(\"x\", \"y\")\nGrow a\nWScript.Echo UBound(a) & a(2) & a(0)\nSub L()\n  Dim t\n  t = Array(1)\n  Grow t\n  Grow t\n  WScript.Echo UBound(t) & t(2)\nEnd Sub\nL\n", "2nx\n2n" },
    // A plain ReDim of a parameter that holds a scalar.
    new object[] { "Sub Fresh(d)\n  ReDim d(2)\n  d(0) = 7\nEnd Sub\nc = 5\nFresh c\nWScript.Echo UBound(c) & c(0) & IsEmpty(c(1))\n", "27True" },
    // ByVal: the caller keeps its array.
    new object[] { "Sub Copy(ByVal d)\n  ReDim Preserve d(5)\n  WScript.Echo UBound(d)\nEnd Sub\na = Array(1, 2, 3)\nCopy a\nWScript.Echo UBound(a)\n", "5\n2" },
    // A function that shrinks its parameter by one.
    new object[] { "Function Shrink(arr)\n  ReDim Preserve arr(UBound(arr) - 1)\n  Shrink = Join(arr, \",\")\nEnd Function\nWScript.Echo Shrink(Array(1, 2, 3))\n", "1,2" },
    // A parameter of a method of a class, by value.
    new object[] { "Class K\n  Public Function Add(ByVal d, v)\n    ReDim Preserve d(UBound(d) + 1)\n    Add = Join(d, v)\n  End Function\nEnd Class\nDim o\nSet o = New K\nq = Array(\"p\")\nWScript.Echo o.Add(q, \"r\") & UBound(q)\n", "pr0" },
    // ReDim Preserve of a parameter that holds no array is error 13; the caller's value stays.
    new object[] { Grow + "On Error Resume Next\ne = 1\nGrow e\nWScript.Echo Err.Number & \"|\" & e\n", "13|1" }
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
    => Assert.That(CScriptHost.Lines(script, "vbs-redim-parameter"), Is.EqualTo((0, expected)));

  /// <summary>A dynamic array of the module passed by reference stays refused: cscript lets the procedure give it any value.</summary>
  [Test]
  public void ADynamicArrayOfTheModulePassedByReference_StaysRefused() {
    var result = VBScriptFrontend.Import("t.vbs", Grow + "Dim b()\nReDim b(0)\nGrow b\n");
    Assert.That(result.Diagnostics, Has.Some.Matches<Polypiler.Core.Diagnostic>(diagnostic => diagnostic.Message.Contains("the module-level array 'b' passed by reference")));
  }

  /// <summary>A dynamic array local of a procedure passed by reference stays refused, for the same reason: the procedure may give it any value.</summary>
  [Test]
  public void ADynamicArrayLocalPassedByReference_StaysRefused() {
    var result = VBScriptFrontend.Import("t.vbs", Grow + "Sub L()\n  Dim data()\n  ReDim data(0)\n  Grow data\nEnd Sub\nL\n");
    Assert.That(result.Diagnostics, Has.Some.Matches<Polypiler.Core.Diagnostic>(diagnostic => diagnostic.Message.Contains("'Variant' where 'Variant()' is expected")));
  }

}
