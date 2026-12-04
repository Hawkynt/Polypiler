using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// A whole assignment to a variable a script declares an array (#1808): <c>Dim b()</c> or <c>Dim b(n)</c>,
/// a local, a module variable or a field of a class. Microsoft's cscript raises error 13 where it runs and
/// leaves the array as it was; a <c>Variant</c> (<c>Dim y</c>) takes the array. Microsoft's cscript is the
/// reference; Wine's takes the assignment, so those rows carry its value and run under cscript on Windows
/// alone.
/// </summary>
[TestFixture]
public sealed class VBScriptArrayLetTests {

  /// <summary>The function <c>F</c>, what cscript returns for it, and what Wine's cscript returns where it differs.</summary>
  private static readonly object?[] _programs = [
    // A Variant takes the array.
    new object?[] { "Function F()\n  Dim y, c()\n  ReDim c(3)\n  y = c\n  F = UBound(y)\nEnd Function\n", "3", null },
    new object?[] { "Function F()\n  Dim y\n  ReDim y(1)\n  y = Array(1, 2, 3)\n  F = UBound(y)\nEnd Function\n", "2", null },
    // A dynamic array assigned an array, a scalar and Empty: error 13, the array unchanged.
    new object?[] { "Function F()\n  Dim b(), c()\n  ReDim b(1) : ReDim c(3)\n  On Error Resume Next\n  b = c\n  F = Err.Number & \"|\" & UBound(b)\nEnd Function\n", "13|1", "0|3" },
    new object?[] { "Function F()\n  Dim b()\n  ReDim b(1) : b(1) = 7\n  On Error Resume Next\n  b = 5\n  F = Err.Number & \"|\" & UBound(b) & b(1)\nEnd Function\n", "13|17", "" },
    new object?[] { "Function F()\n  Dim b()\n  ReDim b(1)\n  On Error Resume Next\n  b = Empty\n  F = Err.Number & \"|\" & UBound(b)\nEnd Function\n", "13|1", "" },
    // An erased dynamic array is still one.
    new object?[] { "Function F()\n  Dim b(), c()\n  ReDim b(1) : ReDim c(3)\n  Erase b\n  On Error Resume Next\n  b = c\n  F = Err.Number\nEnd Function\n", "13", "0" },
    // A fixed array: Wine raises 445.
    new object?[] { "Function F()\n  Dim b(2)\n  b(0) = 4\n  On Error Resume Next\n  b = Array(1)\n  F = Err.Number & \"|\" & UBound(b) & b(0)\nEnd Function\n", "13|24", "445|24" },
    // A module variable.
    new object?[] { "Dim g()\nFunction F()\n  ReDim g(1)\n  On Error Resume Next\n  g = Array(1, 2, 3)\n  F = Err.Number & \"|\" & UBound(g)\nEnd Function\n", "13|1", "0|2" },
    // A field of a class.
    new object?[] { "Class K\n  Private a(2)\n  Function M()\n    On Error Resume Next\n    a = Array(1, 2, 3, 4)\n    M = Err.Number & \"|\" & UBound(a)\n  End Function\nEnd Class\nFunction F()\n  Dim k : Set k = New K\n  F = k.M()\nEnd Function\n", "13|2", "445|2" },
    // The value is evaluated before the error.
    new object?[] { "Dim n\nFunction G()\n  n = n + 1 : G = 1\nEnd Function\nFunction F()\n  Dim b()\n  ReDim b(0)\n  On Error Resume Next\n  b = G()\n  F = Err.Number & \"|\" & n\nEnd Function\n", "13|1", "0|1" }
  ];

  [TestCaseSource(nameof(_programs))]
  public void AnAssignmentToAnArrayVariable_RunsAsCScriptRunsIt(string program, string cscript, string? wine)
    => Assert.That(Text(Call(Imported(program), "F")), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_programs))]
  [Category("EndToEnd")]
  public void AnAssignmentToAnArrayVariable_IsWhatCScriptPrints(string program, string cscript, string? wine) {
    if (!OperatingSystem.IsWindows() && wine is not null)
      Assert.Ignore($"Wine's VBScript gives {wine} where Microsoft's cscript, the reference, gives {cscript}.");
    var (exit, output) = CScript(program + "WScript.Echo F()\n");
    Assert.That((exit, output), Is.EqualTo((0, cscript)));
  }

  /// <summary>Uncaught, the assignment stops the program with error 13.</summary>
  [Test]
  public void AnAssignmentToAnArrayVariable_Uncaught_Throws() {
    var module = Imported("Function F()\n  Dim b(), c()\n  ReDim c(3)\n  b = c\n  F = UBound(b)\nEnd Function\n");
    Assert.That(() => Call(module, "F"), Throws.InstanceOf<IrException>());
  }

  [Test]
  [Category("EndToEnd")]
  public void AnAssignmentToAnArrayVariable_Uncaught_IsCScriptsRuntimeError13() {
    if (!OperatingSystem.IsWindows())
      Assert.Ignore("Wine's VBScript takes the assignment where Microsoft's cscript, the reference, raises error 13.");
    var (_, output) = CScript("Function F()\n  Dim b(), c()\n  ReDim c(3)\n  b = c\n  F = UBound(b)\nEnd Function\nWScript.Echo \"before\"\nWScript.Echo F()\n");
    Assert.That(output, Does.StartWith("before").And.Match(@"\(4, \d+\) Microsoft VBScript runtime error: Type mismatch"));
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
  private static (int Exit, string Output) CScript(string source) => CScriptHost.Lines(source, "vbs-array-let");

}
