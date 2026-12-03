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
/// The forms #1735 still refused (#1745), each run as cscript runs it: the blocks under
/// <c>On Error Resume Next</c>. Every probe is checked in the interpreter and against cscript, Microsoft's
/// on Windows, the reference, and Wine's elsewhere, where a third column gives Wine's value if it differs.
/// </summary>
[TestFixture]
public sealed class VBScriptRefusedFormsTests {

  /// <summary>A block under <c>On Error Resume Next</c>: the statements of <c>F</c>, which returns <c>s</c> and <c>Err.Number</c>.</summary>
  private static readonly object?[] _resumed = [
    new object?[] { "For i = 1 To 1/z : s = s & \"b\" & i : Next : s = s & \"a\"", "a|11", "ba|92" },
    new object?[] { "For i = 1/z To 3 : s = s & \"b\" & i : Next : s = s & \"a\"", "a|11", "ba|92" },
    new object?[] { "For i = 1 To \"abc\" : s = s & \"b\" & i : Next : s = s & \"a\"", "a|13", "ba|92" },
    new object?[] { "For Each i In 5 : s = s & \"b\" : Next : s = s & \"a\"", "a|451", "ba|451" },
    new object?[] { "For i = 1 To 3 : s = s & i : If i = 2 Then : x = 1/z : s = s & \"e\" : End If : Next : s = s & \"a\"", "12e3a|11", null },
    new object?[] { "For Each i In Array(1, 2) : s = s & i & (1/z) & \"x\" : Next : s = s & \"a\"", "a|11", null },
    new object?[] { "For Each i In Array(1, 2) : s = s & i : Next", "12|0", null },
    new object?[] { "For i = 1 To 2 : For Each x In Array(1/z, 3) : s = s & x : Next : s = s & i : Next", "12|11", "12|451" },
    new object?[] { "For i = 1 To 3 : s = s & i : If i = 2 Then Exit For\n Next : s = s & \"a\"", "12a|0", null },
    new object?[] { "Do While 1/z : s = s & \"b\" : Exit Do : Loop : s = s & \"a\"", "ba|11", null },
    new object?[] { "Do : s = s & \"b\" : Loop Until 1/z : s = s & \"a\"", "ba|11", null },
    new object?[] { "i = 0 : Do Until i = 3 : i = i + 1 : s = s & i : x = 1/z : Loop", "123|11", null },
    new object?[] { "Do : i = i + 1 : s = s & i : If i = 2 Then Exit Do\n Loop", "12|0", null },
    new object?[] { "Select Case 1/z : Case 1 : s = s & \"c1\" : Case Else : s = s & \"ce\" : End Select : s = s & \"a\"", "a|11", null },
    new object?[] { "Select Case 2 : Case 1 : s = \"1\" : Case 2 : s = s & \"2\" : x = 1/z : s = s & \"!\" : End Select", "2!|11", null },
    new object?[] { "If z = 1 Then : s = \"t\" : ElseIf 1/z Then : s = s & \"ei\" : Else : s = s & \"e\" : End If : s = s & \"a\"", "eia|11", null },
    new object?[] { "If z = 1 Then : s = \"t\" : ElseIf z = 2 Then : s = \"u\" : Else : s = s & \"e\" : x = 1/z : End If", "e|11", null }
  ];

  private static string Resumed(string body)
    => "Function F()\n  On Error Resume Next\n  Dim i, s, z, x\n  z = 0\n  " + body.Replace(" : ", "\n  ", StringComparison.Ordinal) + "\n  F = s & \"|\" & Err.Number\nEnd Function\n";

  [TestCaseSource(nameof(_resumed))]
  public void ABlockUnderResumeNext_IsWhatCScriptMakesOfIt(string body, string cscript, string? wine)
    => Assert.That(Text(Call(Imported(Resumed(body)), "F")), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_resumed))]
  [Category("EndToEnd")]
  public void ABlockUnderResumeNext_IsWhatCScriptPrints(string body, string cscript, string? wine) => Compared(Resumed(body), cscript, wine);

  /// <summary>Compares the translation's value, already checked, with what cscript prints; a value only Wine differs on is compared on Windows.</summary>
  private static void Compared(string program, string cscript, string? wine) {
    if (!OperatingSystem.IsWindows() && wine is not null)
      Assert.Ignore($"Wine's VBScript gives {wine} where Microsoft's cscript, the reference, gives {cscript}.");
    var (exit, output) = CScript(program + "WScript.Echo F()\n");
    Assert.That((exit, output), Is.EqualTo((0, cscript)));
  }

  private static IrModule Imported(string source) {
    var result = VBScriptFrontend.Import("t.vbs", source);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    return result.Module!;
  }

  private static object? Call(IrModule module, string function, params object[] arguments) {
    var result = IrInterpreter.Call(module, function, arguments);
    return result is IrVariant variant ? variant.Value : result;
  }

  private static string Text(object? value) => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";

  /// <summary>cscript's exit code and its output, one line each, under en-US; ignored where no cscript runs.</summary>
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
