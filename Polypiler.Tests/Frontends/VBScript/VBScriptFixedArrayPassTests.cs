using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// A fixed-size array passed to a procedure (#1886): a <c>Variant</c> parameter holds it as a
/// <c>Sequence</c>, as it holds a dynamic one, sharing the elements <c>ByRef</c> and copying them
/// <c>ByVal</c>. Microsoft's cscript is the reference; Wine's cscript gives the same for every row.
/// </summary>
[TestFixture]
public sealed class VBScriptFixedArrayPassTests {

  /// <summary>The script and the lines cscript echoes.</summary>
  private static readonly object[] _scripts = [
    // ByRef, the default, shares the elements; ByVal copies them.
    new object[] { "Sub Fill(x)\n  x(2) = 9\nEnd Sub\nDim a(2)\nFill a\nWScript.Echo a(2)\n", "9" },
    new object[] { "Sub V(ByVal y)\n  y(1) = 0\nEnd Sub\nDim a(2)\na(1) = 5\nV a\nWScript.Echo a(1)\n", "5" },
    new object[] { "Sub V(ByVal y)\n  y(1) = 0\nEnd Sub\nDim a\na = Array(1, 5)\nV a\nWScript.Echo a(1)\n", "5" },
    // A parenthesized argument is a value: a copy, of a fixed array as of a dynamic one.
    new object[] { "Sub Fill(x)\n  x(2) = 9\nEnd Sub\nDim a(2), b\nFill (a)\nb = Array(1, 2, 3)\nFill (b)\nWScript.Echo \"[\" & a(2) & \"]\" & b(2)\n", "[]3" },
    // A local of a procedure, read through LBound, UBound and its elements, and its type.
    new object[] { "Function Sum(x)\n  Dim i\n  For i = LBound(x) To UBound(x) : Sum = Sum + x(i) : Next\nEnd Function\nSub T\n  Dim b(3), i\n  For i = 0 To 3 : b(i) = i * i : Next\n  WScript.Echo Sum(b) & TypeName(b) & IsArray(b)\nEnd Sub\nT\n", "14Variant()True" },
    // An index one past the end raises 9.
    new object[] { "Function E(x)\n  E = x(3)\nEnd Function\nDim a(2)\nOn Error Resume Next\nDim r\nr = E(a)\nWScript.Echo Err.Number\n", "9" },
    // The smallest array, the same parameter given a dynamic one, and the last element.
    new object[] { "Function U(x)\n  U = UBound(x)\nEnd Function\nDim a(0)\nWScript.Echo U(a) & U(Array(1, 2))\n", "01" },
    new object[] { "Function Last(x)\n  Last = x(UBound(x))\nEnd Function\nDim a(4)\na(4) = \"z\"\nWScript.Echo Last(a)\n", "z" },
    // For Each over the parameter.
    new object[] { "Function Twice(x)\n  Dim v\n  For Each v In x : Twice = Twice & v & v : Next\nEnd Function\nDim a(1)\na(0) = \"p\" : a(1) = \"q\"\nWScript.Echo Twice(a)\n", "ppqq" },
    // The array keeps its size: Erase still clears its elements.
    new object[] { "Function Total(x)\n  Total = x(0) + x(1)\nEnd Function\nDim a(1)\na(0) = 2 : a(1) = 3\nWScript.Echo Total(a)\nErase a\nWScript.Echo UBound(a) & \"[\" & a(0) & \"]\"\n", "5\n1[]" }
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
    => Assert.That(CScriptHost.Lines(script, "vbs-fixed-pass"), Is.EqualTo((0, expected)));

  /// <summary>C# and JavaScript take a fixed array passed to a procedure.</summary>
  [Test]
  public void APassedFixedArray_TranslatesToCSharpAndJavaScript() {
    var result = VBScriptFrontend.Import("t.vbs", "Sub Fill(x)\n  x(2) = 9\nEnd Sub\nDim a(2)\nFill a\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(Polypiler.Core.Backends.CSharp.CSharpEmitter.Check(result.Module!), Is.Empty);
    var profile = Polypiler.Core.Backends.JavaScript.JavaScriptProfile.Default;
    var legalized = Polypiler.Core.Backends.JavaScript.JavaScriptEmitter.Legalize(result.Module!, () => PrecomputedImplementations.Module, profile, FloatMode.Accurate);
    Assert.That(Polypiler.Core.Backends.JavaScript.JavaScriptEmitter.Check(legalized, profile), Is.Empty);
  }

}
