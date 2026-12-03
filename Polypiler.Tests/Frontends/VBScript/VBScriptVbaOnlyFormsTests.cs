using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// The forms only Visual Basic for Applications takes, which VBScript 5.8 rejects (#1725): the frontend
/// reports cscript's compile errors as syntax errors on the same line, and lowers what cscript fails at
/// run time - the <c>ReDim</c> of a fixed array - to the same runtime error at the same statement.
/// cscript is the oracle where it runs.
/// </summary>
[TestFixture]
public sealed class VBScriptVbaOnlyFormsTests {

  /// <summary>The forms cscript stops at compile time: the source, the line and column of the error, and its message.</summary>
  private static readonly object[] _compileErrors = [
    new object[] { "Dim i\nFor i = 1 To 2\nNext i\n", 3, 6, "expected end of statement, found 'i'" },
    new object[] { "Dim x, a\na = Array(1)\nFor Each x In a\nNext x\n", 4, 6, "expected end of statement, found 'x'" },
    new object[] { "Function F()\n  Dim i\n  For i = 1 To 2\n  Next i\nEnd Function\n", 4, 8, "expected end of statement, found 'i'" },
    new object[] { "Const A = 1\nConst B = A\n", 2, 11, "expected literal constant, found 'A'" },
    new object[] { "Sub S()\n  Const A = 1\n  Const B = A\nEnd Sub\n", 3, 13, "expected literal constant, found 'A'" },
    new object[] { "Const C = (A)\n", 1, 12, "expected literal constant, found 'A'" },
    new object[] { "Const C = -(\"x\")\n", 1, 13, "expected literal constant, found '\"x\"'" },
    new object[] { "Const C = -A\n", 1, 12, "expected literal constant, found 'A'" },
    new object[] { "Const C = 1 + 1\n", 1, 13, "expected literal constant, found '+'" },
    new object[] { "Const C = -\"x\"\n", 1, 12, "expected literal constant, found '\"x\"'" },
    new object[] { "Const C = -True\n", 1, 12, "expected literal constant, found 'True'" },
    new object[] { "Const C = 1 & \"x\"\n", 1, 13, "expected literal constant, found '&'" }
  ];

