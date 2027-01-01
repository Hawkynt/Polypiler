using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Frontends.Python;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// <c>tests/fixtures/python/fallback/fallback.py</c> (#1753): module-level <c>try</c> statements that
/// import, with the sibling module <c>fallback_local.py</c>, on every int from -3 to 12. The import
/// decides which statements of each <c>try</c> run, and the import and the emitted C# must give
/// what CPython 3.14 gave, each <c>str</c> compared in its <c>repr</c>.
/// </summary>
[TestFixture]
public sealed class PythonFallbackFixtureTests {

  private static readonly string Directory = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "python", "fallback");

  private static readonly string Source = Path.Combine(Directory, "fallback.py");

  private static readonly string Recording = Path.Combine(Directory, "golden", "fallback.golden");

  // The modules beside the source are found by the import itself, as the command line finds them.
  private static readonly Lazy<PythonImportResult> _result = new(() => PythonFrontend.Import(Source, File.ReadAllText(Source).ReplaceLineEndings("\n")));

  private static IrModule Imported => PythonFixture.Module(_result.Value);

  // The functions are read from the source, so that the calls do not depend on the import they test.
  private static IReadOnlyList<PythonCall> Calls()
    => [.. System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Source), @"^def (\w+)\(", System.Text.RegularExpressions.RegexOptions.Multiline)
      .Select(match => match.Groups[1].Value).Order(StringComparer.Ordinal)
      .SelectMany(name => Enumerable.Range(-3, 16).Select(n => new PythonCall(name, [(long)n])))];

  private static IReadOnlyList<string> Recorded() => File.ReadAllLines(Recording).Where(line => line.Length > 0).ToList();

  private static void AgreesWithCPython(Func<PythonCall, string> run) {
    var calls = Calls();
    var expected = Recorded();
    var mismatches = calls.Select((call, index) => (Line: PythonFixture.Line(call, run(call)), Expected: expected[index]))
      .Where(row => row.Line != row.Expected)
      .Select(row => $"{row.Line}, CPython: {row.Expected}")
      .ToList();
    Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} of {calls.Count} calls differ");
  }

  [Test]
  public void TheFixture_ImportsIntoIrTheVerifierAccepts() => Assert.That(IrVerifier.Verify(Imported), Is.Empty);

  /// <summary>The handlers ran for modules outside the import, which CPython may have; the caveat says so.</summary>
  [Test]
  public void TheFixture_CarriesTheCaveatOfAFallback()
    => Assert.That(_result.Value.Caveats.Select(caveat => caveat.Id), Does.Contain(PythonFrontend.ImportFallback));

  [Test]
  public void TheRecording_BelongsToTheCalls()
    => Assert.That(Recorded().Select(line => line[..line.IndexOf(" => ", StringComparison.Ordinal)]), Is.EqualTo(Calls().Select(call => call.ToString())));

  [Test]
  public void TheImport_DoesWhatCPythonDid() => AgreesWithCPython(call => PythonOutcome.Interpreted(Imported, call, PythonOutcome.ShowPython));

  [Test, Category("Slow")]
  public void TheEmittedCSharp_DoesWhatCPythonDid() {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(Imported).Single().Content, false);
    AgreesWithCPython(call => PythonOutcome.Invoked(build.Method(call.Function), call, PythonOutcome.ShowPython));
  }

  [TestCase("csharp")]
  [TestCase("javascript")]
  [TestCase("python")]
  public void TheFixture_Translates(string target) {
    var directory = System.IO.Directory.CreateTempSubdirectory("polypiler-python-fallback-").FullName;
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
