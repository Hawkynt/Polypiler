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
/// <c>tests/fixtures/python/format/format.py</c> (#1750): the format-spec mini-language in
/// <c>format()</c>, f-strings and <c>str.format</c> over ints, bools, floats and strs, on every int from
/// -3 to 12. The import and the emitted C# must give the text and the exceptions CPython 3.14 gave,
/// each <c>str</c> compared in its <c>repr</c>.
/// </summary>
[TestFixture]
public sealed class PythonFormatFixtureTests {

  private static readonly string Directory = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "python", "format");

  private static readonly string Source = Path.Combine(Directory, "format.py");

  private static readonly string Recording = Path.Combine(Directory, "golden", "format.golden");

  // The functions that pick the specs, and the one that takes a list, are called by the others only.
  private static readonly HashSet<string> _pickers = ["ints", "more_ints", "floats", "more_floats", "strs", "calls"];

  private static readonly Lazy<IrModule> _module = new(() => PythonFixture.Module(PythonFixture.Import("format.py", File.ReadAllText(Source).ReplaceLineEndings("\n"))));

  private static IrModule Imported => _module.Value;

  // The functions are read from the source, so that the calls do not depend on the import they test.
  private static IReadOnlyList<PythonCall> Calls()
    => [.. System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Source), @"^def (\w+)\(", System.Text.RegularExpressions.RegexOptions.Multiline)
      .Select(match => match.Groups[1].Value).Where(name => !_pickers.Contains(name)).Order(StringComparer.Ordinal)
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
    var directory = System.IO.Directory.CreateTempSubdirectory("polypiler-python-format-").FullName;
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
