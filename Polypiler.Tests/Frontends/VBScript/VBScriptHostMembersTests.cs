using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;
using Polypiler.Backends.Testing;
using Polypiler.Cli;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// The members of <c>WScript</c> a command-line script uses beyond <c>Echo</c> (#1842): its
/// arguments, its exit, its output streams. Microsoft's cscript is the reference. Wine's cscript has
/// no streams and no <c>For Each</c> over the arguments, and raises 5 for an index outside them; those
/// rows run under cscript on Windows alone.
/// </summary>
[TestFixture]
public sealed class VBScriptHostMembersTests {

  private const string Greet = "If WScript.Arguments.Count < 1 Then\n  WScript.StdErr.WriteLine \"usage: greet name\"\n  WScript.Quit 2\nEnd If\nWScript.StdOut.Write \"Hello, \"\nWScript.StdOut.WriteLine WScript.Arguments(0)\n";

  /// <summary>The script, its arguments, what it writes to standard output and error, its exit status, and whether Wine's cscript lacks what it uses.</summary>
  private static readonly object[] _scripts = [
    new object[] { Greet, new[] { "Ann" }, "Hello, Ann\r\n", "", 0, true },
    new object[] { Greet, Array.Empty<string>(), "", "usage: greet name\r\n", 2, true },
    // The arguments.
    new object[] { "WScript.Echo WScript.Arguments.Count & WScript.Arguments.Length & WScript.Arguments(0) & WScript.Arguments.Item(1)\n", new[] { "p", "q" }, "22pq\n", "", 0, false },
    new object[] { "WScript.Echo WScript.Arguments.Count & \"|\" & WScript.Arguments.length\n", Array.Empty<string>(), "0|0\n", "", 0, false },
    new object[] { "Sub S\n  Dim i\n  For i = 0 To WScript.Arguments.Count - 1 : WScript.Echo i & WScript.Arguments(i) : Next\nEnd Sub\nS\n", new[] { "a b", "c" }, "0a b\n1c\n", "", 0, false },
    new object[] { "Dim a, s\nFor Each a In WScript.Arguments : s = s & \"[\" & a & \"]\" : Next\nWScript.Echo s & \"!\"\n", new[] { "p", "q" }, "[p][q]!\n", "", 0, true },
    new object[] { "Dim a, s\nFor Each a In WScript.Arguments : s = s & a : Next\nWScript.Echo s & \"!\"\n", Array.Empty<string>(), "!\n", "", 0, true },
    new object[] { "On Error Resume Next\nDim a, s\nFor Each a In WScript.Arguments : s = s & a : Next\nWScript.Echo s\n", new[] { "p", "q" }, "pq\n", "", 0, true },
    new object[] { "On Error Resume Next\nDim x\nx = WScript.Arguments(2)\nWScript.Echo Err.Number\nErr.Clear\nx = WScript.Arguments(-1)\nWScript.Echo Err.Number\n", new[] { "p", "q" }, "9\n9\n", "", 0, true },
    new object[] { "WScript.Echo WScript.Arguments(\"1\") & WScript.Arguments(0.6)\n", new[] { "p", "q" }, "qq\n", "", 0, false },
    // The exit.
    new object[] { "WScript.Echo \"a\"\nWScript.Quit 3\nWScript.Echo \"b\"\n", Array.Empty<string>(), "a\n", "", 3, false },
    new object[] { "Sub S\n  WScript.Quit\nEnd Sub\nS\nWScript.Echo \"b\"\n", Array.Empty<string>(), "", "", 0, false },
    new object[] { "WScript.Quit 255\n", Array.Empty<string>(), "", "", 255, false },
    new object[] { "WScript.Quit 0\n", Array.Empty<string>(), "", "", 0, false },
    new object[] { "On Error Resume Next\nWScript.Quit \"x\"\nWScript.Echo Err.Number\n", Array.Empty<string>(), "13\n", "", 0, false },
    // The output streams.
    new object[] { "WScript.StdOut.Write \"x\"\nWScript.StdOut.WriteLine \"y\"\nWScript.StdOut.WriteBlankLines 2\nWScript.StdOut.WriteLine\nWScript.StdErr.Write \"e\"\n", Array.Empty<string>(), "xy\r\n\r\n\r\n\r\n", "e", 0, true },
    new object[] { "WScript.StdOut.Write 1.5\nWScript.StdOut.Write True\nWScript.StdOut.WriteBlankLines 0\nWScript.StdOut.Write Empty\nWScript.StdErr.WriteLine 7\n", Array.Empty<string>(), "1.5True", "7\r\n", 0, true },
    new object[] { "On Error Resume Next\nWScript.StdOut.Write Null\nWScript.Echo Err.Number\n", Array.Empty<string>(), "13\n", "", 0, true },
    new object[] { "On Error Resume Next\nDim v\nv = Null\nWScript.StdErr.WriteLine v\nWScript.Echo Err.Number\nErr.Clear\nv = 2\nWScript.StdErr.WriteLine v\nWScript.Echo Err.Number\n", Array.Empty<string>(), "13\n0\n", "2\r\n", 0, true },
    new object[] { "WScript.StdOut.Write \"a\"\nWScript.Echo \"b\"\nWScript.StdOut.WriteLine \"c\"\n", Array.Empty<string>(), "ab\nc\r\n", "", 0, true }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_DoesWhatCScriptDoes_InTheInterpreter(string script, string[] arguments, string output, string error, int status, bool windowsOnly)
    => Assert.That(Interpret(script, arguments), Is.EqualTo((output, error, status)));

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_DoesWhatCScriptDoes(string script, string[] arguments, string output, string error, int status, bool windowsOnly) {
    if (!OperatingSystem.IsWindows() && windowsOnly)
      Assert.Ignore("Wine's cscript has no streams and no For Each over the arguments, and raises 5 for an index outside them.");
    Assert.That(CScript(script, arguments), Is.EqualTo((Lines(output), Lines(error), status)));
  }

  /// <summary>The host's other members, and its object as a value, are refused by name.</summary>
  [TestCase("WScript.Sleep 100\n", "WScript.Sleep, a member of the host other than Echo and Quit")]
  [TestCase("Dim n\nn = WScript.ScriptName\n", "WScript.ScriptName as a value")]
  [TestCase("Dim a\nSet a = WScript.Arguments\n", "WScript.Arguments as a value")]
  [TestCase("Dim n\nn = WScript.Arguments.Named\n", "WScript.Arguments.Named, a member of the host's arguments")]
  [TestCase("Dim n\nn = WScript.Arguments()\n", "an argument of the script taken without exactly one index")]
  [TestCase("WScript.StdOut.Close\n", "WScript.StdOut.Close, a member of the host's streams")]
  [TestCase("WScript.StdOut.Write\n", "WScript.StdOut.Write with 0 arguments")]
  [TestCase("WScript.StdErr.WriteLine 1, 2\n", "WScript.StdErr.WriteLine with 2 arguments")]
  [TestCase("WScript.StdOut.WriteBlankLines\n", "WScript.StdOut.WriteBlankLines with 0 arguments")]
  [TestCase("WScript.StdIn.Skip 1\n", "WScript.StdIn.Skip, a member of the host the frontend does not take")]
  [TestCase("WScript.Arguments.ShowUsage\n", "WScript.Arguments.ShowUsage, a member of the host the frontend does not take")]
  [TestCase("WScript.Quit 1, 2\n", "WScript.Quit with more than one argument")]
  public void TheHostsOtherMembers_AreRefusedByName(string script, string message) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message));
  }

  /// <summary>The backends that have the host operations take the script whole.</summary>
  [Test]
  public void TheGreeting_TranslatesToCSharpAndJavaScript() {
    var result = VBScriptFrontend.Import("t.vbs", Greet);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(Polypiler.Core.Backends.CSharp.CSharpEmitter.Check(result.Module!), Is.Empty);
    var profile = Polypiler.Core.Backends.JavaScript.JavaScriptProfile.Default;
    var legalized = Polypiler.Core.Backends.JavaScript.JavaScriptEmitter.Legalize(result.Module!, () => PrecomputedImplementations.Module, profile, FloatMode.Accurate);
    Assert.That(Polypiler.Core.Backends.JavaScript.JavaScriptEmitter.Check(legalized, profile), Is.Empty);
  }

  /// <summary>A variable of the name hides the host, its members too.</summary>
  [Test]
  public void AVariableNamedWScript_HidesTheHostsMembers() {
    var result = VBScriptFrontend.Import("t.vbs", "Class C\n  Public StdOut\nEnd Class\nDim WScript\nSet WScript = New C\nWScript.StdOut = 4\nEcho WScript.StdOut\nSub Echo(x)\nEnd Sub\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
  }

  /// <summary>What the script writes to standard output and error and its exit status, run in the interpreter against a fixed host.</summary>
  private static (string Output, string Error, int Status) Interpret(string script, string[] arguments) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var host = new FixedHost(arguments, new Dictionary<string, string>());
    var status = 0;
    try {
      IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main");
    } catch (IrExitException exit) {
      status = exit.Status;
    }

    return (host.Output, host.Error, status);
  }

  private static string Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

  /// <summary>What cscript writes to standard output and error, one line end each, and its exit status; ignored where no cscript runs.</summary>
  private static (string Output, string Error, int Status) CScript(string script, string[] arguments) {
    var path = Path.Combine(Path.GetTempPath(), $"vbs-host-members-{Guid.NewGuid():N}.vbs");
    File.WriteAllText(path, script.Replace("\n", "\r\n", StringComparison.Ordinal));
    try {
      var start = CScriptHost.StartInfo(path);
      foreach (var argument in arguments)
        start.Arguments += " \"" + argument + "\"";
      CScriptRun run;
      try {
        using var process = Process.Start(start)!;
        run = CScriptHost.Finish(process, CScriptHost.DefaultTimeout);
      } catch (System.ComponentModel.Win32Exception) {
        Assert.Ignore("No cscript runs on this host.");
        throw;
      }

      Assert.That(run.TimedOut, Is.False, () => CScriptHost.TimeoutMessage(run, script));
      var error = string.Join("\n", Lines(run.Stderr).Split('\n').Where(line => !line.Contains("pci id", StringComparison.Ordinal) && !line.Contains("MESA", StringComparison.Ordinal)));
      return (Lines(run.Stdout), error, run.ExitCode);
    } finally {
      File.Delete(path);
    }
  }

}
