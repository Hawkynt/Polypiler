using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Batch;

/// <summary>
/// The Batch frontend of #1644 against the IR recorded from the hand-written parser it is being
/// generated from: every fixture of <c>tests/fixtures/batch</c> lifts to the recorded IR - every
/// instruction with its labels, locals and lines - or refuses with the recorded diagnostics.
/// A generated parser must reproduce these byte for byte; the probes (<see cref="BatchProbeTests"/>)
/// pin the single-decision cases.
/// </summary>
[TestFixture]
public sealed class BatchGrammarTests {

  private static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures");

  private static readonly string Goldens = Path.Combine(Fixtures, "batch", "golden", "ir");

  /// <summary>The Batch fixtures, relative to <c>tests/fixtures</c>: the frontend's scripts of the cmd dialect.</summary>
  private static IEnumerable<string> FixtureNames()
    => Directory.GetFiles(Path.Combine(Fixtures, "batch"), "*.bat")
      .Select(path => Path.GetRelativePath(Fixtures, path).Replace('\\', '/')).Order(StringComparer.Ordinal);

  /// <summary>Scenario: every fixture lifts to the recorded IR or refuses with the recorded diagnostics.</summary>
  [TestCaseSource(nameof(FixtureNames))]
  public void EveryFixture_LiftsToTheRecordedIr(string name) {
    var outcome = BatchOutcomeText.Of(Path.Combine(Fixtures, name), File.ReadAllText(Path.Combine(Fixtures, name)));
    var recorded = File.ReadAllText(Path.Combine(Goldens, name.Replace('/', '_') + ".ir.golden")).ReplaceLineEndings("\n");
    Assert.That(outcome, Is.EqualTo(recorded));
  }

  /// <summary>Every recorded outcome belongs to a fixture.</summary>
  [Test]
  public void EveryRecordedOutcome_HasItsFixture()
    => Assert.That(Directory.GetFiles(Goldens).Select(Path.GetFileName).Order(StringComparer.Ordinal),
      Is.EqualTo(FixtureNames().Select(name => name.Replace('/', '_') + ".ir.golden")));

  /// <summary>Test design 4: the empty script is refused as having no instructions.</summary>
  [Test]
  public void TheEmptyScript_HasNoInstructions()
    => Assert.That(BatchOutcomeText.Of("empty.bat", ""), Is.EqualTo("1: PLY2800: invalid Batch script: the script has no instructions\n"));

  /// <summary>Writes the fixture outcomes from the frontend of now; run by hand, never by the suite.</summary>
  [Test, Explicit("records the fixture IR goldens")]
  public void Record() {
    Directory.CreateDirectory(Goldens);
    foreach (var name in FixtureNames()) {
      var outcome = BatchOutcomeText.Of(Path.Combine(Fixtures, name), File.ReadAllText(Path.Combine(Fixtures, name)));
      File.WriteAllText(Path.Combine(Goldens, name.Replace('/', '_') + ".ir.golden"), outcome);
    }
  }

}
