using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// A <c>ReDim</c> of a name no <c>Dim</c> declared declares the dynamic array it sizes (#1891), under
/// <c>Option Explicit</c> too: a variable of the script at the top of it, a local of a procedure or a
/// method in one. Wine's cscript prints what each row expects.
/// </summary>
[TestFixture]
public sealed class VBScriptReDimDeclaresTests {

  /// <summary>The script and the lines cscript echoes.</summary>
  private static readonly object[] _scripts = [
    // A local of a function, a variable of the script, ReDim Preserve after.
    new object[] { "Function F(n)\n  ReDim t(n)\n  t(n) = 5\n  F = UBound(t) & t(n)\nEnd Function\nWScript.Echo F(3)\nReDim g(1)\ng(1) = \"x\"\nWScript.Echo UBound(g) & g(1)\nReDim Preserve g(2)\nWScript.Echo UBound(g) & g(1)\n", "35\n1x\n2x" },
    // Under Option Explicit; a procedure resizes the script's array; a ReDim in a block, of 0 and of -1.
    new object[] { "Option Explicit\nReDim h(2)\nWScript.Echo UBound(h)\nSub S()\n  ReDim h(5)\nEnd Sub\nS\nWScript.Echo UBound(h)\nSub L()\n  If True Then\n    ReDim k(0)\n  End If\n  k(0) = 7\n  WScript.Echo UBound(k) & k(0)\n  ReDim k(-1)\n  WScript.Echo UBound(k)\nEnd Sub\nL\n", "2\n5\n07\n-1" },
    // A local of a method of a class.
    new object[] { "Class C\n  Public Sub Go()\n    ReDim w(2)\n    w(2) = \"c\"\n    WScript.Echo w(2) & UBound(w)\n  End Sub\nEnd Class\nSet o = New C\no.Go\n", "c2" }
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
    => Assert.That(CScriptHost.Lines(script, "vbs-redim-declares"), Is.EqualTo((0, expected)));

  /// <summary>A ReDim of a name the script declares otherwise - a constant, a procedure - stays refused.</summary>
  [TestCase("Const c = 1\nReDim c(2)\n")]
  [TestCase("Sub P()\nEnd Sub\nReDim P(2)\n")]
  public void AReDimOfANameThatIsNoVariable_IsRefused(string script)
    => Assert.That(VBScriptFrontend.Import("t.vbs", script).Diagnostics, Is.Not.Empty);

  /// <summary>A name a Dim declares and a ReDim sizes is declared once.</summary>
  [Test]
  public void ANameADimDeclares_IsNotDeclaredAgain() {
    var result = VBScriptFrontend.Import("t.vbs", "Dim a()\nReDim a(1)\nSub P()\n  Dim b()\n  ReDim b(1)\n  ReDim a(2)\nEnd Sub\nP\nWScript.Echo UBound(a)\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    IrInterpreter.Instantiate(result.Module!, lines.Add).Call("Main");
    Assert.That(lines, Is.EqualTo(new[] { "2" }));
  }

  /// <summary>Without Option Explicit, a name the script both resizes and assigns is the array.</summary>
  [Test]
  public void ANameResizedAndAssigned_IsDeclaredOnce() {
    var result = VBScriptFrontend.Import("t.vbs", "ReDim a(1)\na(1) = 2\nb = a(1)\nSub P()\n  ReDim c(0)\n  c(0) = 3\n  d = c(0)\n  WScript.Echo d\nEnd Sub\nP\nWScript.Echo b\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    IrInterpreter.Instantiate(result.Module!, lines.Add).Call("Main");
    Assert.That(lines, Is.EqualTo(new[] { "3", "2" }));
  }

}
