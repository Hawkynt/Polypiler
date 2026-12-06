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
/// <c>tests/fixtures/python/decode/decode.py</c> (#1854): <c>bytes.decode</c>,
/// <c>bytearray.decode</c> and <c>str(b, encoding, errors)</c> on every int from -3 to 12. The import and the emitted C# must give what
/// CPython 3.14 gave, each <c>str</c> compared in its <c>repr</c>.
/// </summary>
[TestFixture]
public sealed class PythonDecodeFixtureTests {

  private static readonly string Directory = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "python", "decode");

  private static readonly string Source = Path.Combine(Directory, "decode.py");

  private static readonly string Recording = Path.Combine(Directory, "golden", "decode.golden");

  private static readonly Lazy<IrModule> _module = new(() => PythonFixture.Module(PythonFixture.Import("decode.py", File.ReadAllText(Source).ReplaceLineEndings("\n"))));

  private static IrModule Imported => _module.Value;

  // The functions are read from the source, so that the calls do not depend on the import they test.
  private static IReadOnlyList<PythonCall> Calls()
    => [.. System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Source), @"^def (\w+)\(", System.Text.RegularExpressions.RegexOptions.Multiline)
      .Select(match => match.Groups[1].Value).Where(name => name is not ("case" or "points")).Order(StringComparer.Ordinal)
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
  public void TheFixture_Translates(string target) {
    var directory = System.IO.Directory.CreateTempSubdirectory("polypiler-python-decode-").FullName;
    try {
      using var output = new StringWriter();
      using var error = new StringWriter();
      Assert.That(Program.Run(["translate", Source, "--from", "python", "--to", target, "--output", directory], output, error), Is.Zero, error.ToString());
    } finally {
      System.IO.Directory.Delete(directory, true);
    }
  }

  [Test]
  public void TheFixture_IsRefusedByPython_WhichHasNoIoErrorOfAKind() {
    var directory = System.IO.Directory.CreateTempSubdirectory("polypiler-python-decode-").FullName;
    try {
      using var output = new StringWriter();
      using var error = new StringWriter();
      Assert.That(Program.Run(["translate", Source, "--from", "python", "--to", "python", "--output", directory], output, error), Is.Not.Zero);
      Assert.That(error.ToString(), Does.Contain("an IoError of a kind cannot be expressed in Python"));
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
