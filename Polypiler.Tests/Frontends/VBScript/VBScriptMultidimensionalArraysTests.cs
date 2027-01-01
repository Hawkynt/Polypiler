using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// Arrays of more than one dimension (#1871): fixed and dynamic, of the procedure and of the module,
/// their elements, their bounds, <c>ReDim Preserve</c> and <c>Erase</c>. Microsoft's cscript is the
/// reference; Wine's cscript answers every row alike.
/// </summary>
[TestFixture]
public sealed class VBScriptMultidimensionalArraysTests {

  /// <summary>The script and the lines cscript echoes.</summary>
  private static readonly object[] _scripts = [
    // A fixed array of two dimensions: elements, bounds, the defaults.
    new object[] { "Dim a(2, 3)\na(1, 2) = 5\na(2, 3) = 7\nWScript.Echo a(1, 2) & a(2, 3) & \"|\" & UBound(a) & UBound(a, 2) & LBound(a, 2) & \"|\" & IsEmpty(a(0, 0))\n", "57|230|True" },
    // Three dimensions.
    new object[] { "Dim t(1, 2, 3)\nt(1, 2, 3) = \"z\"\nt(0, 1, 2) = 4\nWScript.Echo t(1, 2, 3) & t(0, 1, 2) & UBound(t, 3) & UBound(t, 1)\n", "z431" },
    // A dynamic local sized by ReDim: Levenshtein distance.
    new object[] { "Function Lev(s1, s2)\n  Dim d(), i, j, n1, n2\n  n1 = Len(s1) + 1 : n2 = Len(s2) + 1\n  ReDim d(n1, n2)\n  For i = 1 To n1 : d(i, 1) = i - 1 : Next\n  For j = 1 To n2 : d(1, j) = j - 1 : Next\n  For i = 2 To n1\n    For j = 2 To n2\n      d(i, j) = d(i - 1, j - 1) + Abs(Mid(s1, i - 1, 1) <> Mid(s2, j - 1, 1))\n      If d(i - 1, j) + 1 < d(i, j) Then d(i, j) = d(i - 1, j) + 1\n      If d(i, j - 1) + 1 < d(i, j) Then d(i, j) = d(i, j - 1) + 1\n    Next\n  Next\n  Lev = d(n1, n2)\nEnd Function\nWScript.Echo Lev(\"kitten\", \"sitting\") & Lev(\"\", \"abc\")\n", "33" },
    // The smallest: one element.
    new object[] { "Sub S\n  Dim g()\n  ReDim g(0, 0)\n  g(0, 0) = 1\n  WScript.Echo g(0, 0) & UBound(g, 1) & UBound(g, 2)\nEnd Sub\nS\n", "100" },
    // A dynamic array of the module, ReDim Preserve of the last dimension, and of another one (9).
    new object[] { "Dim m()\nReDim m(1, 2)\nm(1, 2) = \"x\"\nReDim Preserve m(1, 4)\nm(0, 4) = \"y\"\nWScript.Echo m(1, 2) & m(0, 4) & UBound(m, 2)\nOn Error Resume Next\nReDim Preserve m(2, 4)\nWScript.Echo Err.Number\n", "xy4\n9" },
    // An index outside its dimension, too few indices and a dimension outside the array are 9.
    new object[] { "On Error Resume Next\nDim a(1, 1)\nx = a(2, 0)\nWScript.Echo Err.Number : Err.Clear\nx = a(0)\nWScript.Echo Err.Number : Err.Clear\nx = UBound(a, 3)\nWScript.Echo Err.Number\n", "9\n9\n9" },
    // Erase of a fixed array empties its elements; of a dynamic one releases it.
    new object[] { "Dim y(1, 1)\ny(1, 1) = 5\nErase y\nWScript.Echo \"[\" & y(1, 1) & \"]\" & UBound(y, 2)\n", "[]1" },
    new object[] { "Sub S\n  Dim z(), x\n  ReDim z(1, 1)\n  Erase z\n  On Error Resume Next\n  x = z(0, 0)\n  WScript.Echo Err.Number\nEnd Sub\nS\n", "9" },
    // What looks at an array.
    new object[] { "Dim q(2, 2)\nWScript.Echo IsArray(q) & VarType(q) & TypeName(q)\n", "True8204Variant()" }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string cscript)
    => Assert.That(Run(script), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints(string script, string cscript)
    => Assert.That(CScriptHost.Lines(script, "vbs-multidimensional", keepEmpty: true), Is.EqualTo((0, cscript)));

  /// <summary>What this first step leaves refused: the array as a whole value, another number of dimensions, other lower bounds.</summary>
  [TestCase("Dim a(1, 1), b\nb = a\n", "the multidimensional array 'a' as a whole value")]
  [TestCase("Sub P(x)\nEnd Sub\nDim a(1, 1)\nP a\n", "the multidimensional array 'a' as a whole value")]
  [TestCase("Dim a(1, 1), v\nFor Each v In a : Next\n", "the multidimensional array 'a' as a whole value")]
  [TestCase("Dim a()\nReDim a(1, 1)\nReDim a(1, 1, 1)\n", "ReDim of 'a' to 3 dimensions, which has 2")]
  [TestCase("Class C\n  Private X(1, 2)\n  Sub Put\n    X(1, 2) = 9\n  End Sub\nEnd Class\n", "an assignment to something that is no variable, element or field")]
  public void WhatStaysRefused_IsRefused(string script, string message) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message));
  }

  /// <summary>VBA: a fixed typed array of two dimensions from 1, its elements and bounds.</summary>
  [Test]
  public void Vba_AFixedTypedArrayOfTwoDimensions() {
    var module = Polypiler.Tests.Frontends.VisualBasic.VisualBasicFrontendTests.Import("Option Explicit\nPublic Function F() As Long\n    Dim a(1 To 2, 1 To 3) As Long\n    a(2, 3) = 7\n    a(1, 1) = 1\n    F = a(2, 3) * 1000 + a(1, 1) * 100 + UBound(a, 2) * 10 + LBound(a, 1)\nEnd Function\n");
    Assert.That(Polypiler.Tests.Frontends.VisualBasic.VisualBasicFrontendTests.Run(module, "F"), Is.EqualTo("7131"));
  }

  /// <summary>VBA: a dynamic array of more dimensions holds its lengths as Variants, so only one of Variants is taken; different lower bounds are refused.</summary>
  [TestCase("Option Explicit\nPublic Sub S()\n    Dim a() As Double\n    ReDim a(1, 1)\nEnd Sub\n", "the dynamic multidimensional array of Doubles 'a'")]
  [TestCase("Option Explicit\nPublic Sub S()\n    Dim a(1 To 2, 0 To 2) As Long\nEnd Sub\n", "the array 'a' whose dimensions start at different lower bounds")]
  [TestCase("Option Explicit\nPublic Sub S()\n    Dim a()\n    ReDim a(1, 1)\n    ReDim a(1 To 2, 1 To 2)\nEnd Sub\n", "ReDim with a lower bound other than the 0 of 'a'")]
  [TestCase("Option Explicit\nPublic Sub S()\n    Dim a(1, 1) As Long\n    ReDim a(2, 2)\nEnd Sub\n", "ReDim of the fixed multidimensional array 'a'")]
  public void Vba_WhatStaysRefused_IsRefused(string source, string message) {
    var result = Polypiler.Core.Frontends.VisualBasic.VisualBasicFrontend.Import("Test.bas", source);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message));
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
