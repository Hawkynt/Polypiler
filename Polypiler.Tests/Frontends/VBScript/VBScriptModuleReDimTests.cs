using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// The <c>ReDim</c> of a dynamic array of the script's module (#1768), at the top of the script, in a
/// procedure or in a method of a class. The array is a field of an object of the module's own, which the
/// module makes on its first use, so each <c>ReDim</c> gives the field a new array. Microsoft's cscript is
/// the reference, and Wine's agrees on every row.
/// </summary>
[TestFixture]
public sealed class VBScriptModuleReDimTests {

  /// <summary>Scripts that leave their result in <c>r</c>, and the text cscript writes of it.</summary>
  private static readonly object[] _scripts = [
    new object[] { "Dim y(), r\nReDim y(5)\ny(0) = 7\nr = UBound(y) & y(0)\n", "57" },
    new object[] { "Dim y(), r\nReDim y(2)\ny(1) = 3\nReDim Preserve y(4)\nr = UBound(y) & y(1) & IsEmpty(y(4))\n", "43True" },
    new object[] { "Dim y(), r\nSub Grow(n)\n  ReDim Preserve y(n)\n  y(n) = n\nEnd Sub\nReDim y(0)\ny(0) = 4\nGrow 2\nr = UBound(y) & y(0) & y(2)\n", "242" },
    new object[] { "Option Explicit\nDim y(), r\nFunction Total()\n  Dim i, t\n  t = 0\n  For i = 0 To UBound(y)\n    t = t + y(i)\n  Next\n  Total = t\nEnd Function\nReDim y(2)\ny(0) = 1 : y(1) = 2 : y(2) = 3\nr = Total()\n", "6" },
    new object[] { "Dim y(), r\nReDim y(-1)\nr = UBound(y)\nReDim y(0)\nr = r & \",\" & UBound(y)\nReDim Preserve y(-1)\nr = r & \",\" & UBound(y)\n", "-1,0,-1" },
    new object[] { "Dim y(), r\nClass C\n  Sub Grow()\n    ReDim y(3)\n    y(3) = \"c\"\n  End Sub\nEnd Class\nDim o\nSet o = New C\no.Grow\nr = UBound(y) & y(3)\n", "3c" },
    new object[] { "Dim y(), r\nReDim y(2)\ny(0) = 1 : y(1) = 2 : y(2) = 3\nDim v\nr = 0\nFor Each v In y\n  r = r + v\nNext\n", "6" },
    new object[] { "Dim y(), z(1), r\nz(0) = 5\nReDim y(1)\ny(1) = z(0)\nr = y(1) + z(0)\n", "10" },
    new object[] { "Dim y(), r\nSub T\n  Dim y()\n  ReDim y(1)\nEnd Sub\nT\nReDim y(4)\nr = UBound(y)\n", "4" }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void AModuleArrayReDimmed_ComputesWhatCScriptPrints(string script, string cscript)
    => Assert.That(Run(script), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void AModuleArrayReDimmed_IsWhatCScriptPrints(string script, string cscript)
    => Assert.That(CScript(script + "WScript.Echo r\n"), Is.EqualTo((0, cscript)));

  /// <summary>The <c>ReDim</c> of a fixed array of the module stays runtime error 10 (#1725).</summary>
  [Test]
  public void AFixedModuleArray_ReDimmed_IsStillError10()
    => Assert.That(Run("Dim y(2), r\nOn Error Resume Next\nReDim y(4)\nr = Err.Number & UBound(y)\n"), Is.EqualTo("102"));

  /// <summary>A module array passed by reference is refused by name: the parameter's copy would not reach the field.</summary>
  [Test]
  public void AReplacedModuleArray_PassedByReference_IsRefused() {
    var result = VBScriptFrontend.Import("t.vbs", "Dim y()\nSub S(a)\n  a = 1\nEnd Sub\nReDim y(1)\nS y\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("the module-level array 'y' passed by reference"));
  }

  /// <summary>An element of a replaced module array passed by reference to a procedure that resizes the array itself is refused, as for any variable of the module.</summary>
  [Test]
  public void AnElementOfAReplacedModuleArray_PassedToAProcedureReachingIt_IsRefused() {
    var result = VBScriptFrontend.Import("t.vbs", "Dim y()\nSub S(a)\n  ReDim y(3)\n  a = 1\nEnd Sub\nReDim y(1)\nS y(0)\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("the module-level variable 'y' passed by reference to 'S', which reaches it itself"));
  }

  /// <summary>An element of a replaced module array passed by reference to a procedure that does not reach the array is written back.</summary>
  [Test]
  public void AnElementOfAReplacedModuleArray_PassedByReference_IsWrittenBack()
    => Assert.That(Run("Dim y(), r\nSub S(a)\n  a = a + 1\nEnd Sub\nReDim y(1)\ny(0) = 4\nS y(0)\nr = y(0)\n"), Is.EqualTo("5"));

  /// <summary>A module array no statement replaces stays a global of the IR, with no object of the module.</summary>
  [Test]
  public void AModuleArrayNotReplaced_StaysAGlobal() {
    var module = Imported("Dim y(2)\ny(0) = 1\n");
    Assert.That((module.Initializer, module.Globals.Select(global => global.Name)), Is.EqualTo(((string?)null, new[] { "gy" })));
  }

  /// <summary>The class of the module's object takes a name no class of the script has.</summary>
  [Test]
  public void TheModulesClass_TakesAFreeName() {
    const string script = "Class PlyModuleState\nEnd Class\nDim y(), r\nReDim y(1)\ny(1) = 2\nr = y(1)\n";
    Assert.That(Imported(script).Types.Select(type => type.Name), Does.Contain("PlyModuleState2"));
    Assert.That(Run(script), Is.EqualTo("2"));
  }

  /// <summary>The global of the module's object starts as <c>null</c> in C# and JavaScript, as an object global of the IR does, until its first use makes it.</summary>
  [Test]
  public void TheModulesObject_StartsAsNull_InCSharpAndJavaScript() {
    var module = Imported("Dim y(), r\nReDim y(1)\nr = UBound(y)\n");
    Assert.That(CSharpEmitter.Emit(CSharpEmitter.Legalize(module, () => PrecomputedImplementations.Module, CSharpProfile.Default, FloatMode.Accurate))[0].Content, Does.Contain(" PlyModuleState gPlyModuleState = null;"));
    Assert.That(JavaScriptEmitter.Emit(JavaScriptEmitter.Legalize(module, () => PrecomputedImplementations.Module, JavaScriptProfile.Default, FloatMode.Accurate), JavaScriptProfile.Default)[0].Content, Does.Contain("let gPlyModuleState = null;"));
  }

  /// <summary>Classic Visual Basic keeps refusing the <c>ReDim</c> of a module array.</summary>
  [Test]
  public void TheClassicFrontend_StillRefusesIt() {
    var result = VisualBasicFrontend.Import("m.bas", "Attribute VB_Name = \"M\"\nDim y() As Long\nPublic Function F() As Long\n  ReDim y(5)\n  F = UBound(y)\nEnd Function\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("ReDim of the module-level array 'y'"));
  }

  private static IrModule Imported(string script) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    return result.Module!;
  }

  /// <summary>The text of <c>r</c> once the script ran in the interpreter.</summary>
  private static string Run(string script) {
    var instance = IrInterpreter.Instantiate(Imported(script + "Function PlyResult()\n  PlyResult = CStr(r)\nEnd Function\n"));
    instance.Call("Main");
    return Convert.ToString(((IrVariant)instance.Call("PlyResult")!).Value, System.Globalization.CultureInfo.InvariantCulture)!;
  }

  /// <summary>cscript's exit code and its output, one line each, under en-US; ignored where no cscript runs.</summary>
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
        var lines = output.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n')
          .Where(text => !Regex.IsMatch(text, "pci id|MESA"));
        return (process.ExitCode, string.Join("\n", lines));
      }
    } finally {
      File.Delete(path);
    }
  }

}
