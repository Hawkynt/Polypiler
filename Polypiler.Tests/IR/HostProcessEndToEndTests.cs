using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.IR;

/// <summary>
/// The host process of #1739 run natively: the scenario's module emitted for C# and for node, built and
/// started with the same arguments and environment, writes byte for byte what the interpreter writes
/// against a fixed host and exits with its status.
/// </summary>
[TestFixture, Category("EndToEnd")]
public sealed class HostProcessEndToEndTests {

  private static readonly string[] _arguments = ["a", "bb"];

  private static readonly Dictionary<string, string> _environment = new() { ["HOME"] = "/home/x" };

  /// <summary>The platform the tests run on, as the IR names it.</summary>
  private static string Platform
    => RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows"
      : RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "linux"
      : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "darwin"
      : "other";

  private static (string Output, string Error, int? Status) Expected()
    => HostProcessTests.Interpret(HostProcessTests.Process(), _arguments, _environment, Platform);

  [Test]
  public void CSharp_RunsAsTheInterpreterRuns() {
    var text = CSharpEmitter.Emit(HostProcessTests.Process(), CSharpProfile.Net100).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-host-").FullName;
    try {
      var program = Path.Combine(work, "process.dll");
      Compile(text + "\npublic static class PolypilerEntry { public static void Main() { HostProcess.Run(); } }\n", program);
      File.WriteAllText(Path.Combine(work, "process.runtimeconfig.json"),
        $$"""{ "runtimeOptions": { "tfm": "net10.0", "framework": { "name": "Microsoft.NETCore.App", "version": "{{Environment.Version}}" } } }""");
      Assert.That(Start("dotnet", work, [program, .. _arguments]), Is.EqualTo(Expected()), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  [TestCase("es2022", "esm")]
  [TestCase("es5", "cjs")]
  public void JavaScript_OnNode_RunsAsTheInterpreterRuns(string level, string format) {
    var profile = JavaScriptProfile.Parse(level, format);
    var text = JavaScriptEmitter.Emit(HostProcessTests.Process(), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-host-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "process" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $$"""
        const m = await import("./process{{profile.Extension}}");
        const module = m.default ?? m;
        (module.Run ?? module.run)();
        """);
      Assert.That(Start("node", work, [Path.Combine(work, "run.mjs"), .. _arguments]), Is.EqualTo(Expected()), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>Compiles C# to a console program against the assemblies of the running framework.</summary>
  private static void Compile(string source, string path) {
    var assemblies = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
      .Where(file => Path.GetFileName(file).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(file) is "netstandard.dll" or "mscorlib.dll")
      .Select(RuntimeReferences.Of);
    var compilation = CSharpCompilation.Create("process", [CSharpSyntaxTree.ParseText(source)], assemblies,
      new CSharpCompilationOptions(OutputKind.ConsoleApplication, optimizationLevel: OptimizationLevel.Release));
    var result = compilation.Emit(path);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.ToString()), Is.Empty, source);
  }

  /// <summary>Starts a program with the arguments and the environment of the scenario, without the variable that must be unset.</summary>
  private static (string Output, string Error, int? Status) Start(string program, string directory, IEnumerable<string> arguments) {
    var start = new ProcessStartInfo(program, arguments) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var (name, value) in _environment)
      start.Environment[name] = value;

    start.Environment.Remove(HostProcessTests.Unset);
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return (output, error.Result, process.ExitCode);
  }

}
