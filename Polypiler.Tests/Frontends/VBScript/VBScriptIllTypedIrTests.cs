using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// Scripts whose lowering built IR the verifier refused: the <c>Null</c> tests of a string built-in
/// joined with a bitwise <c>Or</c> (#1864), and arithmetic on a string parameter of a clone converted
/// straight to a number (#1865). Microsoft's cscript is the reference; Wine's cscript answers alike.
/// </summary>
[TestFixture]
public sealed class VBScriptIllTypedIrTests {

  /// <summary>The script and the lines cscript echoes.</summary>
  private static readonly object[] _scripts = [
    // #1864: a built-in whose string arguments may be Null, compared with a Boolean.
    new object[] { "Function C(a, b)\n  C = (InStr(a, b) = False)\nEnd Function\nWScript.Echo C(\"abc\", \"z\") & \"|\" & C(\"abc\", \"b\") & \"|\" & C(Null, \"b\")\n", "True|False|" },
    new object[] { "Function C(a)\n  C = (InStr(a, \"b\") = False)\nEnd Function\nWScript.Echo C(\"abc\") & \"|\" & C(\"x\")\n", "False|True" },
    new object[] { "Function C(a, b)\n  C = (InStr(1, a, b) = 0) & \"|\" & IsNull(InStr(a, b) = True)\nEnd Function\nWScript.Echo C(\"abc\", \"c\") & \"/\" & C(\"abc\", Null)\n", "False|False/|True" },
    // #1865: arithmetic on a parameter the call site makes a String.
    new object[] { "Function F(n)\n  F = n ^ 2 & \"|\" & 2 ^ n & \"|\" & n * 2 & \"|\" & n / 4 & \"|\" & n + 1 & \"|\" & n - 1 & \"|\" & Int(n / 3) & \"|\" & TypeName(n + 1)\nEnd Function\nWScript.Echo F(\"2\")\nWScript.Echo F(\"2.5\")\n", "4|4|4|0.5|3|1|0|Double\n6.25|5.65685424949238|5|0.625|3.5|1.5|0|Double" },
    new object[] { "Function F(a, b)\n  F = a + b & \"|\" & a * b & \"|\" & b - a\nEnd Function\nWScript.Echo F(\"3\", \"4\")\n", "34|12|1" },
    new object[] { "Function F(n)\n  F = 3 ^ n - 1\nEnd Function\nWScript.Echo F(\"3\")\n", "26" },
    new object[] { "On Error Resume Next\nFunction F(n)\n  F = n * 2\nEnd Function\nx = F(\"x\")\nWScript.Echo Err.Number & \"|\" & IsEmpty(x)\n", "13|True" }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string cscript)
    => Assert.That(Run(script), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints(string script, string cscript)
    => Assert.That(CScriptHost.Lines(script, "vbs-ill-typed", keepEmpty: true), Is.EqualTo((0, cscript)));

  /// <summary>The lines the script writes, run in the interpreter.</summary>
  private static string Run(string script) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    var lines = new List<string>();
    IrInterpreter.Instantiate(result.Module!, lines.Add).Call("Main");
    return string.Join("\n", lines);
  }

}
