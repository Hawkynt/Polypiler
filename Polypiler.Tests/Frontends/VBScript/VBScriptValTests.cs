using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// VBScript has no <c>Val</c> (#1813): Microsoft's cscript raises error 13, "Type mismatch: 'Val'",
/// where a call of it runs, and a script's own <c>Val</c> is called as any procedure of the script.
/// The classic dialect keeps its <c>Val</c>. Microsoft's cscript is the reference; a row Wine's cscript
/// answers otherwise carries its value and runs under cscript on Windows alone.
/// </summary>
[TestFixture]
public sealed class VBScriptValTests {

  /// <summary>The function <c>F</c>, what cscript returns for it, and what Wine's cscript returns where it differs.</summary>
  private static readonly object?[] _programs = [
    new object?[] { "Function F()\n  On Error Resume Next\n  Dim x\n  x = Val(\"12\")\n  F = Err.Number & \"|\" & IsEmpty(x)\nEnd Function\n", "13|True", "438|True" },
    new object?[] { "Function F()\n  On Error Resume Next\n  F = Val(\"12abc\") + 1\n  F = Err.Number\nEnd Function\n", "13", "438" },
    // The arguments are evaluated before the error.
    new object?[] { "Dim n\nFunction G()\n  n = n + 1 : G = \"1\"\nEnd Function\nFunction F()\n  On Error Resume Next\n  Dim x\n  x = Val(G())\n  F = Err.Number & \"|\" & n\nEnd Function\n", "13|1", "438|1" },
    // A script's own Val is its function.
    new object?[] { "Function Val(s)\n  Val = 7\nEnd Function\nFunction F()\n  F = Val(\"12\")\nEnd Function\n", "7", null }
  ];

  [TestCaseSource(nameof(_programs))]
  public void Val_RunsAsCScriptRunsIt(string program, string cscript, string? wine)
    => Assert.That(Text(Call(Imported(program), "F")), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_programs))]
  [Category("EndToEnd")]
  public void Val_IsWhatCScriptPrints(string program, string cscript, string? wine) {
    if (!OperatingSystem.IsWindows() && wine is not null)
      Assert.Ignore($"Wine's VBScript gives {wine} where Microsoft's cscript, the reference, gives {cscript}.");
    var (exit, output) = CScript(program + "WScript.Echo F()\n");
    Assert.That((exit, output), Is.EqualTo((0, cscript)));
  }

  /// <summary>Uncaught, the call stops the program with error 13.</summary>
  [Test]
  public void Val_Uncaught_Throws() {
    var module = Imported("Function F()\n  F = Val(\"12\")\nEnd Function\n");
    Assert.That(() => Call(module, "F"), Throws.InstanceOf<IrException>());
  }

  /// <summary>The classic dialect keeps its Val.</summary>
  [Test]
  public void TheClassicDialect_KeepsVal() {
    var result = VisualBasicFrontend.Import("t.bas", "Public Function F() As Double\n    F = Val(\"12abc\")\nEnd Function\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(IrInterpreter.Call(result.Module!, "F", []), Is.EqualTo(12.0));
  }

  private static IrModule Imported(string source) {
    var result = VBScriptFrontend.Import("t.vbs", source);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    return result.Module!;
  }

  private static object? Call(IrModule module, string function) {
    var result = IrInterpreter.Call(module, function, []);
    return result is IrVariant variant ? variant.Value : result;
  }

  private static string Text(object? value) => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";

  /// <summary>cscript's exit code and its output and errors, one line each, under en-US; ignored where no cscript runs.</summary>
  private static (int Exit, string Output) CScript(string source) => CScriptHost.Lines(source, "vbs-val");

}
