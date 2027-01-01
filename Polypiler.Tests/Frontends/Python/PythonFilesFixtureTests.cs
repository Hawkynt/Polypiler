using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// <c>tests/fixtures/python/files/files.py</c> (#1761): <c>open()</c>, the file objects, <c>os.path.exists</c>,
/// <c>os.remove</c> and the OS exceptions, on every int from -3 to 12. Every call runs in a fresh
/// directory - a fresh in-memory host for the import, a fresh directory of the disk for C#, node and
/// CPython - and must give what CPython 3.14 gave, each <c>str</c> compared in its <c>repr</c>.
/// </summary>
[TestFixture]
public sealed class PythonFilesFixtureTests {

  private static readonly string Directory = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "python", "files");

  private static readonly string Source = Path.Combine(Directory, "files.py");

  private static readonly string Recording = Path.Combine(Directory, "golden", "files.golden");

  // The functions the others call.
  private static readonly HashSet<string> _helpers = ["shown", "returning"];

  private static readonly Lazy<IrModule> _module = new(() => PythonFixture.Module(PythonFixture.Import("files.py", File.ReadAllText(Source).ReplaceLineEndings("\n"))));

  private static IrModule Imported => _module.Value;

  // The functions are read from the source, so that the calls do not depend on the import they test.
  private static IReadOnlyList<PythonCall> Calls()
    => [.. Regex.Matches(File.ReadAllText(Source), @"^def (\w+)\(", RegexOptions.Multiline)
      .Select(match => match.Groups[1].Value).Where(name => !_helpers.Contains(name)).Order(StringComparer.Ordinal)
      .SelectMany(name => Enumerable.Range(-3, 16).Select(n => new PythonCall(name, [(long)n])))];

  private static IReadOnlyList<string> Recorded() => File.ReadAllLines(Recording).Where(line => line.Length > 0).ToList();

  private static void AgreesWithCPython(IReadOnlyList<string> outcomes) {
    var calls = Calls();
    var expected = Recorded();
    var mismatches = calls.Select((call, index) => (Line: PythonFixture.Line(call, outcomes[index]), Expected: expected[index]))
      .Where(row => row.Line != row.Expected)
      .Select(row => $"{row.Line}, CPython: {row.Expected}")
      .ToList();
    Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} of {calls.Count} calls differ");
  }

  /// <summary>A call in a fresh host of its own, an empty directory on Linux.</summary>
  private static string Interpreted(PythonCall call) {
    try {
      var instance = IrInterpreter.InstantiateHosted(Imported, new FixedHost([], new Dictionary<string, string>()));
      return PythonOutcome.ShowPython(instance.Call(call.Function, [.. call.Arguments.Select(argument => argument is long integer ? (object)new System.Numerics.BigInteger(integer) : argument)]));
    } catch (IrException exception) {
      return "raise " + PythonOutcome.Exception(exception.Class.Name);
    }
  }

  [Test]
  public void TheFixture_ImportsIntoIrTheVerifierAccepts() => Assert.That(IrVerifier.Verify(Imported), Is.Empty);

  [Test]
  public void TheRecording_BelongsToTheCalls()
    => Assert.That(Recorded().Select(line => line[..line.IndexOf(" => ", StringComparison.Ordinal)]), Is.EqualTo(Calls().Select(call => call.ToString())));

  [Test]
  public void TheImport_DoesWhatCPythonDid() => AgreesWithCPython([.. Calls().Select(Interpreted)]);

  [TestCase("csharp")]
  [TestCase("javascript")]
  public void TheFixture_Translates(string target) {
    var directory = System.IO.Directory.CreateTempSubdirectory("polypiler-python-files-").FullName;
    try {
      using var output = new StringWriter();
      using var error = new StringWriter();
      Assert.That(Program.Run(["translate", Source, "--from", "python", "--to", target, "--output", directory], output, error), Is.Zero, error.ToString());
    } finally {
      System.IO.Directory.Delete(directory, true);
    }
  }

  /// <summary>Every call of the emitted C#, each in a fresh directory as the working directory of the process.</summary>
  [Test, Category("EndToEnd")]
  public void TheEmittedCSharp_DoesWhatCPythonDid() {
    var source = LegalizedCSharp.Emit(Imported).Single().Content;
    var calls = Calls();
    var driver = "public static class PolypilerEntry {\n  public static void Main(string[] args) {\n    var n = System.Numerics.BigInteger.Parse(args[1]);\n    switch (args[0]) {\n"
      + string.Concat(calls.Select(call => call.Function).Distinct().Select(name => $"      case \"{name}\": Show(files.{name}(n)); break;\n"))
      + "    }\n  }\n  private static void Show(string s) { var bytes = new System.Text.UTF8Encoding(false).GetBytes(s); using var output = System.Console.OpenStandardOutput(); output.Write(bytes, 0, bytes.Length); }\n}\n";
    AgreesWithCPython(NativeCalls(calls, source + "\n" + driver, "dotnet"));
  }

  /// <summary>Every call of the emitted JavaScript on node, each in a fresh directory.</summary>
  [Test, Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_DoesWhatCPythonDid() {
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var source = LegalizedJavaScript.Emit(Imported, profile).Single().Content;
    AgreesWithCPython(NativeCalls(Calls(), source, "node"));
  }

  /// <summary>
  /// CPython on a POSIX system gave the recording. On Windows it opens a directory with
  /// <c>PermissionError</c>, not <c>IsADirectoryError</c>, so there the recording is not what it does.
  /// </summary>
  [Test, Category("EndToEnd")]
  public void TheRecording_IsWhatCPythonDoesToday() {
    if (OperatingSystem.IsWindows())
      Assert.Ignore("The recording is POSIX CPython's; CPython on Windows opens a directory with PermissionError.");

    var work = System.IO.Directory.CreateTempSubdirectory("polypiler-python-files-cpython-").FullName;
    try {
      Assert.That(PythonOracle.Outcomes(Source, Calls(), work).Select((outcome, index) => PythonFixture.Line(Calls()[index], outcome)), Is.EqualTo(Recorded()));
      Assert.That(System.IO.Directory.GetFileSystemEntries(work), Is.Empty, "every function removes the files it makes");
    } finally {
      System.IO.Directory.Delete(work, true);
    }
  }

  [Test, Explicit("records what CPython does for the calls")]
  public void Record() {
    var work = System.IO.Directory.CreateTempSubdirectory("polypiler-python-files-cpython-").FullName;
    try {
      PythonFixture.Record(Recording, PythonOracle.Outcomes(Source, Calls(), work).Select((outcome, index) => PythonFixture.Line(Calls()[index], outcome)));
    } finally {
      System.IO.Directory.Delete(work, true);
    }
  }

  /// <summary>
  /// The outcome of each call of a native program, which prints the str a function returns or dies of
  /// an exception: built once, each call started in a fresh directory.
  /// </summary>
  private static IReadOnlyList<string> NativeCalls(IReadOnlyList<PythonCall> calls, string source, string runtime) {
    var build = System.IO.Directory.CreateTempSubdirectory("polypiler-python-files-build-").FullName;
    try {
      string[] program;
      if (runtime == "dotnet") {
        program = [Polypiler.Tests.IR.HostFilesEndToEndTests.BuildProgram(source, build)];
      } else {
        File.WriteAllText(Path.Combine(build, "files.mjs"), source);
        File.WriteAllText(Path.Combine(build, "run.mjs"), $$"""
          const m = await import({{JsonSerializer.Serialize(new Uri(Path.Combine(build, "files.mjs")).AbsoluteUri)}});
          process.stdout.write(m[process.argv[2]](BigInt(process.argv[3])));
          """);
        program = [Path.Combine(build, "run.mjs")];
      }

      return [.. calls.Select(call => Started(runtime, [.. program, call.Function, call.Arguments[0].ToString()!]))];
    } finally {
      System.IO.Directory.Delete(build, true);
    }
  }

  private static string Started(string runtime, IEnumerable<string> arguments) {
    var work = System.IO.Directory.CreateTempSubdirectory("polypiler-python-files-run-").FullName;
    try {
      var start = new ProcessStartInfo(runtime, arguments) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
      using var process = Process.Start(start)!;
      var error = process.StandardError.ReadToEndAsync();
      var output = process.StandardOutput.ReadToEnd();
      process.WaitForExit();
      return process.ExitCode == 0 ? "str " + PythonOutcome.Repr(output) : "raise " + error.Result.Split('\n')[0];
    } finally {
      System.IO.Directory.Delete(work, true);
    }
  }

}
