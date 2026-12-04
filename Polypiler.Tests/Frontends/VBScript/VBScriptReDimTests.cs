using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Specialize;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// <c>ReDim</c> of a variable that held a scalar (#1755). The definitions of the variable and the reads
/// they reach split it by live range: a web of <c>ReDim</c>s alone is a dynamic array of its own, apart
/// from the scalar. Where a scalar and an array reach one read the variable stays a <c>Variant</c> that
/// holds the array as a <c>Sequence</c>. Microsoft's cscript is the reference; a row Wine's cscript
/// answers otherwise runs on Windows alone.
/// </summary>
[TestFixture]
public sealed class VBScriptReDimTests {

  /// <summary>A class for the variable that held an object.</summary>
  private const string Counter = "Class C\n  Public N\nEnd Class\n";

  /// <summary>The function <c>F</c>, what cscript returns for it, and what Wine's cscript returns where it differs.</summary>
  private static readonly object?[] _programs = [
    // A scalar, then an array: two webs, two locals.
    new object?[] { "Function F()\n  Dim x : x = 1 : ReDim x(5) : x(0) = 7\n  F = UBound(x) & x(0) & \"|\" & VarType(x) & TypeName(x) & IsArray(x) & IsEmpty(x(1))\nEnd Function\n", "57|8204Variant()TrueTrue", null },
    new object?[] { "Function F()\n  Dim x : x = \"s\" : F = x : ReDim x(2) : x(2) = 4 : F = F & UBound(x) & x(2)\nEnd Function\n", "s24", null },
    // A variable that held nothing but Empty is a dynamic array.
    new object?[] { "Function F()\n  Dim y : ReDim y(3) : y(3) = \"z\"\n  F = UBound(y) & y(3)\nEnd Function\n", "3z", null },
    // The array read as a scalar is error 13.
    new object?[] { "Function F()\n  Dim x, y : x = 1 : ReDim x(5)\n  On Error Resume Next\n  y = x + 1\n  F = Err.Number\nEnd Function\n", "13", "458" },
    new object?[] { "Function F()\n  Dim x : x = 1 : ReDim x(5)\n  On Error Resume Next\n  F = \"a\" & x\n  F = Err.Number\nEnd Function\n", "13", "458" },
    // The bounds: one element, and ReDim Preserve of the array the split made.
    new object?[] { "Function F()\n  Dim x : x = 1 : ReDim x(0)\n  F = UBound(x) & \"|\" & VarType(x)\nEnd Function\n", "0|8204", null },
    new object?[] { "Function F()\n  Dim x : x = 1 : ReDim x(1) : x(1) = 3 : ReDim Preserve x(4)\n  F = UBound(x) & x(1)\nEnd Function\n", "43", null },
    // A local of a method of a class.
    new object?[] { "Class K\n  Function M()\n    Dim x : x = 1 : ReDim x(2)\n    M = UBound(x)\n  End Function\nEnd Class\nFunction F()\n  Dim k : Set k = New K\n  F = k.M()\nEnd Function\n", "2", null },
    // A variable that held an object.
    new object?[] { Counter + "Function F()\n  Dim x : Set x = New C : x.N = 2 : F = x.N : ReDim x(1)\n  F = F & UBound(x) & \"|\" & VarType(x)\nEnd Function\n", "21|8204", null },
    // A scalar and an array that reach one read: a Variant that holds a Sequence.
    new object?[] { "Function G(c)\n  Dim x : x = 1\n  If c Then ReDim x(2)\n  G = VarType(x) & TypeName(x) & IsArray(x)\nEnd Function\nFunction F()\n  F = G(True) & \",\" & G(False)\nEnd Function\n", "8204Variant()True,2IntegerFalse", null },
    new object?[] { "Function G(c)\n  Dim x : x = 1\n  If c Then ReDim x(2)\n  If IsArray(x) Then\n    x(1) = 5\n    G = UBound(x) & LBound(x) & x(1)\n  Else\n    G = x + 1\n  End If\nEnd Function\nFunction F()\n  F = G(True) & \",\" & G(False)\nEnd Function\n", "205,2", null },
    new object?[] { "Function G(c)\n  Dim x, y : x = 1\n  If c Then ReDim x(1) : x(0) = 4\n  y = x\n  If IsArray(y) Then y(0) = 9 : G = x(0) & y(0) Else G = y + 0\nEnd Function\nFunction F()\n  F = G(True) & \",\" & G(False)\nEnd Function\n", "49,1", null },
    new object?[] { "Function G(c)\n  Dim x : x = 1\n  If c Then ReDim x(2)\n  On Error Resume Next\n  G = x * 2\n  G = G & \"|\" & Err.Number\nEnd Function\nFunction F()\n  F = G(True) & \",\" & G(False)\nEnd Function\n", "|13,2|0", "|458,2|0" },
    new object?[] { "Function G(c)\n  Dim x : x = 1\n  If c Then ReDim x(2) : x(2) = 6\n  ReDim Preserve x(3)\n  G = UBound(x) & x(2)\nEnd Function\nFunction F()\n  On Error Resume Next\n  F = G(True) & \",\"\n  F = F & G(False)\n  F = F & Err.Number\nEnd Function\n", "36,13", "36,-2147467259" },
    // ReDim Preserve of a variable that holds a scalar, or Empty: error 13, a hypothesis the Windows job's cscript settles.
    new object?[] { "Function F()\n  Dim x : x = 1\n  On Error Resume Next\n  ReDim Preserve x(2)\n  F = Err.Number & \"|\" & VarType(x)\nEnd Function\n", "13|2", "-2147467259|2" },
    new object?[] { "Function F()\n  Dim x\n  On Error Resume Next\n  ReDim Preserve x(2)\n  F = Err.Number & \"|\" & VarType(x)\nEnd Function\n", "13|0", "-2147467259|0" }
  ];

