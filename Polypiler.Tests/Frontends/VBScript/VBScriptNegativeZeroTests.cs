using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// The text of a negative zero (#1814): Microsoft's cscript writes a <c>Double</c> or a <c>Single</c>
/// -0 as <c>-0</c>, through <c>CStr</c>, <c>&amp;</c> and <c>WScript.Echo</c> alike; an integer has
/// no negative zero. The classic dialect writes <c>0</c>, as LibreOffice does. Microsoft's cscript is
/// the reference; a row Wine's cscript answers otherwise carries its value and runs under cscript on
/// Windows alone.
/// </summary>
[TestFixture]
public sealed class VBScriptNegativeZeroTests {

  /// <summary>The script, the lines cscript echoes, and what Wine's cscript echoes where it differs.</summary>
  private static readonly object?[] _scripts = [
    new object?[] { "WScript.Echo CStr(Fix(-0.5))\n", "-0", "0" },
    new object?[] { "WScript.Echo Fix(-0.5)\n", "-0", "0" },
    new object?[] { "WScript.Echo \"<\" & Fix(-0.5) & \">\"\n", "<-0>", "<0>" },
    new object?[] { "WScript.Echo CDbl(0)\n", "0", null },
    new object?[] { "WScript.Echo CStr(-0.5 * 0)\n", "-0", "0" },
    new object?[] { "WScript.Echo CStr(Int(Fix(-0.5)))\n", "-0", "0" },
    new object?[] { "WScript.Echo CStr(CSng(Fix(-0.5)))\n", "-0", "0" },
    new object?[] { "WScript.Echo CStr(CInt(Fix(-0.5)))\n", "0", null },
    new object?[] { "WScript.Echo CStr(-4.94065645841247E-324)\n", "-4.94065645841247E-324", null },
    // A Variant that holds the number.
    new object?[] { "Dim v\nv = Fix(-0.5)\nWScript.Echo \"\" & v\n", "-0", "0" },
    // An operand with an effect is evaluated once, in its place.
    new object?[] { "Dim n\nFunction G()\n  n = n + 1 : G = -0.5\nEnd Function\nWScript.Echo CStr(Fix(CDbl(G()))) & \"|\" & CStr(CSng(Fix(CDbl(G())))) & \"|\" & n\n", "-0|-0|2", "0|0|2" },
    new object?[] { "Dim d\nd = -0.5\nWScript.Echo CStr(Fix(CDbl(d))) & \"|\" & CStr(Fix(CDbl(-d)))\n", "-0|0", "0|0" }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheText_IsWhatCScriptPrints_InTheInterpreter(string script, string cscript, string? wine)
    => Assert.That(Run(script), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheText_IsWhatCScriptPrints(string script, string cscript, string? wine) {
    if (!OperatingSystem.IsWindows() && wine is not null)
      Assert.Ignore($"Wine's VBScript gives {wine} where Microsoft's cscript, the reference, gives {cscript}.");
    Assert.That(CScript(script), Is.EqualTo((0, cscript)));
  }

  /// <summary>The classic dialect writes a negative zero as 0, as LibreOffice does (docs/adr/evidence/2600, <c>DoubleText(-0#)</c>).</summary>
  [TestCase("Double", "0")]
  [TestCase("Single", "0")]
  public void TheClassicDialect_WritesZero(string type, string expected) {
    var result = VisualBasicFrontend.Import("t.bas", $"Public Function F() As String\n    Dim d As {type}\n    d = -0.5\n    F = CStr(Fix(d)) & Fix(d)\nEnd Function\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(IrInterpreter.Call(result.Module!, "F", []), Is.EqualTo(expected + expected));
  }

  /// <summary>The lines the script writes, run in the interpreter.</summary>
  private static string Run(string script) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    var instance = IrInterpreter.Instantiate(result.Module!, lines.Add);
    instance.Call("Main");
    return string.Join("\n", lines);
  }

  /// <summary>cscript's exit code and its output, one line each, under en-US; ignored where no cscript runs.</summary>
  private static (int Exit, string Output) CScript(string source) => CScriptHost.Lines(source, "vbs-negzero", keepEmpty: true);

}
