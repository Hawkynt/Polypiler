using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Frontends.X86.Asm;
using Polypiler.Core.Frontends.X86.Asm.Syntax;

namespace Polypiler.Tests.Frontends.X86Asm;

/// <summary>
/// The probe corpus of the x86 assembler grammar (#1684): the shapes the fixtures hold too thin -
/// the operand trees the acceptance scenarios name, the normal forms of memory operands, the
/// boundaries (an empty and a comment-only file, continuation lines) and the refusals - against the
/// outcome recorded in <c>golden/probes.golden</c>: the tree, or the code, place and message of the
/// refusal with the line NASM reports it at.
/// </summary>
[TestFixture]
public sealed class X86AsmProbeTests {

  private static readonly string Golden = Path.Combine(X86AsmCorpusTests.Root, "golden", "probes.golden");

  /// <summary>A probe: the source and its recorded outcome.</summary>
  /// <param name="Source">The source.</param>
  /// <param name="Outcome">The tree as text, or the refusal.</param>
  public sealed record Probe(string Source, string Outcome) {

    /// <summary>The probe's first lines, so that the test names it.</summary>
    public override string ToString() => this.Source.Length == 0 ? "(empty)" : this.Source.ReplaceLineEndings(" | ").TrimEnd(' ', '|');

  }

  /// <summary>The outcome of a source: its tree, or <c>code line:column message (nasm line n)</c>.</summary>
  internal static string Outcome(string source) {
    try {
      return AsmTreeText.Of(X86AsmGrammarParser.ReadSource(source));
    } catch (X86AsmException exception) {
      return $"{exception.Code} {exception.At} {exception.Message} (nasm line {exception.OracleLine})\n";
    }
  }

  private static IEnumerable<Probe> Probes() {
    var sections = File.ReadAllText(Golden).Split("@@@ source\n")[1..];
    foreach (var section in sections) {
      var parts = section.Split("@@@ outcome\n");
      yield return new Probe(parts[0], parts[1]);
    }
  }

  /// <summary>Every probe parses, or is refused, as recorded.</summary>
  [TestCaseSource(nameof(Probes))]
  public void EveryProbe_ReadsAsRecorded(Probe probe) => Assert.That(Outcome(probe.Source), Is.EqualTo(probe.Outcome));

  /// <summary>The corpus holds every probe: 42, each with an outcome.</summary>
  [Test]
  public void TheCorpus_IsComplete() => Assert.That(Probes().ToList(), Has.Count.EqualTo(42).And.All.Property("Outcome").Not.Empty);

}
