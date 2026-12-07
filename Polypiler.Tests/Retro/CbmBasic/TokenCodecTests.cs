using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.BinaryFormats.CbmBasic;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling.Fuzz;

namespace Polypiler.Tests.Retro.CbmBasic;

/// <summary>
/// The C64 BASIC V2 token codec (#1008): every row of the test design, the fixtures of
/// <c>tests/fixtures/retro/cbmbasic/tokens</c> against the PRGs petcat made of them, and the fuzz target.
/// </summary>
[TestFixture]
public sealed class TokenCodecTests {

  private static readonly string _fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "cbmbasic", "tokens");

  private static ITokenizedBasicDialect Dialect => CbmBasicV2Dialect.Instance;

  private static byte[] Bytes(string hex) => Convert.FromHexString(hex.Replace(" ", "", StringComparison.Ordinal));

  private static string Hex(byte[] bytes) => Convert.ToHexString(bytes);

  private static (string Text, DiagnosticBag Sink) Listed(string hex, ushort line = 10) {
    var sink = new DiagnosticBag();
    return (string.Concat(Dialect.Detokenize(Bytes(hex), line, sink).Select(token => token.Text)), sink);
  }

  private static (byte[] Bytes, DiagnosticBag Sink) Tokenized(string text, ushort line = 10) {
    var sink = new DiagnosticBag();
    return (Dialect.Tokenize(text, line, sink), sink);
  }

  /// <summary>Test design 1, 3, 4, 7, 9, 11 and the examples of the feature: both directions, no diagnostic.</summary>
  [TestCase("99 20 22 48 49 22", "PRINT \"HI\"")]
  [TestCase("89 20 31 30", "GOTO 10")]
  [TestCase("CB 20 A4 20 31 30", "GO TO 10")]
  [TestCase("41 B2 C2 28 35 33 32 38 30 29 AA 31", "A=PEEK(53280)+1")]
  [TestCase("8F 20 50 52 49 4E 54", "REM PRINT")]
  [TestCase("83 20 50 52 49 4E 54 2C 22 41 3A 42 22 3A 99", "DATA PRINT,\"A:B\":PRINT")]
  [TestCase("41 B2 FF", "A={pi}")]
  [TestCase("99 22 93 22", "PRINT\"{$93}\"")]
  [TestCase("41 B2 42 AA 43 AC 44", "A=B+C*D")]
  [TestCase("84 31 2C 41 3A 98 31 2C 41", "INPUT#1,A:PRINT#1,A")]
  [TestCase("85 41", "INPUTA")]
  [TestCase("80", "END")]
  [TestCase("CB", "GO")]
  [TestCase("99 22 FF 22", "PRINT\"{$FF}\"")]
  [TestCase("99 22 41", "PRINT\"A")]
  [TestCase("83 3A 99", "DATA:PRINT")]
  [TestCase("83 22 3A", "DATA\":")]
  [TestCase("99 22 50 52 49 4E 54 22", "PRINT\"PRINT\"")]
  [TestCase("20 20 99 20 20 41", "  PRINT  A")]
  [TestCase("", "")]
  public void Content_ListsAndTokenizesBack(string hex, string text) {
    var (listed, listSink) = Listed(hex);
    var (bytes, tokenSink) = Tokenized(text);

    Assert.That(listed, Is.EqualTo(text));
    Assert.That(Hex(bytes), Is.EqualTo(Hex(Bytes(hex))));
    Assert.That(listSink.Items.Concat(tokenSink.Items), Is.Empty);
  }

  /// <summary>The tokens cover the content in order, each with its kind, offset, length and text.</summary>
  [Test]
  public void TheTokens_CarryTheirBoundaries() {
    var tokens = Dialect.Detokenize(Bytes("99 20 22 48 49 22 3A 8F 20 58"), 10, new DiagnosticBag());

    Assert.That(tokens, Is.EqualTo(new BasicToken[] {
      new(BasicTokenKind.Keyword, 0, 1, "PRINT"), new(BasicTokenKind.Literal, 1, 1, " "), new(BasicTokenKind.String, 2, 4, "\"HI\""),
      new(BasicTokenKind.Literal, 6, 1, ":"), new(BasicTokenKind.Keyword, 7, 1, "REM"), new(BasicTokenKind.Remark, 8, 2, " X")
    }));
    Assert.That(Dialect.Detokenize(Bytes("83 20 31 3A 41 01"), 10, new DiagnosticBag()), Is.EqualTo(new BasicToken[] {
      new(BasicTokenKind.Keyword, 0, 1, "DATA"), new(BasicTokenKind.Data, 1, 2, " 1"), new(BasicTokenKind.Literal, 3, 2, ":A"), new(BasicTokenKind.Escape, 5, 1, "{$01}")
    }));
  }

  /// <summary>Test design 7 and the feature: the first keyword in table order, also inside an identifier; <c>?</c> is <c>PRINT</c> outside literals only.</summary>
  [TestCase("FOR I=1 TOTAL", "81 20 49 B2 31 20 A4 54 41 4C")]
  [TestCase("?\"X\"", "99 22 58 22")]
  [TestCase("PRINT \"PRINT\"", "99 20 22 50 52 49 4E 54 22")]
  [TestCase("REM ?", "8F 20 3F")]
  [TestCase("DATA ?:?", "83 20 3F 3A 99")]
  [TestCase("PRINT\"?", "99 22 3F")]
  [TestCase("GOTO10", "89 31 30")]
  [TestCase("GOSUB10", "8D 31 30")]
  [TestCase("FORI=1TO10:NEXT", "81 49 B2 31 A4 31 30 3A 82")]
  [TestCase("IFA=1THEN 30", "8B 41 B2 31 A7 20 33 30")]
  [TestCase("CONT", "9A")]
  [TestCase("ST", "53 54")]
  [TestCase("{$99}X", "99 58")]
  [TestCase("{$8F}PRINT", "8F 50 52 49 4E 54")]
  [TestCase("{pi}{PI}", "FF FF")]
  public void Text_IsCrunchedAsTheRomDoes(string text, string hex) {
    var (bytes, sink) = Tokenized(text);

    Assert.That(Hex(bytes), Is.EqualTo(Hex(Bytes(hex))));
    Assert.That(sink.Items, Is.Empty);
  }

  /// <summary>Test design 5: lower-case letters are the unshifted keys, the upper-case letters of the listing, inside quotes too.</summary>
  [Test]
  public void LowerCaseText_IsFoldedToTheUnshiftedLetters() {
    Assert.That(Hex(Tokenized("print \"hi\"").Bytes), Is.EqualTo(Hex(Bytes("99 20 22 48 49 22"))));
    Assert.That(Listed("99 20 22 48 49 22").Text, Is.EqualTo("PRINT \"HI\""));
  }

  /// <summary>
  /// Content the tokenizer would read differently as text is listed with escapes, so that it tokenizes back:
  /// letters spelling a keyword, a <c>?</c>, a keyword that runs on into another, bytes above <c>$7F</c> after
  /// <c>REM</c> and in <c>DATA</c>, π in a string.
  /// </summary>
  [TestCase("50 52 49 4E 54", "PR{$49}NT")]
  [TestCase("3F", "{$3F}")]
  [TestCase("CB A4 31 30", "{$CB}TO10")]
  [TestCase("85 23", "{$85}#")]
  [TestCase("47 4F A4", "{$47}OTO")]
  [TestCase("8F 99 FF", "REM{$99}{$FF}")]
  [TestCase("83 99 3A 99", "DATA{$99}:PRINT")]
  [TestCase("41 60 7F 0D", "A{$60}{$7F}{$0D}")]
  [TestCase("FF 49", "{pi}I")]
  public void ContentThatTextWouldChange_IsEscaped(string hex, string text) {
    var (listed, sink) = Listed(hex);

    Assert.That(listed, Is.EqualTo(text));
    Assert.That(Hex(Tokenized(listed).Bytes), Is.EqualTo(Hex(Bytes(hex))));
    Assert.That(sink.Items, Is.Empty);
  }

  /// <summary>Test design 10, 13 and the feature: a byte that is no token of the dialect is reported and still listed, as an escape that tokenizes back.</summary>
  [TestCase("CC", "{$CC}", "CC")]
  [TestCase("FE 02 31", "{$FE}{$02}1", "FE")]
  public void AForeignToken_IsReportedAndEscaped(string hex, string text, string value) {
    var (listed, sink) = Listed(hex);

    Assert.That(listed, Is.EqualTo(text));
    Assert.That(sink.Items.Select(item => (item.Code, item.Message)), Is.EqualTo(new[] { ("PLY3910", $"line 10: byte ${value} is not a token of dialect 'c64-basic-v2'") }));
    Assert.That(Hex(Tokenized(listed).Bytes), Is.EqualTo(Hex(Bytes(hex))));
  }

  /// <summary>Test design 14: a character with no PETSCII code is reported and left out.</summary>
  [TestCase("PRINT \"é\"", "00E9", "99 20 22 22")]
  [TestCase("A=1~", "007E", "41 B2 31")]
  [TestCase("X\u0001", "0001", "58")]
  [TestCase("😀X", "1F600", "58")]
  public void ACharacterWithoutPetscii_IsReported(string text, string code, string hex) {
    var (bytes, sink) = Tokenized(text, 20);

    Assert.That(Hex(bytes), Is.EqualTo(Hex(Bytes(hex))));
    Assert.That(sink.Items.Select(item => (item.Code, item.Message)), Is.EqualTo(new[] { ("PLY3911", $"line 20: character U+{code} has no PETSCII code") }));
  }

  /// <summary>Test design 12 and 15: malformed escapes, the zero byte among them.</summary>
  [TestCase("A{$G1}B", "{$G1}", "expected {$XX} with two hexadecimal digits or {pi}", "41 42")]
  [TestCase("A{$1}B", "{$1}", "expected {$XX} with two hexadecimal digits or {pi}", "41 42")]
  [TestCase("A{$123}B", "{$123}", "expected {$XX} with two hexadecimal digits or {pi}", "41 42")]
  [TestCase("A{clr}B", "{clr}", "expected {$XX} with two hexadecimal digits or {pi}", "41 42")]
  [TestCase("A{$00}B", "{$00}", "a line cannot contain a zero byte", "41 42")]
  [TestCase("A{abc", "{abc", "it has no closing brace", "41")]
  public void AMalformedEscape_IsReported(string text, string escape, string why, string hex) {
    var (bytes, sink) = Tokenized(text);

    Assert.That(Hex(bytes), Is.EqualTo(Hex(Bytes(hex))));
    Assert.That(sink.Items.Select(item => (item.Code, item.Message)), Is.EqualTo(new[] { ("PLY3912", $"line 10: malformed escape '{escape}': {why}") }));
  }

  /// <summary>Escapes are read in either case.</summary>
  [Test]
  public void EscapeDigits_AreReadInEitherCase() => Assert.That(Hex(Tokenized("{$c1}{$Fa}").Bytes), Is.EqualTo("C1FA"));

  /// <summary>The listing of a program: line number, one blank, the content, a line end each.</summary>
  [Test]
  public void AProgram_IsListedLineByLine() {
    var program = new CbmBasicProgram("c64-basic-v2", 0x0801, [
      new CbmBasicLine(10, Bytes("99 20 22 48 49 22"), 0x0801, 0x080C),
      new CbmBasicLine(20, Bytes(""), 0x080C, 0x0811),
      new CbmBasicLine(30, Bytes("CC"), 0x0811, 0x0817)
    ], ReadOnlyMemory<byte>.Empty, 0x0819);
    var sink = new DiagnosticBag();

    Assert.That(CbmBasicListing.ToText(program, Dialect, sink), Is.EqualTo("10 PRINT \"HI\"\n20 \n30 {$CC}\n"));
    Assert.That(sink.Items.Select(item => item.Message), Is.EqualTo(new[] { "line 30: byte $CC is not a token of dialect 'c64-basic-v2'" }));
  }

  /// <summary>Test design 8 and 16: a listing's lines, one optional blank after the number, empty lines skipped, the number checked.</summary>
  [Test]
  public void AListing_IsTokenizedLineByLine() {
    var sink = new DiagnosticBag();
    var lines = CbmBasicListing.FromText("10 PRINT \"HI\"\r\n\n20\n30   END\n63999 GOTO 10\n0 END\n40PRINT\n", Dialect, sink);

    Assert.That(lines.Select(line => (line.Number, Hex(line.Content))), Is.EqualTo(new[] {
      ((ushort)10, "9920224849 22".Replace(" ", "", StringComparison.Ordinal)), ((ushort)20, ""), ((ushort)30, "202080"), ((ushort)63999, "89203130"), ((ushort)0, "80"), ((ushort)40, "99")
    }));
    Assert.That(sink.Items, Is.Empty);
  }

  [TestCase("PRINT", 1)]
  [TestCase("10 END\n64000 END", 2)]
  [TestCase("10 END\n\n123456 END", 3)]
  [TestCase(" 10 END", 1)]
  public void AListingLineWithoutAValidNumber_IsReportedAndLeftOut(string listing, int line) {
    var sink = new DiagnosticBag();
    var lines = CbmBasicListing.FromText(listing, Dialect, sink);

    Assert.That(lines.Select(item => item.Number), Is.EqualTo(listing.StartsWith("10", StringComparison.Ordinal) ? new ushort[] { 10 } : []));
    Assert.That(sink.Items.Select(item => (item.Code, item.Message)), Is.EqualTo(new[] { ("PLY3913", $"listing line {line}: expected a line number from 0 to 63999") }));
  }

  /// <summary>Test design 2 and the fixtures: each listing tokenizes to the PRG petcat made of it, and the PRG lists as the listing.</summary>
  [TestCase("keywords")]
  [TestCase("strings")]
  [TestCase("rem-data")]
  [TestCase("spaces")]
  [TestCase("graphics")]
  public void AFixture_AgreesWithThePrgOfPetcat(string name) {
    var listing = File.ReadAllText(Path.Combine(_fixtures, name + ".txt"));
    var sink = new DiagnosticBag();
    var program = CbmBasicPrgLoader.Load(File.ReadAllBytes(Path.Combine(_fixtures, name + ".prg")), name + ".prg", null, sink)!;

    Assert.That(CbmBasicListing.FromText(listing, Dialect, sink).Select(line => (line.Number, Hex(line.Content))),
      Is.EqualTo(program.Lines.Select(line => (line.Number, Hex(line.Content.ToArray())))));
    Assert.That(CbmBasicListing.ToText(program, Dialect, sink), Is.EqualTo(listing.ReplaceLineEndings("\n")));
    Assert.That(sink.Items, Is.Empty);
  }

  /// <summary>Every token value of the dialect is in the <c>keywords</c> fixture: 77 of 77.</summary>
  [Test]
  public void TheKeywordsFixture_HoldsEveryToken() {
    var program = CbmBasicPrgLoader.Load(File.ReadAllBytes(Path.Combine(_fixtures, "keywords.prg")), "keywords.prg", null, new DiagnosticBag())!;
    var used = program.Lines.SelectMany(line => line.Content.ToArray()).Where(value => value >= 0x80).ToHashSet();

    Assert.That(used.Order(), Is.EqualTo(CbmBasicV2Dialect.Table.Keywords.Select(keyword => keyword.Value).Order()));
  }

  /// <summary>The token table of the dialect, as <c>spec/binary/c64-basic-v2/tokens.yaml</c> states it.</summary>
  [Test]
  public void TheTable_IsTheRomTable() {
    var table = CbmBasicV2Dialect.Table;

    Assert.That((table.Dialect, table.Keywords.Count, Dialect.Id), Is.EqualTo(("c64-basic-v2", 77, "c64-basic-v2")));
    Assert.That((table.Keywords[0], table.Keywords[75], table.Keywords[76]), Is.EqualTo((new BasicKeyword(0x80, "END"), new BasicKeyword(0xCB, "GO"), new BasicKeyword(0xFF, "{pi}"))));
    Assert.That((table.Remark, table.Data, table.Print), Is.EqualTo(((byte)0x8F, (byte)0x83, (byte)0x99)));
    Assert.That(Enumerable.Range(0xCC, 0x33).Select(value => table.Keyword((byte)value)), Is.All.Null);
    Assert.That(table.Keywords.Select(keyword => keyword.Value), Is.EqualTo(Enumerable.Range(0x80, 76).Select(value => (byte)value).Append((byte)0xFF)));
  }

  /// <summary>Test design 17: 10 000 random contents without zero bytes, seed 3910, round trip exactly or report only <c>PLY3910</c>.</summary>
  [Test]
  public void RandomContent_RoundTripsExactly() {
    var random = new Random(3910);
    var target = new CbmBasicTokensFuzzTarget();
    for (var index = 0; index < 10_000; ++index) {
      var content = new byte[random.Next(0, 80)];
      random.NextBytes(content);
      Assert.DoesNotThrow(() => target.Execute(content), Convert.ToHexString(content));
    }

    Assert.That(target.Id, Is.EqualTo("cbmbasic-tokens"));
  }

  [Test]
  public void TheFuzzCheck_RefusesAChangedRoundTrip() {
    var foreign = Diagnostic.Create(CbmBasicDiagnostics.NotAToken, null, 10, "CC", "c64-basic-v2");
    var other = Diagnostic.Create(CbmBasicDiagnostics.NoPetscii, null, 10, "00E9");

    Assert.DoesNotThrow(() => CbmBasicTokensFuzzTarget.Check([0xCC], [0xCC], [foreign]));
    Assert.Throws<InvalidOperationException>(() => CbmBasicTokensFuzzTarget.Check([0x41], [0x41], [other]));
    Assert.Throws<InvalidOperationException>(() => CbmBasicTokensFuzzTarget.Check([0x41], [0x42], []));
    Assert.Throws<ArgumentNullException>(() => CbmBasicTokensFuzzTarget.Check(null!, [], []));
    Assert.Throws<ArgumentNullException>(() => CbmBasicTokensFuzzTarget.Check([], null!, []));
    Assert.Throws<ArgumentNullException>(() => CbmBasicTokensFuzzTarget.Check([], [], null!));
  }

  [Test]
  public void TheArguments_AreChecked() {
    var sink = new DiagnosticBag();
    var program = new CbmBasicProgram("c64-basic-v2", 0x0801, ImmutableArray<CbmBasicLine>.Empty, ReadOnlyMemory<byte>.Empty, 0x0803);

    Assert.That(() => Dialect.Detokenize([], 10, null!), Throws.ArgumentNullException);
    Assert.That(() => Dialect.Tokenize(null!, 10, sink), Throws.ArgumentNullException);
    Assert.That(() => Dialect.Tokenize("", 10, null!), Throws.ArgumentNullException);
    Assert.That(() => CbmBasicListing.ToText(null!, Dialect, sink), Throws.ArgumentNullException);
    Assert.That(() => CbmBasicListing.ToText(program, null!, sink), Throws.ArgumentNullException);
    Assert.That(() => CbmBasicListing.ToText(program, Dialect, null!), Throws.ArgumentNullException);
    Assert.That(() => CbmBasicListing.FromText(null!, Dialect, sink), Throws.ArgumentNullException);
    Assert.That(() => CbmBasicListing.FromText("", null!, sink), Throws.ArgumentNullException);
    Assert.That(() => CbmBasicListing.FromText("", Dialect, null!), Throws.ArgumentNullException);
    Assert.That(() => CbmBasicTokenTable.Read(null!), Throws.ArgumentNullException);
  }

}
