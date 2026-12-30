using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// <c>tests/fixtures/python/uses/uses.py</c> (#1742): functions without hints that nothing calls, whose
/// parameters their uses prove <c>float</c>. CPython calls each with ints and with floats; the import
/// and the emitted C#, called with the float of every argument, must give what CPython gave.
/// </summary>
[TestFixture]
public sealed class PythonFloatUsesFixtureTests {

  private static readonly string Directory = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "python", "uses");

  private static readonly string Source = Path.Combine(Directory, "uses.py");

  private static readonly string Recording = Path.Combine(Directory, "golden", "uses.golden");

  private static readonly Lazy<IrModule> _module = new(() => PythonFixture.Module(PythonFixture.Import("uses.py", File.ReadAllText(Source).ReplaceLineEndings("\n"))));

  private static IrModule Imported => _module.Value;

  /// <summary>Every public function on the ints -3 to 12 and on each of them plus a quarter, the n-th argument n + k for the k-th parameter.</summary>
  private static IReadOnlyList<PythonCall> Calls()
    => [.. Imported.Functions.Where(function => function.IsPublic).OrderBy(function => function.Name, StringComparer.Ordinal)
      .SelectMany(function => Enumerable.Range(-3, 16).SelectMany(n => new[] {
        new PythonCall(function.Name, [.. Enumerable.Range(0, function.Parameters.Count).Select(k => (object)(long)(n + k))]),
        new PythonCall(function.Name, [.. Enumerable.Range(0, function.Parameters.Count).Select(k => (object)(n + k + 0.25))])
      }))];

  /// <summary>The call as the translation takes it: every argument the float CPython converts it to.</summary>
  private static PythonCall AsFloats(PythonCall call) => call with { Arguments = [.. call.Arguments.Select(argument => (object)Convert.ToDouble(argument))] };

  private static IReadOnlyList<string> Recorded() => File.ReadAllLines(Recording).Where(line => line.Length > 0).ToList();

  private static void AgreesWithCPython(Func<PythonCall, string> run) {
    var calls = Calls();
    var expected = Recorded();
    var mismatches = calls.Select((call, index) => (Line: PythonFixture.Line(call, run(AsFloats(call))), Expected: expected[index]))
      .Where(row => row.Line != row.Expected)
      .Select(row => $"{row.Line}, CPython: {row.Expected}")
      .ToList();
    Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} of {calls.Count} calls differ");
  }

  [Test]
  public void EveryParameter_IsAFloat() {
    Assert.That(IrVerifier.Verify(Imported), Is.Empty);
    Assert.That(Imported.Functions.Where(function => function.IsPublic).SelectMany(function => function.Parameters).Select(parameter => parameter.Type), Has.All.EqualTo(IrType.F64));
    Assert.That(Imported.Functions.Where(function => function.IsPublic).Select(function => function.ReturnType), Has.All.EqualTo(IrType.F64));
  }

  [Test]
  public void TheRecording_BelongsToTheCalls()
    => Assert.That(Recorded().Select(line => line[..line.IndexOf(" => ", StringComparison.Ordinal)]), Is.EqualTo(Calls().Select(call => call.ToString())));

  [Test]
  public void TheImport_DoesWhatCPythonDid() => AgreesWithCPython(call => PythonOutcome.Interpreted(Imported, call));

  [Test, Category("Slow")]
  public void TheEmittedCSharp_DoesWhatCPythonDid() {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(Imported).Single().Content, false);
    AgreesWithCPython(call => PythonOutcome.Invoked(build.Method(call.Function), call));
  }

  [TestCase("csharp")]
  [TestCase("javascript")]
  [TestCase("python")]
  public void TheFixture_Translates(string target) {
    var directory = System.IO.Directory.CreateTempSubdirectory("polypiler-python-uses-").FullName;
    try {
      using var output = new StringWriter();
      using var error = new StringWriter();
      Assert.That(Program.Run(["translate", Source, "--from", "python", "--to", target, "--output", directory], output, error), Is.Zero, error.ToString());
    } finally {
      System.IO.Directory.Delete(directory, true);
    }
  }

  [Test, Category("EndToEnd")]
  public void TheRecording_IsWhatCPythonDoesToday()
    => Assert.That(PythonOracle.Outcomes(Source, Calls()).Select((outcome, index) => PythonFixture.Line(Calls()[index], outcome)), Is.EqualTo(Recorded()));

  [Test, Explicit("records what CPython does for the calls")]
  public void Record()
    => PythonFixture.Record(Recording, PythonOracle.Outcomes(Source, Calls()).Select((outcome, index) => PythonFixture.Line(Calls()[index], outcome)));

}
