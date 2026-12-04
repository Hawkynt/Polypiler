using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// The host's object <c>WScript</c> (#1769): <c>WScript.Echo</c> in a procedure as at the top of the
/// script, with <c>Option Explicit</c> or without, writes what cscript writes. Microsoft's cscript is the
/// reference; Wine's agrees on every row.
/// </summary>
[TestFixture]
public sealed class VBScriptHostTests {

  /// <summary>Scripts and the lines cscript writes for them.</summary>
  private static readonly object[] _scripts = [
    new object[] { "Sub S\n  WScript.Echo \"x\"\nEnd Sub\nS\n", "x" },
    new object[] { "Function F()\n  WScript.Echo \"x\"\n  F = 1\nEnd Function\nDim r\nr = F()\n", "x" },
    new object[] { "Option Explicit\nSub S\n  WScript.Echo \"x\"\nEnd Sub\nS\n", "x" },
    new object[] { "WScript.Echo \"top\"\n", "top" },
    new object[] { "Call WScript.Echo(\"a\", \"b\")\nWScript.Echo\nWScript.Echo (1)\n", "a b\n\n1" },
    new object[] { "Function F(n)\n  F = n * 2\nEnd Function\nSub S\n  WScript.Echo \"x\", 1.5, True, F(3), Null, Empty, CBool(F(0))\nEnd Sub\nS\n", "x 1.5 -1 6 null  0" },
    new object[] { "Function F(n)\n  If n > 0 Then F = n > 1 Else F = Null\nEnd Function\nWScript.Echo F(2), F(1), F(0), CCur(2.5)\n", "-1 0 null 2.5" },
    new object[] { "Sub S(WScript)\n  WScript = 1\nEnd Sub\nSub T\n  Dim WScript : WScript = 2\nEnd Sub\nS 0 : T\nWScript.Echo \"z\"\n", "z" }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void WScriptEcho_WritesWhatCScriptWrites(string script, string cscript)
    => Assert.That(Run(script), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void WScriptEcho_IsWhatCScriptPrints(string script, string cscript) {
    var (exit, output) = CScript(script);
    Assert.That((exit, output), Is.EqualTo((0, cscript)));
  }

  /// <summary>An undeclared name that is no host object keeps the diagnostic of <c>Option Explicit</c>.</summary>
  [Test]
  public void AnUndeclaredName_UnderOptionExplicit_IsStillReported() {
    var result = VBScriptFrontend.Import("t.vbs", "Option Explicit\nSub S\n  q = 1\nEnd Sub\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("'q' is no variable"));
  }

  /// <summary>The host's other members, and the object as a value, are refused by name.</summary>
  [TestCase("WScript.Quit 1\n", "WScript.Quit, a member of the host other than Echo")]
  [TestCase("Dim n\nn = WScript.ScriptName\n", "WScript as a value")]
  public void TheHostsOtherMembers_AreRefused(string script, string message) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message));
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
  private static (int Exit, string Output) CScript(string source) {
    var windows = OperatingSystem.IsWindows();
    var path = Path.Combine(Path.GetTempPath(), $"vbs-host-{Guid.NewGuid():N}.vbs");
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
