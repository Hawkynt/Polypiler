using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// An array passed by value is a copy of it (#1916): to a <c>ByVal</c> parameter, or in parentheses to
/// a <c>ByRef</c> one, a store into an element of the parameter leaves the caller's array alone;
/// passed by reference, the default, the elements are shared. Wine's cscript prints what each row
/// expects.
/// </summary>
[TestFixture]
public sealed class VBScriptByValArrayTests {

  private const string Grow = "Sub Grow(ByVal d)\n  d(0) = \"m\"\nEnd Sub\n";

  /// <summary>The script and the lines cscript echoes.</summary>
  private static readonly object[] _scripts = [
    // ByVal: a variable of the script and a local keep their elements.
    new object[] { Grow + "q = Array(\"p\")\nGrow q\nWScript.Echo q(0)\nSub Two()\n  Dim t\n  t = Array(\"a\")\n  Grow t\n  WScript.Echo t(0)\nEnd Sub\nTwo\n", "p\na" },
    // The callee sees its own store, the caller its own element.
    new object[] { "Function Last(ByVal d)\n  d(1) = \"m\"\n  Last = d(1)\nEnd Function\nq = Array(\"p\", \"r\")\nWScript.Echo Last(q) & q(1)\n", "mr" },
    // In parentheses to a ByRef parameter: a copy; without them: shared.
    new object[] { "Sub Fill(x)\n  x(0) = 9\nEnd Sub\nb = Array(1, 2)\nFill (b)\nWScript.Echo b(0)\nFill b\nWScript.Echo b(0)\n", "1\n9" },
    // The empty array passed by value.
    new object[] { "Function U(ByVal d)\n  U = UBound(d)\nEnd Function\nWScript.Echo U(Array())\n", "-1" },
    // A scalar passed by value and indexed: 13, as before.
    new object[] { Grow + "Grow Array(1)\nOn Error Resume Next\ns = 3\nGrow s\nWScript.Echo Err.Number & \"|\" & s\n", "13|3" }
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
    => Assert.That(CScriptHost.Lines(script, "vbs-byval-array"), Is.EqualTo((0, expected)));

}
