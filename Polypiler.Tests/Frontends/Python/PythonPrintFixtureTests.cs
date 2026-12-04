using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Float.Support;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// <c>tests/fixtures/python/print/print.py</c> (#1843): <c>print</c> with its separators, ends and
/// objects of every type <c>str()</c> takes, on every int from -3 to 12. What each call returned or
/// raised and what it wrote to standard output must be what CPython 3.14 gave: the import in an
/// in-memory host, and the emitted C# and JavaScript in processes of their own.
/// </summary>
[TestFixture]
public sealed class PythonPrintFixtureTests {

  private static readonly string Directory = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "python", "print");

  private static readonly string Source = Path.Combine(Directory, "print.py");

  private static readonly string Driver = Path.Combine(Directory, "capture.py");

  private static readonly string Recording = Path.Combine(Directory, "golden", "print.golden");

  private static readonly Lazy<IrModule> _module = new(() => PythonFixture.Module(PythonFixture.Import("print.py", File.ReadAllText(Source).ReplaceLineEndings("\n"))));

  private static IrModule Imported => _module.Value;

  // The functions are read from the source, so that the calls do not depend on the import they test.
  private static IReadOnlyList<PythonCall> Calls()
    => [.. Regex.Matches(File.ReadAllText(Source), @"^def (\w+)\(", RegexOptions.Multiline)
      .Select(match => match.Groups[1].Value).Where(name => name != "word").Order(StringComparer.Ordinal)
      .SelectMany(name => Enumerable.Range(-3, 16).Select(n => new PythonCall(name, [(long)n])))];

  private static IReadOnlyList<string> Recorded() => File.ReadAllLines(Recording).Where(line => line.Length > 0).ToList();

  private static IReadOnlyList<string> Lines(IEnumerable<string> outcomes) => [.. outcomes.Select((outcome, index) => PythonFixture.Line(Calls()[index], outcome))];

  private static void AgreesWithCPython(IReadOnlyList<string> lines, Func<string, string>? seen = null) {
    seen ??= line => line;
    var mismatches = lines.Zip(Recorded()).Where(pair => seen(pair.First) != seen(pair.Second)).Select(pair => $"{pair.First}, CPython: {pair.Second}").ToList();
    Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} of {lines.Count} calls differ");
  }

  // A native run tells that a call raised, not as which class of Python.
  private static string RaisedOnly(string line) => Regex.Replace(line, @"=> raise \w+,", "=> raise,");

  /// <summary>A call in a fresh in-memory host: what it returned or raised, and what it wrote.</summary>
  private static string Interpreted(PythonCall call) {
    var host = new FixedHost([], new Dictionary<string, string>());
    string outcome;
    try {
      var instance = IrInterpreter.InstantiateHosted(Imported, host);
      outcome = PythonOutcome.Show(instance.Call(call.Function, [.. call.Arguments.Select(argument => (object)new BigInteger((long)argument))]));
    } catch (IrException exception) {
      outcome = "raise " + PythonOutcome.Exception(exception.Class.Name);
    }

    return $"{outcome}, wrote {PythonOutcome.Repr(host.Output)}";
  }

  [Test]
  public void TheFixture_ImportsIntoIrTheVerifierAccepts() => Assert.That(IrVerifier.Verify(Imported), Is.Empty);

  [Test]
  public void TheRecording_BelongsToTheCalls()
    => Assert.That(Recorded().Select(line => line[..line.IndexOf(" => ", StringComparison.Ordinal)]), Is.EqualTo(Calls().Select(call => call.ToString())));

  [Test]
  public void TheImport_DoesWhatCPythonDid() => AgreesWithCPython(Lines(Calls().Select(Interpreted)));

  [TestCase("csharp")]
  [TestCase("javascript")]
  public void TheFixture_Translates(string target) {
    var directory = System.IO.Directory.CreateTempSubdirectory("polypiler-python-print-").FullName;
    try {
      using var output = new StringWriter();
      using var error = new StringWriter();
      Assert.That(Program.Run(["translate", Source, "--from", "python", "--to", target, "--output", directory], output, error), Is.Zero, error.ToString());
    } finally {
      System.IO.Directory.Delete(directory, true);
    }
  }

  /// <summary>Every call of the emitted C#, each in a process of its own; the driver reports on standard error whether it raised.</summary>
  [Test, Category("EndToEnd")]
  public void TheEmittedCSharp_DoesWhatCPythonDid() {
    var source = LegalizedCSharp.Emit(Imported).Single().Content;
    var driver = "public static class PolypilerEntry {\n  public static void Main(string[] args) {\n    var n = System.Numerics.BigInteger.Parse(args[1]);\n    try {\n      switch (args[0]) {\n"
      + string.Concat(Calls().Select(call => call.Function).Distinct().Select(name => $"        case \"{name}\": print.{name}(n); break;\n"))
      + "      }\n      System.Console.Error.Write(\"None\");\n    } catch (System.Exception) {\n      System.Console.Error.Write(\"raise\");\n    }\n  }\n}\n";
    AgreesWithCPython(Lines(Native(source + "\n" + driver, "dotnet")), RaisedOnly);
  }

  /// <summary>Every call of the emitted JavaScript on node, each in a process of its own.</summary>
  [Test, Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_DoesWhatCPythonDid() {
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var source = LegalizedJavaScript.Emit(JavaScriptEmitter.Legalize(Imported, () => FloatImplementations.Module, profile, FloatMode.Strict), profile, FloatMode.Strict).Single().Content;
    AgreesWithCPython(Lines(Native(source, "node")), RaisedOnly);
  }

  [Test, Category("EndToEnd")]
  public void TheRecording_IsWhatCPythonDoesToday()
    => Assert.That(Lines(PythonOracle.Outcomes(Source, Calls(), driver: Driver)), Is.EqualTo(Recorded()));

  [Test, Explicit("records what CPython does for the calls")]
  public void Record() => PythonFixture.Record(Recording, Lines(PythonOracle.Outcomes(Source, Calls(), driver: Driver)));

  private static IEnumerable<string> Native(string source, string runtime) {
    var build = System.IO.Directory.CreateTempSubdirectory("polypiler-python-print-build-").FullName;
    try {
      string[] program;
      if (runtime == "dotnet") {
        program = [Polypiler.Tests.IR.HostFilesEndToEndTests.BuildProgram(source, build)];
      } else {
        File.WriteAllText(Path.Combine(build, "print.mjs"), source);
        File.WriteAllText(Path.Combine(build, "run.mjs"), $$"""
          const m = await import({{JsonSerializer.Serialize(new Uri(Path.Combine(build, "print.mjs")).AbsoluteUri)}});
          try {
            m[process.argv[2]](BigInt(process.argv[3]));
            process.stderr.write("None");
          } catch (e) {
            process.stderr.write("raise");
          }
          """);
        program = [Path.Combine(build, "run.mjs")];
      }

      return [.. Calls().Select(call => Started(runtime, [.. program, call.Function, call.Arguments[0].ToString()!]))];
    } finally {
      System.IO.Directory.Delete(build, true);
    }
  }

  private static string Started(string runtime, IEnumerable<string> arguments) {
    var start = new ProcessStartInfo(runtime, arguments) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, StandardOutputEncoding = Encoding.UTF8 };
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return $"{error.Result}, wrote {PythonOutcome.Repr(output)}";
  }

}