  [TestCaseSource(nameof(_programs))]
  public void AReDimOfAVariable_RunsAsCScriptRunsIt(string program, string cscript, string? wine)
    => Assert.That(Text(Call(Imported(program), "F")), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_programs))]
  [Category("EndToEnd")]
  public void AReDimOfAVariable_IsWhatCScriptPrints(string program, string cscript, string? wine) {
    if (!OperatingSystem.IsWindows() && wine is not null)
      Assert.Ignore($"Wine's VBScript gives {wine} where Microsoft's cscript, the reference, gives {cscript}.");
    var (exit, output) = CScript(program + "WScript.Echo F()\n");
    Assert.That((exit, output), Is.EqualTo((0, cscript)));
  }

  /// <summary>The array read as a scalar, uncaught: error 13 stops the program at its statement.</summary>
  [Test]
  public void TheArrayReadAsAScalar_Uncaught_Throws() {
    var module = Imported("Function F()\n  Dim x : x = 1 : ReDim x(5)\n  F = x + 1\nEnd Function\n");
    Assert.That(() => Call(module, "F"), Throws.InstanceOf<IrException>());
  }

  [Test]
  [Category("EndToEnd")]
  public void TheArrayReadAsAScalar_Uncaught_IsCScriptsRuntimeError13() {
    if (!OperatingSystem.IsWindows())
      Assert.Ignore("Wine's VBScript gives error 458 where Microsoft's cscript, the reference, gives 13.");
    var (_, output) = CScript("Function F()\n  Dim x : x = 1 : ReDim x(5)\n  F = x + 1\nEnd Function\nWScript.Echo \"before\"\nWScript.Echo F()\n");
    Assert.That(output, Does.StartWith("before").And.Match(@"\(3, \d+\) Microsoft VBScript runtime error: Type mismatch"));
  }

  /// <summary>Webs that never meet are two locals of two types, and the report counts both typed.</summary>
  [Test]
  public void TheStaticSplit_IsTwoTypedLocals() {
    var module = Imported("Function F()\n  Dim x : x = 1 : F = x + 1 : ReDim x(5) : x(0) = x(0) & \"\"\n  F = F & UBound(x)\nEnd Function\n");
    var function = module.Functions.Single(each => each.Name == "F");
    var locals = IrTree.Nodes(function.Body).OfType<IrLocalRef>().Select(reference => (reference.Local.Name, reference.Local.Type)).Distinct().ToList();
    Assert.That(locals, Does.Contain(("x", IrType.I16)).And.Contain(("x_1", IrType.Array(IrType.Variant))));
    var places = TypeReport.Places(module, null).Where(place => place.Function == "F" && place.Name is "x" or "x_1").ToList();
    Assert.That(places.Select(place => place.Name).Distinct(), Is.EquivalentTo(new[] { "x", "x_1" }));
    Assert.That(places.Select(place => place.Level), Has.None.EqualTo(TypeLevel.Variant));
  }

  /// <summary>A variable whose name the split would take keeps it: the array is named after the next free number.</summary>
  [Test]
  public void TheSplitName_SkipsANameInUse() {
    var module = Imported("Function F()\n  Dim x, x_1 : x = 1 : x_1 = 2 : ReDim x(1)\n  F = UBound(x) & x_1\nEnd Function\n");
    Assert.That(Text(Call(module, "F")), Is.EqualTo("12"));
    Assert.That(IrTree.Nodes(module.Functions.Single(each => each.Name == "F").Body).OfType<IrLocalRef>().Select(reference => reference.Local.Name), Does.Contain("x_2"));
  }

  /// <summary>
  /// The forms the analysis of the webs leaves to the <c>Variant</c>: a jump, a handler, a variable a
  /// procedure of the module may assign through its parameter, the webs a loop or <c>Exit</c> joins.
  /// </summary>
  [TestCase("Function F()\n  Dim x, i : x = 1\n  For i = 1 To 2\n    If i = 2 Then ReDim x(i)\n  Next\n  F = VarType(x)\nEnd Function\n", "8204")]
  [TestCase("Function F()\n  Dim x, i : x = 1\n  Do\n    ReDim x(1)\n    Exit Do\n  Loop\n  F = VarType(x)\nEnd Function\n", "8204")]
  [TestCase("Function F()\n  Dim x, i : x = 1\n  Do While i < 2\n    i = i + 1\n    If i = 2 Then ReDim x(3)\n  Loop\n  F = VarType(x) & UBound(x)\nEnd Function\n", "82043")]
  [TestCase("Function F()\n  Dim x, i : x = 1\n  Do\n    i = i + 1\n    ReDim x(i)\n  Loop Until i = 2\n  F = UBound(x)\nEnd Function\n", "2")]
  [TestCase("Function F()\n  Dim x, e : x = 1\n  For Each e In Array(1, 2)\n    ReDim x(e)\n    If e = 1 Then Exit For\n  Next\n  F = UBound(x)\nEnd Function\n", "1")]
  [TestCase("Function F()\n  Dim x : x = 1\n  Select Case x\n    Case 1, 2\n      ReDim x(1)\n    Case Else\n      x = 2\n  End Select\n  F = VarType(x)\nEnd Function\n", "8204")]
  public void AWebTheAnalysisJoins_RunsAsCScriptRunsIt(string program, string cscript)
    => Assert.That(Text(Call(Imported(program), "F")), Is.EqualTo(cscript));

  /// <summary>A Variant that may hold an array stays in the locals of its procedure: passed to another, or returned, it is refused.</summary>
  [TestCase("Function H(v)\n  H = 1\nEnd Function\nFunction F(c)\n  Dim x : x = 1\n  If c Then ReDim x(2)\n  F = H(x)\nEnd Function\n")]
  [TestCase("Function F(c)\n  Dim x : x = 1\n  If c Then ReDim x(2)\n  F = x\nEnd Function\n")]
  [TestCase("Sub S(a)\n  a = 3\nEnd Sub\nFunction F()\n  Dim x : ReDim x(1)\n  S x\n  F = VarType(x)\nEnd Function\n")]
  public void AVariantThatMayHoldAnArray_LeavingItsProcedure_IsRefused(string program) {
    var result = VBScriptFrontend.Import("t.vbs", program);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("a Variant that may hold an array"));
  }

  /// <summary>A procedure the analysis does not take - a jump, a handler, a name reached by Execute - keeps its variable whole.</summary>
  [TestCase("Function F()\n  Dim x : x = 1\n  On Error GoTo 0\n  ReDim x(2)\n  F = VarType(x)\nEnd Function\n", "8204")]
  public void AProcedureTheAnalysisLeaves_RunsAsCScriptRunsIt(string program, string cscript)
    => Assert.That(Text(Call(Imported(program), "F")), Is.EqualTo(cscript));

  /// <summary>
  /// The classic frontend, which shares the lowering: <c>Erase</c> of a <c>Variant</c> (VBScript's
  /// frontend takes no <c>Erase</c>), error 13 where it holds no array, a hypothesis as for
  /// <c>ReDim Preserve</c>; and a procedure with a handler, which the analysis of the webs leaves whole.
  /// </summary>
  [TestCase("Public Function G(c As Boolean) As String\n    Dim x\n    x = 1\n    If c Then ReDim x(2)\n    On Error Resume Next\n    Erase x\n    G = Err.Number & \"|\" & VarType(x) & \"|\" & UBound(x)\nEnd Function\n", true, "0|8204|-1")]
  [TestCase("Public Function G(c As Boolean) As String\n    Dim x\n    x = 1\n    If c Then ReDim x(2)\n    On Error Resume Next\n    Erase x\n    G = Err.Number & \"|\" & VarType(x)\nEnd Function\n", false, "13|2")]
  [TestCase("Public Function G(c As Boolean) As Variant\n    Dim x\n    On Error GoTo h\n    x = 1\n    If c Then ReDim x(2)\n    G = UBound(x)\n    Exit Function\nh:\n    G = -Err.Number\nEnd Function\n", true, "2")]
  [TestCase("Public Function G(c As Boolean) As Variant\n    Dim x\n    On Error GoTo h\n    x = 1\n    If c Then ReDim x(2)\n    G = UBound(x)\n    Exit Function\nh:\n    G = -Err.Number\nEnd Function\n", false, "-13")]
  public void TheClassicFrontend_SharesTheVariantThatHoldsAnArray(string program, bool c, string expected) {
    var result = Polypiler.Core.Frontends.VisualBasic.VisualBasicFrontend.Import("t.bas", program);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var value = IrInterpreter.Call(result.Module!, "G", [c]);
    Assert.That(Text(value is IrVariant variant ? variant.Value : value), Is.EqualTo(expected));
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

  /// <summary>
  /// cscript's exit code and its output and errors, one line each, under en-US; ignored where no cscript
  /// runs. A runtime error ends cscript with exit code 0, so the output is what tells it.
  /// </summary>
  private static (int Exit, string Output) CScript(string source) {
    var windows = OperatingSystem.IsWindows();
    var path = Path.Combine(Path.GetTempPath(), $"vbs-redim-{Guid.NewGuid():N}.vbs");
    File.WriteAllText(path, source.Replace("\n", "\r\n", StringComparison.Ordinal));
    try {
      var start = new ProcessStartInfo(windows ? "cscript.exe" : "wine", windows ? $"//Nologo \"{path}\"" : $"cscript //Nologo \"{path}\"") {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false
      };
      if (!windows) {
        start.Environment["WINEDEBUG"] = "-all";
        start.Environment["LC_ALL"] = "en_US.UTF-8";
      }

      Process? process;
      try {
        process = Process.Start(start);
      } catch (System.ComponentModel.Win32Exception) {
        process = null;
      }

      if (process is null)
        Assert.Ignore("No cscript runs on this host.");
      using (process) {
        var output = process!.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        var lines = output.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
          .Where(text => text.Length > 0 && !Regex.IsMatch(text, "pci id|MESA"));
        return (process.ExitCode, string.Join("\n", lines));
      }
    } finally {
      File.Delete(path);
    }
  }

}
