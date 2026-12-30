using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Core.Frontends.X86.Asm;
using Polypiler.Core.Frontends.X86.Asm.Syntax;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.X86Asm;

/// <summary>
/// The fixture corpus of the x86 assembler grammar (#1684) against NASM's recorded verdicts
/// (<c>tests/fixtures/x86-asm/verdicts.json</c>, recorded by <c>tooling/asm/nasm-verdicts.py</c>
/// with <c>nasm -f bin -Xvc -Werror</c>): a file NASM accepts parses to its recorded tree, a file
/// NASM refuses is refused at NASM's line with a syntax, mnemonic or symbol diagnostic, and a file
/// outside the accepted subset is refused by name whatever NASM says.
/// </summary>
[TestFixture]
public sealed class X86AsmCorpusTests {

  internal static readonly string Root = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "x86-asm");

  private static readonly string[] _refusalCodes = ["PLY3780", "PLY3782", "PLY3783"];

  /// <summary>The recorded verdicts by fixture path, relative to the corpus.</summary>
  internal static Dictionary<string, JsonElement> Verdicts()
    => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(Path.Combine(Root, "verdicts.json")))!;

  private static IEnumerable<string> Files(string folder, string pattern = "*.asm")
    => Directory.GetFiles(Path.Combine(Root, folder), pattern).Select(path => $"{folder}/{Path.GetFileName(path)}").Order(StringComparer.Ordinal);

  private static IEnumerable<string> Accepted() => Files("accept");

  private static IEnumerable<string> Refused() => Files("refuse");

  private static IEnumerable<string> Outside() => Files("subset").Concat(Files("subset", "*.lst"));

  private static IEnumerable<string> Listings() => Files("listing", "*.lst");

  internal static string Golden(string fixture) => Path.Combine(Root, "golden", "trees", fixture.Replace('/', '_') + ".tree.golden");

  private static AsmListing Read(string fixture) {
    var text = File.ReadAllText(Path.Combine(Root, fixture));
    return X86AsmFrontend.IsListing(fixture) ? X86AsmGrammarParser.ReadListing(text) : X86AsmGrammarParser.ReadSource(text);
  }

  /// <summary>Test-design rows 1 and 2: a file NASM accepts parses, to its recorded tree.</summary>
  [TestCaseSource(nameof(Accepted))]
  public void AnAcceptedFile_ParsesToItsRecordedTree(string fixture) {
    Assert.That(Verdicts()[fixture].GetProperty("accepted").GetBoolean(), Is.True, "nasm accepts it");
    Assert.That(AsmTreeText.Of(Read(fixture)), Is.EqualTo(File.ReadAllText(Golden(fixture))));
  }

  /// <summary>Test-design row 1: a file NASM refuses is refused at NASM's line.</summary>
  [TestCaseSource(nameof(Refused))]
  public void ARefusedFile_IsRefusedAtNasmsLine(string fixture) {
    var exception = Assert.Throws<X86AsmException>(() => Read(fixture))!;
    Assert.That(exception.Code, Is.AnyOf(_refusalCodes), exception.Message);
    if (fixture.EndsWith(".asm", StringComparison.Ordinal)) {
      var verdict = Verdicts()[fixture];
      Assert.That(verdict.GetProperty("accepted").GetBoolean(), Is.False);
      Assert.That(exception.OracleLine, Is.EqualTo(verdict.GetProperty("line").GetInt32()), exception.Message);
    }
  }

  /// <summary>The listing that is no listing is refused at its first line.</summary>
  [Test]
  public void AFileThatIsNoListing_IsRefusedAtItsFirstLine() {
    var exception = Assert.Throws<X86AsmException>(() => Read("refuse/not-a-listing.lst"))!;
    Assert.That((exception.Code, exception.Message, exception.OracleLine), Is.EqualTo(("PLY3780", "assembler syntax: not a NASM listing line", 1)));
  }

  /// <summary>Test-design row 5: a construct outside the subset is refused by name.</summary>
  [TestCaseSource(nameof(Outside))]
  public void AFileOutsideTheSubset_IsRefusedByName(string fixture) {
    var exception = Assert.Throws<X86AsmException>(() => Read(fixture))!;
    Assert.That(exception.Code, Is.EqualTo("PLY3781"), exception.Message);
  }

  /// <summary>A listing NASM wrote reads its source column as the source file reads, and its columns as recorded.</summary>
  [TestCaseSource(nameof(Listings))]
  public void AListing_ReadsLikeItsSource(string fixture) {
    var listing = Read(fixture);
    var source = Read("accept/" + Path.GetFileNameWithoutExtension(fixture) + ".asm");
    Assert.That(listing.Lines.Select(line => (line.Label, line.Statement?.GetType(), line.Listing!.Number)),
      Is.EqualTo(source.Lines.Select(line => (line.Label, line.Statement?.GetType(), line.At.Line))));
    Assert.That(AsmTreeText.Of(listing), Is.EqualTo(File.ReadAllText(Golden(fixture))));
  }

  /// <summary>Every fixture has its verdict, and every verdict its fixture.</summary>
  [Test]
  public void TheVerdicts_CoverTheCorpus()
    => Assert.That(Verdicts().Keys, Is.EquivalentTo(Accepted().Concat(Refused()).Concat(Files("subset"))));

}