  [TestCaseSource(nameof(_compileErrors))]
  public void ACompileErrorOfCScript_IsASyntaxErrorOnItsLine(string source, int line, int column, string message) {
    var result = VBScriptFrontend.Import("t.vbs", source);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.ToString()), Is.EqualTo(new[] { $"t.vbs({line},{column}): error PLY2600: VBScript syntax error: {message}" }));
  }

  [TestCaseSource(nameof(_compileErrors))]
  [Category("EndToEnd")]
  public void ACompileErrorOfCScript_IsOneOnTheSameLine(string source, int line, int column, string message) {
    var (_, output) = CScript(source);
    Assert.That(output, Does.Match($@"\({line}, \d+\) Microsoft VBScript compilation error"), output);
  }

  /// <summary>The values cscript takes as a constant: a literal, or a number with one sign before it.</summary>
  [TestCase("-1")]
  [TestCase("+1")]
  [TestCase("- 1")]
  [TestCase("1.5")]
  [TestCase("-1.5")]
  [TestCase("&HFF")]
  [TestCase("-&HFF")]
  [TestCase("\"x\"")]
  [TestCase("True")]
  [TestCase("False")]
  [TestCase("Empty")]
  [TestCase("Null")]
  [TestCase("Nothing")]
  [TestCase("(1)")]
  [TestCase("--1")]
  [TestCase("-(1)")]
  [TestCase("(\"x\")")]
  public void ALiteralConstant_IsNoSyntaxError(string value) {
    var result = VBScriptFrontend.Import("t.vbs", $"Const C = {value}\nFunction F()\n  F = TypeName(C) & \"|\" & C\nEnd Function\n");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Code == VBScriptFrontend.SyntaxErrorCode), Is.Empty);
  }

  [TestCase("-1", "Integer|-1")]
  [TestCase("+1", "Integer|1")]
  [TestCase("1.5", "Double|1.5")]
  [TestCase("&HFF", "Integer|255")]
  [TestCase("-&HFF", "Integer|-255")]
  [TestCase("\"x\"", "String|x")]
  [TestCase("True", "Boolean|True")]
  [TestCase("(1)", "Integer|1")]
  [TestCase("--1", "Integer|1")]
  [TestCase("-(1)", "Integer|-1")]
  [TestCase("(-1.5)", "Double|-1.5")]
  [TestCase("(\"x\")", "String|x")]
  [Category("EndToEnd")]
  public void ALiteralConstant_IsWhatCScriptMakesOfIt(string value, string cscript) {
    var source = $"Const C = {value}\nFunction F()\n  F = TypeName(C) & \"|\" & C\nEnd Function\n";
    Assert.That(Text(Call(Imported(source), "F")), Is.EqualTo(cscript));
    // Microsoft's cscript, the reference, takes parentheses and repeated signs; Wine's VBScript does not.
    if (!OperatingSystem.IsWindows() && (value.StartsWith('(') || value.StartsWith("--", StringComparison.Ordinal) || value.StartsWith("-(", StringComparison.Ordinal)))
      Assert.Ignore("Wine's VBScript refuses a constant in parentheses or with a second sign, which Microsoft's cscript takes.");
    var (exit, output) = CScript(source + "WScript.Echo F()\n");
    Assert.That((exit, output), Is.EqualTo((0, cscript)));
  }

  /// <summary>A loop closed by <c>Next</c> alone, the form VBScript takes, after which the statement may go on.</summary>
  [Test]
  public void NextWithoutItsCounter_IsTaken() {
    var module = Imported("Function F()\n  Dim i, s\n  For i = 1 To 3 : s = s & i : Next : s = s & \"!\"\n  F = s\nEnd Function\n");
    Assert.That(Text(Call(module, "F")), Is.EqualTo("123!"));
  }

  /// <summary>Programs that resize a fixed array: the function, and what cscript returns for it.</summary>
  private static readonly object[] _fixedArrays = [
    new object[] { "Function F()\n  Dim arr(2)\n  On Error Resume Next\n  ReDim arr(4)\n  F = Err.Number & \"|\" & Err.Description & \"|\" & UBound(arr)\nEnd Function\n", "10|This array is fixed or temporarily locked|2" },
    new object[] { "Function F()\n  Dim arr(2)\n  On Error Resume Next\n  ReDim Preserve arr(4)\n  F = Err.Number & \"|\" & UBound(arr)\nEnd Function\n", "10|2" },
    new object[] { "Function F()\n  Dim a(), arr(2)\n  On Error Resume Next\n  ReDim a(3), arr(4)\n  F = Err.Number & \"|\" & UBound(a) & \"|\" & UBound(arr)\nEnd Function\n", "10|3|2" },
    new object[] { "Dim g(2)\nFunction F()\n  On Error Resume Next\n  ReDim g(4)\n  F = Err.Number & \"|\" & UBound(g)\nEnd Function\n", "10|2" },
    new object[] { "Dim g(2)\nFunction F()\n  Dim g()\n  ReDim g(4)\n  F = UBound(g)\nEnd Function\n", "4" },
    new object[] { "Function F()\n  Dim arr(2), s\n  s = \"a\"\n  On Error Resume Next\n  If s = \"a\" Then\n    ReDim arr(4)\n    s = s & \"b\"\n  End If\n  F = s & \"|\" & Err.Number\nEnd Function\n", "ab|10" },
    new object[] { "Function F()\n  Dim arr()\n  ReDim arr(4)\n  ReDim Preserve arr(5)\n  F = UBound(arr)\nEnd Function\n", "5" }
  ];

  [TestCaseSource(nameof(_fixedArrays))]
  public void TheReDimOfAFixedArray_RaisesError10WhereItRuns(string source, string cscript)
    => Assert.That(Text(Call(Imported(source), "F")), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_fixedArrays))]
  [Category("EndToEnd")]
  public void TheReDimOfAFixedArray_IsWhatCScriptDoes(string source, string cscript) {
    var (exit, output) = CScript(source + "WScript.Echo F()\n");
    Assert.That((exit, output), Is.EqualTo((0, cscript)));
  }

  /// <summary>Uncaught, the error stops the program at the <c>ReDim</c>, after what ran before it.</summary>
  [TestCase("ReDim arr(4)")]
  [TestCase("ReDim Preserve arr(4)")]
  public void AnUncaughtReDimOfAFixedArray_Throws(string redim) {
    var module = Imported($"Function F()\n  Dim arr(2)\n  {redim}\n  F = 1\nEnd Function\n");
    Assert.That(() => Call(module, "F"), Throws.InstanceOf<IrException>().With.Message.Contains("This array is fixed or temporarily locked"));
  }

  [Test]
  [Category("EndToEnd")]
  public void AnUncaughtReDimOfAFixedArray_IsCScriptsRuntimeError10() {
    var (_, output) = CScript("WScript.Echo \"before\"\nDim arr(2)\nReDim arr(4)\nWScript.Echo \"after\"\n");
    Assert.That(output, Does.StartWith("before").And.Match(@"\(3, \d+\) Microsoft VBScript runtime error: This array is fixed or temporarily locked"));
  }

  /// <summary>A field of a class that its <c>Dim</c> fixed is fixed in the class's methods; a local of the same name hides it.</summary>
  [Test]
  public void TheFixedFieldOfAClass_RaisesError10InItsMethods() {
    var module = Imported("""
      Class C
        Dim arr(2)
        Function Grow()
          On Error Resume Next
          ReDim arr(4)
          Grow = Err.Number
        End Function
        Function Local()
          Dim arr()
          ReDim arr(4)
          Local = UBound(arr)
        End Function
      End Class
      Function F()
        Dim c
        Set c = New C
        F = c.Grow() & "|" & c.Local()
      End Function

      """);
    Assert.That(Text(Call(module, "F")), Is.EqualTo("10|4"));
  }

  /// <summary>A signed constant in a program with a class, which VBScript's own lowering takes: the sign is the number's.</summary>
  [TestCase("+7", 7)]
  [TestCase("-7", -7)]
  public void ASignedConstant_BesideAClass_IsItsNumber(string value, int expected) {
    var module = Imported($"Const C = {value}\nClass K\n  Dim f\nEnd Class\nFunction F()\n  F = C\nEnd Function\n");
    Assert.That(Convert.ToInt32(Call(module, "F"), System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(expected));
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
    var path = Path.Combine(Path.GetTempPath(), $"vbs-forms-{Guid.NewGuid():N}.vbs");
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
