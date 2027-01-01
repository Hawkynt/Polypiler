using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// <c>Const</c> with a list of constants (#1884): each <c>name = literal</c> of the list, ',' between, at
/// the top level and in a procedure. Microsoft's cscript is the reference; Wine's cscript answers every
/// row alike.
/// </summary>
[TestFixture]
public sealed class VBScriptConstListTests {

  /// <summary>The script and the lines cscript echoes.</summary>
  private static readonly object[] _scripts = [
    new object[] { "Const a = 1, b = \"x\", c = True\nWScript.Echo a & b & c\n", "1xTrue" },
    new object[] { "Option Explicit\nPrivate Const p = 2, q = -3\nPublic Const r = 4, s = 5\nSub Run\n  Const m = 100, mm = 28000\n  WScript.Echo m + mm\nEnd Sub\nRun\nWScript.Echo p & q & r & s\n", "28100\n2-345" },
    // One constant, as before.
    new object[] { "Const one = 1\nWScript.Echo one\n", "1" }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string cscript)
    => Assert.That(Run(script), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints(string script, string cscript)
    => Assert.That(CScriptHost.Lines(script, "vbs-const-list", keepEmpty: true), Is.EqualTo((0, cscript)));

  /// <summary>An item without a value, a trailing ',', an item of no literal and a repeated name stay compile errors, as in cscript.</summary>
  [TestCase("Const a = 1, b\n", "expected '='")]
  [TestCase("Const a = 1,\n", "constant name")]
  [TestCase("Const a = 1, b = x\n", "literal")]
  [TestCase("Const a = 1, a = 2\n", "Name redefined: 'a'")]
  public void AWrongList_IsASyntaxError(string script, string message) {
    var diagnostics = VBScriptFrontend.Import("t.vbs", script).Diagnostics;
    Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Has.Some.EqualTo("PLY2600"));
    Assert.That(diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message));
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
