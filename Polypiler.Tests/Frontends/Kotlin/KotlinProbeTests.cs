using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The probe corpus of the Kotlin grammar: the shapes the fixtures hold too thin - every construct
/// outside the imported subset and every literal, separator and line break the parser decides on -
/// against the outcome recorded from the hand-written parser before the migration. The trees of the
/// fixtures (<see cref="KotlinGrammarTests"/>) pin the rest.
/// </summary>
[TestFixture]
public sealed class KotlinProbeTests {

  private static readonly string Golden = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "kotlin", "golden", "probes.golden");

  /// <summary>A probe: the source and the outcome the parser gives it, as the golden holds them.</summary>
  /// <param name="Source">The source.</param>
  /// <param name="Outcome">The tree on text form, or the refusal.</param>
  public sealed record Probe(string Source, string Outcome) {

    /// <summary>The first line of the source, so the test names the probe without printing its whole text.</summary>
    public override string ToString() {
      var end = this.Source.IndexOf('\n');
      var first = end < 0 ? this.Source : this.Source[..end];
      return first.Length > 60 ? first[..60] + "…" : first;
    }

  }

  /// <summary>The probes, read from the golden: the pairs of <c>@@@ source</c> and <c>@@@ outcome</c> sections.</summary>
  private static IEnumerable<Probe> Probes() {
    var lines = File.ReadAllLines(Golden);
    var index = 0;
    while (index < lines.Length) {
      var source = ReadSection(lines, index + 1, out var after, "@@@ source");
      var outcome = ReadSection(lines, after + 1, out after, "@@@ outcome");
      yield return new Probe(source, outcome);
      index = after;
    }
  }

  private static string ReadSection(string[] lines, int from, out int next, string marker) {
    Assert.That(lines[from - 1], Is.EqualTo(marker), $"section at line {from}");
    var text = new StringBuilder();
    var index = from;
    for (; index < lines.Length && !lines[index].StartsWith("@@@", StringComparison.Ordinal); ++index)
      text.Append(lines[index]).Append('\n');

    next = index;
    return text.ToString();
  }

  /// <summary>Scenario: every probe parses, or refuses, as recorded.</summary>
  [TestCaseSource(nameof(Probes))]
  public void EveryProbe_ReadsAsRecorded(Probe probe) {
    string outcome;
    try {
      outcome = KotlinTreeText.Of(KotlinParser.Parse(probe.Source));
    } catch (KotlinSyntaxException exception) {
      outcome = $"{exception.At}: {exception.Reason}\n";
    }

    Assert.That(outcome, Is.EqualTo(probe.Outcome));
  }

  /// <summary>The corpus holds every probe the migration added: 57, none empty, the pairs complete.</summary>
  [Test]
  public void TheCorpus_IsComplete()
    => Assert.That(Probes().ToList(), Has.Count.EqualTo(57).And.All.Property("Outcome").Not.Empty);

}
