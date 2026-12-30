using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// A single-line <c>If</c> that ends with <c>End If</c> (#1879), after its last statement or after a
/// <c>:</c>, as cscript takes it: the statement means what it means without it. Microsoft's cscript is
/// the reference; Wine's cscript answers every row alike.
/// </summary>
[TestFixture]
public sealed class VBScriptSingleLineEndIfTests {

  /// <summary>The script and the lines cscript echoes.</summary>
  private static readonly object[] _scripts = [
    // The helper of one line the tasks write, for a true and a false condition.
    new object[] { "Function IIf(a, b, c): If a Then IIf = b Else IIf = c End If: End Function\nWScript.Echo IIf(True, 1, 2) & IIf(False, 1, 2)\n", "12" },
    new object[] { "function iif(a,b,c) :if a then iif=b else iif =c end if : end function\nWScript.Echo iif(1 > 2, \"y\", \"n\")\n", "n" },
    // After the last statement of the Then branch, without an Else.
    new object[] { "If 1 Then WScript.Echo \"x\" End If\nIf 0 Then WScript.Echo \"y\" End If\n", "x" },
    // Several statements, after one ':' and after several, and more statements of the line after it.
    new object[] { "If 1 Then WScript.Echo \"p\" : WScript.Echo \"q\" End If\n", "p\nq" },
    new object[] { "If 1 Then x = 1 :: : End If : y = 2\nWScript.Echo x & y\n", "12" },
    new object[] { "If 0 Then x = 5 Else y = 7 : End If\nWScript.Echo x & \"|\" & y\n", "|7" },
    // In a procedure.
    new object[] { "Sub P(n)\n  If n > 0 Then WScript.Echo \"+\" Else WScript.Echo \"-\" End If\nEnd Sub\nP 1 : P -1\n", "+\n-" }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string cscript)
    => Assert.That(Run(script), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints(string script, string cscript)
    => Assert.That(CScriptHost.Lines(script, "vbs-end-if", keepEmpty: true), Is.EqualTo((0, cscript)));

  /// <summary>
  /// An End If no If opened, a second one, one after an empty branch, and one right after a call without
  /// arguments, which takes it for its first argument, stay syntax errors, as in Microsoft's cscript
  /// (Wine's accepts the last).
  /// </summary>
  [TestCase("WScript.Echo 1\nEnd If\n")]
  [TestCase("If 1 Then x = 1 End If End If\n")]
  [TestCase("If 1 Then End If\n")]
  [TestCase("Sub S\n  WScript.Echo \"s\"\nEnd Sub\nIf True Then S End If\n")]
  public void AnEndIfOutsideASingleLineIf_IsASyntaxError(string script)
    => Assert.That(VBScriptFrontend.Import("t.vbs", script).Diagnostics.Select(diagnostic => diagnostic.Code), Has.Some.EqualTo("PLY2600"));

  /// <summary>The lines the script writes, run in the interpreter.</summary>
  private static string Run(string script) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    IrInterpreter.Instantiate(result.Module!, lines.Add).Call("Main");
    return string.Join("\n", lines);
  }

}
