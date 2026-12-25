using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Frontends.Python;
using Polypiler.Core.Frontends.Python.Semantics;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Specialize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// Names that hold values of several types (#1594): the import makes them variants computed by
/// Python's semantics table, and the shared framework types them where the program proves it. The
/// fixture <c>tests/fixtures/python/variants/variants.py</c> runs in the interpreter as imported and as
/// de-dynamicized, with and without unions, and in the C# emitted from the de-dynamicized IR, and must
/// do what CPython did, as <c>golden/variants.golden</c> records it.
/// </summary>
[TestFixture]
public sealed class PythonVariantTests {

  private static readonly string Directory = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "python", "variants");

  private static readonly string Source = Path.Combine(Directory, "variants.py");

  private static readonly string Recording = Path.Combine(Directory, "golden", "variants.golden");

  private static readonly Lazy<IrModule> _module = new(() => PythonFixture.Module(PythonFixture.Import("variants.py", File.ReadAllText(Source).ReplaceLineEndings("\n"))));

  private static IrModule Imported => _module.Value;

  /// <summary>Every public function of the fixture on every <c>int</c> from -3 to 12: each crosses every branch that changes a type.</summary>
  private static IReadOnlyList<PythonCall> Calls()
    => [.. Imported.Functions.Where(function => function.IsPublic).Select(function => function.Name).Order(StringComparer.Ordinal)
      .SelectMany(name => Enumerable.Range(-3, 16).Select(n => new PythonCall(name, [(long)n])))];

  private static IReadOnlyList<string> Recorded() => File.ReadAllLines(Recording).Where(line => line.Length > 0).ToList();

  private static IrModule Typed(bool unions) => DeDynamicize.Run(Imported, PySemantics.Instance, new DeDynamicizeOptions { Unions = unions });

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
  public void TheFixture_ImportsIntoIrTheVerifierAccepts_NamingThePythonTable() {
    Assert.That(IrVerifier.Verify(Imported), Is.Empty);
    Assert.That(Imported.DynamicSemantics, Is.EqualTo(PySemantics.Instance.Language));
    Assert.That(Imported.Functions.Where(function => PyHelpers.IsHelper(function.Name)).Select(function => function.Name), Is.Unique);
  }

  [Test]
  public void TheRecording_BelongsToTheCalls()
    => Assert.That(Recorded().Select(line => line[..line.IndexOf(" => ", StringComparison.Ordinal)]), Is.EqualTo(Calls().Select(call => call.ToString())));

  [Test]
  public void TheImport_DoesWhatCPythonDid() => AgreesWithCPython(call => PythonOutcome.Interpreted(Imported, call));

  [TestCase(false)]
  [TestCase(true)]
  public void TheTypedModule_DoesWhatCPythonDid(bool unions) {
    var typed = Typed(unions);
    Assert.That(IrVerifier.Verify(typed), Is.Empty);
    AgreesWithCPython(call => PythonOutcome.Interpreted(typed, call));
  }

  [Test, Category("Slow")]
  public void TheEmittedCSharp_DoesWhatCPythonDid() {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(Typed(true)).Single().Content, false);
    AgreesWithCPython(call => PythonOutcome.Invoked(build.Method(call.Function), call));
  }

  /// <summary>Every backend that writes the IR's variants translates the fixture; JavaScript has no form of a 64-bit tag, which no Python value carries.</summary>
  [TestCase("csharp")]
  [TestCase("javascript")]
  [TestCase("python")]
  public void TheFixture_Translates(string target) {
    var directory = System.IO.Directory.CreateTempSubdirectory("polypiler-python-variants-").FullName;
    try {
      using var output = new StringWriter();
      using var error = new StringWriter();
      Assert.That(Program.Run(["translate", Source, "--from", "python", "--to", target, "--output", directory], output, error), Is.Zero, error.ToString());
    } finally {
      System.IO.Directory.Delete(directory, true);
    }
  }

  /// <summary>
  /// The framework proves what it can: a name of an <c>int</c> or a <c>float</c> is a <c>float</c>
  /// already in the import, the operators of a variant whose types the program proves are typed, and
  /// the names left variants are the ones that hold values of several types where they are read.
  /// </summary>
  [Test]
  public void TheTypeReport_CountsTheVariantsLeft() {
    var places = TypeReport.Places(Typed(true), PySemantics.Instance);
    var variants = places.Where(place => place.Level == TypeLevel.Variant).Select(place => $"{place.Function}.{place.Name}").ToList();
    // An int and a float in one place keep their own types (#2010): the union of a BigInt and a double (#3015), no variant.
    var unions = places.Where(place => place.Level == TypeLevel.Union).Select(place => $"{place.Function}.{place.Name}").ToList();
    Assert.That(unions, Has.Some.StartsWith("compare.").And.Some.StartsWith("negate."), string.Join(", ", unions));
    Assert.That(variants, Has.None.StartsWith("compare.").And.None.StartsWith("negate."));
    Assert.That(variants, Has.Count.LessThanOrEqualTo(10), string.Join(", ", variants));
    Assert.That(TypeReport.Ratio([.. places]), Is.GreaterThanOrEqualTo(0.70m));
  }

  [Test]
  public void AValueOfSeveralTypes_WhereOneTypeIsHeld_IsRefused() {
    var result = PythonFixture.Import("m.py", "def f(n: int) -> int:\n    x = n\n    if n > 0:\n        x = \"s\"\n    y = [1, 2]\n    y.append(x)\n    return len(y)\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("gives a value of several types where one of the type int is held"));
  }

  [Test]
  public void AListOfSeveralTypes_StaysRefused() {
    var result = PythonFixture.Import("m.py", "def f(n: int) -> int:\n    x = [1]\n    if n > 0:\n        x = [\"s\"]\n    return len(x)\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(PythonFrontend.MixedKinds));
  }

  /// <summary>The recording is what CPython does today, through the oracle of the Python fixtures.</summary>
  [Test, Category("EndToEnd")]
  public void TheRecording_IsWhatCPythonDoesToday()
    => Assert.That(PythonOracle.Outcomes(Source, Calls()).Select((outcome, index) => PythonFixture.Line(Calls()[index], outcome)), Is.EqualTo(Recorded()));

  /// <summary>Writes the recording from CPython; run by hand, never by the suite.</summary>
  [Test, Explicit("records what CPython does for the calls")]
  public void Record()
    => PythonFixture.Record(Recording, PythonOracle.Outcomes(Source, Calls()).Select((outcome, index) => PythonFixture.Line(Calls()[index], outcome)));

}
