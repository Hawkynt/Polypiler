using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.BinaryFormats.CbmBasic;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>
/// The steps of <c>tests/features/retro/fmt-cbmbasic-tokens.feature</c>: the token codec of the dialect
/// <c>c64-basic-v2</c> on the content bytes and listing lines the scenarios give. A text in a step may
/// hold the other kind of quote, so it is matched up to the last quote of its kind.
/// </summary>
[Binding, Scope(Feature = "C64 BASIC V2 token codec")]
public sealed class CbmBasicTokenSteps {

  private const string Text = "([\"'].*[\"'])";

  private const string Hex = "\"([0-9A-F ]*)\"";

  private readonly DiagnosticBag _sink = new();
  private ITokenizedBasicDialect _dialect = CbmBasicV2Dialect.Instance;
  private ushort _line = 10;
  private byte[] _content = [];
  private string _listing = "";
  private byte[] _bytes = [];

  private static byte[] Bytes(string hex) => Convert.FromHexString(hex.Replace(" ", "", StringComparison.Ordinal));

  private static string Unquoted(string text) => text[1..^1];

  private static string Listed(ITokenizedBasicDialect dialect, ushort line, byte[] content, IDiagnosticSink sink)
    => $"{line} {string.Concat(dialect.Detokenize(content, line, sink).Select(token => token.Text))}";

  private byte[] Tokenize(string listing) {
    var lines = CbmBasicListing.FromText(listing, this._dialect, this._sink);
    Assert.That(lines.Select(item => item.Number), Is.EqualTo(new[] { this._line }), listing);
    return lines[0].Content;
  }

  [Given("^the content bytes " + Hex + " of line (\\d+) in dialect \"([a-z0-9-]+)\"$")]
  public void ContentOfLine(string hex, ushort line, string dialect) {
    Assert.That(dialect, Is.EqualTo(CbmBasicV2Dialect.Instance.Id));
    (this._content, this._line, this._dialect) = (Bytes(hex), line, CbmBasicV2Dialect.Instance);
  }

  [Given("^the content bytes " + Hex + "$")]
  public void Content(string hex) => this._content = Bytes(hex);

  [When("^they are detokenized$")]
  public void Detokenize() => this._listing = Listed(this._dialect, this._line, this._content, this._sink);

  [When("^the listing line " + Text + " is tokenized$")]
  public void TokenizeLine(string listing) => this._bytes = this.Tokenize(Unquoted(listing));

  [Then("^the listing line is " + Text + "$")]
  public void ListingLine(string listing) {
    Assert.That(this._listing, Is.EqualTo(Unquoted(listing)));
    Assert.That(this._sink.Items, Is.Empty);
  }

  [Then("^tokenizing " + Text + " yields the bytes " + Hex + "$")]
  public void TokenizingYields(string listing, string hex) {
    Assert.That(Convert.ToHexString(this.Tokenize(Unquoted(listing))), Is.EqualTo(Convert.ToHexString(Bytes(hex))));
    Assert.That(this._sink.Items, Is.Empty);
  }

  [Then("^tokenizing that line yields the bytes " + Hex + "$")]
  public void TokenizingThatLineYields(string hex) => Assert.That(Convert.ToHexString(this.Tokenize(this._listing)), Is.EqualTo(Convert.ToHexString(Bytes(hex))));

  [Then("^the bytes are " + Hex + "$")]
  public void BytesAre(string hex) {
    Assert.That(Convert.ToHexString(this._bytes), Is.EqualTo(Convert.ToHexString(Bytes(hex))));
    Assert.That(this._sink.Items, Is.Empty);
  }

  [Then("^detokenizing those bytes gives " + Text + "$")]
  public void DetokenizingGives(string listing) => Assert.That(Listed(this._dialect, this._line, this._bytes, this._sink), Is.EqualTo(Unquoted(listing)));

  [Then("^the diagnostic (PLY\\d{4}) is reported with " + Text + "$")]
  public void Reported(string code, string message)
    => Assert.That(this._sink.Items, Has.Some.Matches<Diagnostic>(item => item.Code == code && item.Message.Contains(Unquoted(message), StringComparison.Ordinal)), string.Join("; ", this._sink.Items));

}
