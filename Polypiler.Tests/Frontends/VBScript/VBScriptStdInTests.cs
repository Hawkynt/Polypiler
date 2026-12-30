using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// <c>WScript.StdIn</c> on the IR's standard input (#1844): <c>ReadLine</c>, <c>ReadAll</c> and
/// <c>AtEndOfStream</c>, a read at the end raising 62. Microsoft's cscript is the reference; Wine's
/// cscript has no <c>StdIn</c> (445), so the cscript rows run on Windows alone. The interpreter runs
/// every row against a fixed host, and the translations to C# and to node run the filter.
/// </summary>
[TestFixture]
public sealed class VBScriptStdInTests {

  private const string Filter = "Dim n\nDo Until WScript.StdIn.AtEndOfStream\n  n = n + 1\n  WScript.StdOut.WriteLine n & \": \" & WScript.StdIn.ReadLine\nLoop\n";

  private const string AtEnd = "On Error Resume Next\nDim x\nx = WScript.StdIn.ReadLine\nWScript.Echo Err.Number\nErr.Clear\nx = WScript.StdIn.ReadAll\nWScript.Echo Err.Number\n";

  /// <summary>The script, its standard input, and what it writes to standard output.</summary>
  private static readonly object[] _scripts = [
    // The filter, over each kind of line end, an empty line and a last line without one.
    new object[] { Filter, "a\r\nb\r\nc\r\n", "1: a\r\n2: b\r\n3: c\r\n" },
    new object[] { Filter, "a\nb\nc\n", "1: a\r\n2: b\r\n3: c\r\n" },
    new object[] { Filter, "a\r\n\r\nc", "1: a\r\n2: \r\n3: c\r\n" },
    new object[] { Filter, "", "" },
    new object[] { Filter, "only", "1: only\r\n" },
    // The end of the input.
    new object[] { AtEnd, "", "62\n62\n" },
    new object[] { "Dim x\nx = WScript.StdIn.ReadAll\nOn Error Resume Next\nx = WScript.StdIn.ReadLine\nWScript.Echo Err.Number & WScript.StdIn.AtEndOfStream\n", "a\nb\n", "62True\n" },
    // ReadAll gives the rest with its line ends, also after a line read and after a look ahead.
    new object[] { "WScript.StdOut.Write \"[\" & WScript.StdIn.ReadAll & \"]\"\n", "a\r\nb\r\nc\r\n", "[a\r\nb\r\nc\r\n]" },
    new object[] { "Dim l\nl = WScript.StdIn.ReadLine\nWScript.StdOut.Write \"[\" & l & \"|\" & WScript.StdIn.ReadAll & \"]\"\n", "a\nb\n", "[a|b\n]" },
    new object[] { "Dim e\ne = WScript.StdIn.AtEndOfStream\nWScript.StdOut.Write e & \"[\" & WScript.StdIn.ReadAll & \"]\" & WScript.StdIn.AtEndOfStream\n", "a\nb", "False[a\nb]True" },
    // A line looked at stays the next line; a read as a statement takes one and keeps nothing.
    new object[] { "Dim e\ne = WScript.StdIn.AtEndOfStream\ne = WScript.StdIn.AtEndOfStream\nWScript.Echo WScript.StdIn.ReadLine() & WScript.StdIn.ReadLine\n", "a\nb\n", "ab\n" },
    new object[] { "WScript.StdIn.ReadLine\nWScript.Echo WScript.StdIn.ReadLine\n", "a\nb\n", "b\n" },
    new object[] { "WScript.StdIn.ReadAll\nWScript.Echo WScript.StdIn.AtEndOfStream\n", "a\nb\n", "-1\n" },
    new object[] { "Sub S\n  WScript.Echo \"<\" & WScript.StdIn.ReadLine & \">\"\nEnd Sub\nS\nS\n", "\nx\n", "<>\n<x>\n" }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_DoesWhatCScriptDoes_InTheInterpreter(string script, string input, string output)
    => Assert.That(Interpret(script, input), Is.EqualTo(output));

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_DoesWhatCScriptDoes(string script, string input, string output) {
    if (!OperatingSystem.IsWindows())
      Assert.Ignore("Wine's cscript has no StdIn.");
    Assert.That(CScript(script, input), Is.EqualTo(Lines(output)));
  }

  /// <summary>The filter's translations to C# and to node write what the interpreter writes.</summary>
  [TestCase("a\r\nb\r\nc\r\n")]
  [TestCase("a\nb\n\nd")]
  [TestCase("")]
  [Category("EndToEnd")]
  public void TheFilter_TranslatedToCSharp_DoesWhatTheInterpreterDoes(string input)
    => Assert.That(RunCSharp(Module(Filter), input), Is.EqualTo(Interpret(Filter, input)));

  [TestCase("a\r\nb\r\nc\r\n")]
  [TestCase("a\nb\n\nd")]
  [TestCase("")]
  [Category("EndToEnd")]
  public void TheFilter_TranslatedToJavaScript_DoesWhatTheInterpreterDoes(string input)
    => Assert.That(RunNode(Module(Filter), input), Is.EqualTo(Interpret(Filter, input)));

  [Test]
  [Category("EndToEnd")]
  public void TheEndOfTheInput_TranslatedToCSharpAndJavaScript_Raises62() {
    Assert.That(Lines(RunCSharp(Module(AtEnd), "")), Is.EqualTo("62\n62\n"));
    // A module of node writes through the host's streams: WScript.Echo is console output it does not have.
    Assert.That(RunNode(Module(AtEnd.Replace("WScript.Echo", "WScript.StdOut.WriteLine", StringComparison.Ordinal)), ""), Is.EqualTo("62\r\n62\r\n"));
  }

  /// <summary>The members of standard input other than the three reads are refused by name.</summary>
  [TestCase("WScript.StdIn.Skip 1\n", "WScript.StdIn.Skip, a member of the host the frontend does not take")]
  [TestCase("WScript.StdIn.Close\n", "WScript.StdIn.Close, a member of the host the frontend does not take")]
  [TestCase("WScript.StdIn.ReadLine 1\n", "WScript.StdIn.ReadLine, a member of the host the frontend does not take")]
  [TestCase("Dim n\nn = WScript.StdIn.Line\n", "WScript.StdIn.Line, a member of the host's standard input other than ReadLine, ReadAll and AtEndOfStream")]
  [TestCase("Dim n\nn = WScript.StdIn.Read(2)\n", "WScript.StdIn.Read with 1 arguments")]
  [TestCase("Dim n\nn = WScript.StdIn.Column()\n", "WScript.StdIn.Column, a member of the host's standard input other than")]
  [TestCase("Dim n\nSet n = WScript.StdIn\n", "WScript.StdIn as a value")]
  public void TheOtherMembers_AreRefusedByName(string script, string message) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message));
  }

  /// <summary>A script that does not name standard input carries none of its globals.</summary>
  [Test]
  public void AScriptWithoutStdIn_HasNoGlobalOfIt()
    => Assert.That(Module("WScript.Echo 1\n").Globals.Select(global => global.Name), Has.None.StartsWith("StdIn"));

  /// <summary>Standard input in a For Each over what it reads is found as well.</summary>
  [Test]
  public void StdInInAForEach_IsRead()
    => Assert.That(Interpret("Dim w\nFor Each w In Split(WScript.StdIn.ReadAll, \" \")\n  WScript.Echo w\nNext\n", "a b"), Is.EqualTo("a\nb\n"));

  private static IrModule Module(string script) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    return result.Module!;
  }

  /// <summary>What the script writes to standard output, run in the interpreter against a fixed host with the input.</summary>
  private static string Interpret(string script, string input) {
    var host = new FixedHost([], new Dictionary<string, string>()) { StandardInput = input };
    IrInterpreter.InstantiateHosted(Module(script), host).Call("Main");
    return host.Output;
  }

  private static string Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

  /// <summary>Starts a program with the input on its standard input: what it writes to standard output.</summary>
  private static string Start(string program, IEnumerable<string> arguments, string input, string text) {
    var start = new ProcessStartInfo(program, arguments) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEndAsync();
    using (var writer = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)))
      writer.Write(input);
    process.WaitForExit();
    Assert.That((process.ExitCode, error.Result), Is.EqualTo((0, "")), text);
    return output.Result;
  }

  /// <summary>Runs the module's <c>Main</c> translated to C#, compiled against the running framework.</summary>
  internal static string RunCSharp(IrModule module, string input) {
    var text = CSharpEmitter.Emit(CSharpEmitter.Legalize(module, () => PrecomputedImplementations.Module, CSharpProfile.Net100, FloatMode.Accurate), CSharpProfile.Net100).Single().Content;
    var type = Regex.Match(text, @"\bclass (@?\w+)").Groups[1].Value;
    var source = text + $"\npublic static class PolypilerEntry {{ public static void Main() {{ {type}.Main(); }} }}\n";
    var build = Directory.CreateTempSubdirectory("polypiler-stdin-").FullName;
    try {
      var program = Path.Combine(build, "stdin.dll");
      var assemblies = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
        .Where(file => Path.GetFileName(file).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(file) is "netstandard.dll" or "mscorlib.dll")
        .Select(RuntimeReferences.Of);
      var compilation = CSharpCompilation.Create("stdin", [CSharpSyntaxTree.ParseText(source)], assemblies,
        new CSharpCompilationOptions(OutputKind.ConsoleApplication, mainTypeName: "PolypilerEntry", optimizationLevel: OptimizationLevel.Release));
      var emitted = compilation.Emit(program);
      Assert.That(emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.ToString()), Is.Empty, source);
      File.WriteAllText(Path.Combine(build, "stdin.runtimeconfig.json"),
        $$"""{ "runtimeOptions": { "tfm": "net10.0", "framework": { "name": "Microsoft.NETCore.App", "version": "{{Environment.Version}}" } } }""");
      return Start("dotnet", [program], input, text);
    } finally {
      Directory.Delete(build, true);
    }
  }

  /// <summary>Runs the module's <c>Main</c> translated to an ES module on node.</summary>
  internal static string RunNode(IrModule module, string input) {
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var text = JavaScriptEmitter.Emit(JavaScriptEmitter.Legalize(module, () => PrecomputedImplementations.Module, profile, FloatMode.Accurate), profile).Single().Content;
    var build = Directory.CreateTempSubdirectory("polypiler-stdin-").FullName;
    try {
      File.WriteAllText(Path.Combine(build, "stdin" + profile.Extension), text);
      File.WriteAllText(Path.Combine(build, "run.mjs"), $$"""
        const m = await import({{JsonSerializer.Serialize(new Uri(Path.Combine(build, "stdin" + profile.Extension)).AbsoluteUri)}});
        const module = m.default ?? m;
        (module.Main ?? module.main)();
        """);
      return Start("node", [Path.Combine(build, "run.mjs")], input, text);
    } finally {
      Directory.Delete(build, true);
    }
  }

  /// <summary>What cscript writes to standard output with the input on its standard input; ignored where no cscript runs.</summary>
  private static string CScript(string script, string input) {
    var path = Path.Combine(Path.GetTempPath(), $"vbs-stdin-{Guid.NewGuid():N}.vbs");
    File.WriteAllText(path, script.Replace("\n", "\r\n", StringComparison.Ordinal));
    try {
      var start = CScriptHost.StartInfo(path);
      start.RedirectStandardInput = true;
      CScriptRun run;
      try {
        using var process = Process.Start(start)!;
        process.StandardInput.Write(input);
        process.StandardInput.Close();
        run = CScriptHost.Finish(process, CScriptHost.DefaultTimeout);
      } catch (System.ComponentModel.Win32Exception) {
        Assert.Ignore("No cscript runs on this host.");
        throw;
      }

      Assert.That(run.TimedOut, Is.False, () => CScriptHost.TimeoutMessage(run, script));
      return Lines(run.Stdout);
    } finally {
      File.Delete(path);
    }
  }

}
