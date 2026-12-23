using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.BinaryFormats.CbmBasic;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>
/// The C64 BASIC V2 token codec against petcat of VICE (#1008), both directions on every fixture of
/// <c>tests/fixtures/retro/cbmbasic/tokens</c>: petcat's listing of the committed PRG equals the codec's,
/// and petcat's tokenization of the committed listing equals the codec's bytes and the committed PRG.
/// Both listings are compared in the normal form of <see cref="Core.Verification.Emulators.Petcat.Normalise"/>,
/// in which π is <c>{$FF}</c>, as petcat cannot tell it from the byte. The README of the fixtures names
/// what petcat does differently on purpose and what the unit tests hold instead.
/// </summary>
[TestFixture, Category("ExternalInterop"), Layer("basic")]
public sealed class CbmBasicPetcatTests {

  private const string Dialect = "c64-basic-v2";

  private static readonly string _fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "cbmbasic", "tokens");

  private static readonly string[] _names = ["graphics", "keywords", "rem-data", "spaces", "strings"];

  private static string Listing(string name) => File.ReadAllText(Path.Combine(_fixtures, name + ".txt")).ReplaceLineEndings("\n");

  private static byte[] Prg(string name) => File.ReadAllBytes(Path.Combine(_fixtures, name + ".prg"));

  /// <summary>A listing of the codec in petcat's normal form: π as its byte, each line trimmed, the empty ones left out.</summary>
  private static string Normal(string listing)
    => string.Join('\n', listing.Replace(CbmBasicTokenTable.Pi, "{$FF}", StringComparison.Ordinal).Split('\n').Select(line => line.Trim(' ')).Where(line => line.Length > 0));

  [TestCaseSource(nameof(_names))]
  public void PetcatListsAFixture_AsTheCodecDoes(string name) {
    var sink = new DiagnosticBag();
    var program = CbmBasicPrgLoader.Load(Prg(name), name + ".prg", Dialect, sink)!;
    var listed = CbmTools.Petcat().DetokenizeAsync(Prg(name), Dialect).GetAwaiter().GetResult();

    Assert.That(listed.Diagnostics, Is.Empty);
    Assert.That(Normal(CbmBasicListing.ToText(program, CbmBasicV2Dialect.Instance, sink)), Is.EqualTo(listed.Listing));
    Assert.That(sink.Items, Is.Empty);
    TestContext.Out.WriteLine(listed.Listing);
  }

  [TestCaseSource(nameof(_names))]
  public void PetcatTokenizesAFixture_AsTheCodecDoes(string name) {
    var sink = new DiagnosticBag();
    var tokenized = CbmTools.Petcat().TokenizeAsync(Listing(name), Dialect, 0x0801).GetAwaiter().GetResult();

    Assert.That(tokenized.Diagnostics, Is.Empty);
    Assert.That(Convert.ToHexString(tokenized.Prg.Span), Is.EqualTo(Convert.ToHexString(Prg(name))), "petcat's PRG is the committed one");
    var program = CbmBasicPrgLoader.Load(tokenized.Prg, name + ".prg", Dialect, sink)!;
    Assert.That(CbmBasicListing.FromText(Listing(name), CbmBasicV2Dialect.Instance, sink).Select(line => (line.Number, Convert.ToHexString(line.Content))),
      Is.EqualTo(program.Lines.Select(line => (line.Number, Convert.ToHexString(line.Content.Span)))));
    Assert.That(sink.Items, Is.Empty);
  }

}
