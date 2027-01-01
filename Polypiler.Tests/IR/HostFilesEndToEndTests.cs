using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.IR;

/// <summary>
/// The host files of #1760 run natively: each scenario of <c>tests/fixtures/ir/host/files.json</c>,
/// emitted for C# and for node and started in a fresh directory, writes what CPython did with it, step
/// by step, and leaves the same bytes in the same files, on a host of the platform's line separator.
/// </summary>
[TestFixture, Category("EndToEnd")]
public sealed class HostFilesEndToEndTests {

  private static IEnumerable<string> Scenarios => HostFilesScenarios.Names;

  /// <summary>The recording of the platform the tests run on, by its line separator.</summary>
  private static string Host => RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows" : "linux";

  [TestCaseSource(nameof(Scenarios))]
  public void CSharp_DoesWhatCPythonDid(string name)
    => Assert.That(RunCSharp(HostFilesScenarios.Module(name), _ => { }), Is.EqualTo(HostFilesScenarios.Expected(name, Host)));

  [TestCaseSource(nameof(Scenarios))]
  public void JavaScript_OnNode_DoesWhatCPythonDid(string name)
    => Assert.That(RunNode(HostFilesScenarios.Module(name), JavaScriptProfile.Parse("es2022", "esm"), _ => { }), Is.EqualTo(HostFilesScenarios.Expected(name, Host)));

  [TestCase("modes-binary")]
  [TestCase("encoding-utf-16")]
  [TestCase("misuse")]
  public void JavaScript_OfEcmaScript5_DoesWhatCPythonDid(string name)
    => Assert.That(RunNode(HostFilesScenarios.Module(name), JavaScriptProfile.Parse("es5", "cjs"), _ => { }), Is.EqualTo(HostFilesScenarios.Expected(name, Host)));

  /// <summary>A file without the permission to read it, which only Linux and a user other than root can make.</summary>
  private static readonly IrModule _denied = HostFilesScenarios.Module(JsonDocument.Parse("""
    { "steps": [
      { "op": "open", "file": "f", "path": "secret.txt", "mode": "r", "encoding": "utf-8", "newline": "universal" },
      { "op": "remove", "path": "secret.txt" }
    ] }
    """).RootElement);

  private static void Deny(string directory) {
    var secret = Path.Combine(directory, "secret.txt");
    File.WriteAllText(secret, "x");
    if (OperatingSystem.IsLinux())
      File.SetUnixFileMode(secret, UnixFileMode.None);
  }

  private static void AssumeAPermissionCanBeDenied() {
    Assume.That(RuntimeInformation.IsOSPlatform(OSPlatform.Linux), "a permission denied is made on Linux");
    Assume.That(Environment.UserName, Is.Not.EqualTo("root"), "root reads every file");
  }

  [Test]
  public void CSharp_AFileWithoutPermission_IsPermissionDenied() {
    AssumeAPermissionCanBeDenied();
    Assert.That(RunCSharp(_denied, Deny).Output, Is.EqualTo("!2:secret.txt\n-\n"));
  }

  [Test]
  public void JavaScript_AFileWithoutPermission_IsPermissionDenied() {
    AssumeAPermissionCanBeDenied();
    Assert.That(RunNode(_denied, JavaScriptProfile.Default, Deny).Output, Is.EqualTo("!2:secret.txt\n-\n"));
  }

  /// <summary>Runs a module's <c>Run</c> in C# in a fresh directory prepared by a step: its output and the files it left, each with its bytes in hex.</summary>
  private static (string Output, IReadOnlyDictionary<string, string> Files) RunCSharp(IrModule module, Action<string> prepare) {
    var text = CSharpEmitter.Emit(module, CSharpProfile.Net100).Single().Content;
    var build = Directory.CreateTempSubdirectory("polypiler-files-").FullName;
    try {
      var program = BuildProgram(text + "\npublic static class PolypilerEntry { public static void Main() { HostFiles.Run(); } }\n", build);
      return Start("dotnet", [program], prepare, text);
    } finally {
      Directory.Delete(build, true);
    }
  }

  /// <summary>Runs a module's <c>Run</c> on node in a fresh directory prepared by a step: its output and the files it left, each with its bytes in hex.</summary>
  private static (string Output, IReadOnlyDictionary<string, string> Files) RunNode(IrModule module, JavaScriptProfile profile, Action<string> prepare) {
    var text = LegalizedJavaScript.Emit(module, profile).Single().Content;
    var build = Directory.CreateTempSubdirectory("polypiler-files-").FullName;
    try {
      File.WriteAllText(Path.Combine(build, "files" + profile.Extension), text);
      File.WriteAllText(Path.Combine(build, "run.mjs"), $$"""
        const m = await import({{JsonSerializer.Serialize(new Uri(Path.Combine(build, "files" + profile.Extension)).AbsoluteUri)}});
        const module = m.default ?? m;
        (module.Run ?? module.run)();
        """);
      return Start("node", [Path.Combine(build, "run.mjs")], prepare, text);
    } finally {
      Directory.Delete(build, true);
    }
  }

  /// <summary>Compiles C# to a console program of the running framework in a directory: the path of <c>files.dll</c>, which <c>dotnet</c> starts.</summary>
  internal static string BuildProgram(string source, string directory) {
    var program = Path.Combine(directory, "files.dll");
    Compile(source, program);
    File.WriteAllText(Path.Combine(directory, "files.runtimeconfig.json"),
      $$"""{ "runtimeOptions": { "tfm": "net10.0", "framework": { "name": "Microsoft.NETCore.App", "version": "{{Environment.Version}}" } } }""");
    return program;
  }

  /// <summary>Compiles C# to a console program against the assemblies of the running framework.</summary>
  private static void Compile(string source, string path) {
    var assemblies = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
      .Where(file => Path.GetFileName(file).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(file) is "netstandard.dll" or "mscorlib.dll")
      .Select(RuntimeReferences.Of);
    var compilation = CSharpCompilation.Create("files", [CSharpSyntaxTree.ParseText(source)], assemblies,
      new CSharpCompilationOptions(OutputKind.ConsoleApplication, optimizationLevel: OptimizationLevel.Release));
    var result = compilation.Emit(path);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.ToString()), Is.Empty, source);
  }

  /// <summary>Starts a program in a fresh directory: what it wrote, and the files of the directory with their bytes in hex.</summary>
  private static (string Output, IReadOnlyDictionary<string, string> Files) Start(string program, IEnumerable<string> arguments, Action<string> prepare, string text) {
    var work = Directory.CreateTempSubdirectory("polypiler-files-run-").FullName;
    try {
      prepare(work);
      var start = new ProcessStartInfo(program, arguments) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true };
      using var process = Process.Start(start)!;
      var error = process.StandardError.ReadToEndAsync();
      var output = process.StandardOutput.ReadToEnd();
      process.WaitForExit();
      Assert.That((process.ExitCode, error.Result), Is.EqualTo((0, "")), text);
      var files = Directory.GetFiles(work).Where(file => OperatingSystem.IsWindows() || (File.GetUnixFileMode(file) & UnixFileMode.UserRead) != 0)
        .ToDictionary(file => Path.GetFileName(file), file => Convert.ToHexStringLower(File.ReadAllBytes(file)), StringComparer.Ordinal);
      return (output, files);
    } finally {
      Directory.Delete(work, true);
    }
  }

}
