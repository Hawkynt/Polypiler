using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Strings;
using Polypiler.Tests.IR;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>
/// The steps of <c>tests/features/ir/ir-string.feature</c> (#379): the operations named as the issue
/// writes them, built with <see cref="EncodedStrings"/>, verified and interpreted. A type is spelled as the
/// IR writes it, <c>string&lt;utf8&gt;</c> or <c>string&lt;utf16le&gt;[unvalidated]</c>.
/// </summary>
[Binding, Scope(Feature = "Strings")]
public sealed partial class EncodedStringSteps {

  private const string TypeSpelling = @"(string<[a-z0-9]+>(?:\[unvalidated\])?)";

  private IrExpr? _text;
  private ushort[] _bytes = [];
  private (int A, int B) _scalars;
  private IrExpr? _node;
  private object? _outcome;
  private IReadOnlyList<Diagnostic> _diagnostics = [];

  [GeneratedRegex(@"^string<([a-z0-9]+)>(\[unvalidated\])?$")]
  private static partial Regex Spelled();

  /// <summary>The type an IR spelling names.</summary>
  private static IrType Parse(string spelling) {
    var match = Spelled().Match(spelling);
    var encoding = TextEncodings.Parse(match.Groups[1].Value) ?? throw new AssertionException($"'{spelling}' is no string type");
    return IrType.EncodedString(encoding, !match.Groups[2].Success);
  }

  private static int Scalar(string text) => int.Parse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  [Given("^the string \"([^\"]*)\" as " + TypeSpelling + "$")]
  public void String(string text, string type) => this._text = EncodedStrings.Text(Parse(type).Encoding!.Value, text);

  [When(@"^""StrLen\.uptr\[unit=(codeunit|scalar)\]"" is interpreted$")]
  public void Length(string unit)
    => this._outcome = EncodedStrings.Run(EncodedStrings.Length(this._text!, unit == "scalar" ? IndexUnit.Scalar : IndexUnit.CodeUnit, IrType.U64));

  [When(@"^""StrSlice\[unit=codeunit, bounds, boundary=(trap InvalidCast|allow)\] %s, (\d+), (\d+)"" is interpreted$")]
  public void Slice(string rule, long start, long length)
    => this._outcome = EncodedStrings.Outcome(EncodedStrings.Slice(this._text!, start, length, IndexUnit.CodeUnit, rule == "allow" ? SliceBoundary.Allow : SliceBoundary.Trap));

  [Then(@"^the result is (\d+)$")]
  public void Result(ulong value) => Assert.That(this._outcome, Is.EqualTo(value));

  [Then("^the outcome is the trap (InvalidCast|IndexOutOfRange)$")]
  public void Trapped(string trap) => Assert.That(this._outcome, Is.EqualTo("trap " + trap));

  [Then("^the outcome is an unvalidated string of the units ((?:[0-9A-F]{2} ?)+)$")]
  public void Unvalidated(string units) {
    Assert.That(this._outcome, Is.EqualTo(new IrText(TextEncoding.Utf8, EncodedStrings.FromHex(units.Replace(" ", "", StringComparison.Ordinal)))));
    Assert.That(EncodedStrings.Slice(this._text!, 0, 2, IndexUnit.CodeUnit, SliceBoundary.Allow).Type, Is.EqualTo(IrType.EncodedString(TextEncoding.Utf8, false)));
  }

  [Given("^the bytes ((?:[0-9A-F]{2} ?)+)$")]
  public void Bytes(string bytes) => this._bytes = EncodedStrings.FromHex(bytes.Replace(" ", "", StringComparison.Ordinal));

  [Then(@"^""StrFromUnits\." + TypeSpelling + @"\[validate trap InvalidCast\]"" gives the trap InvalidCast$")]
  public void Refused(string type)
    => Assert.That(EncodedStrings.Outcome(EncodedStrings.FromUnits(Parse(type).Encoding!.Value, UnitsPolicy.Validate, this._bytes)), Is.EqualTo("trap InvalidCast"));

  [Then(@"^""StrFromUnits\." + TypeSpelling + @"\[lossy\]"" gives the string of the scalars ((?:U\+[0-9A-F]{4,6}(?:, )?)+)$")]
  public void Replaced(string type, string scalars) {
    var encoding = Parse(type).Encoding!.Value;
    var expected = Utf.Encode(encoding, scalars.Split(", ").Select(Scalar));
    Assert.That(EncodedStrings.Run(EncodedStrings.FromUnits(encoding, UnitsPolicy.Lossy, this._bytes)), Is.EqualTo(new IrText(encoding, expected)));
  }

  [Given(@"^a = (U\+[0-9A-F]{4,6}) and b = (U\+[0-9A-F]{4,6})$")]
  public void Scalars(string a, string b) => this._scalars = (Scalar(a), Scalar(b));

  [Then(@"^""StrCmp\.i32\[ordinal\]"" of a and b as " + TypeSpelling + " is (positive|negative)$")]
  public void Ordered(string type, string sign) {
    var encoding = Parse(type).Encoding!.Value;
    IrIntrinsic Of(int scalar) => EncodedStrings.Units(encoding, true, Utf.Encode(encoding, scalar)!);
    var order = EncodedStrings.Run(EncodedStrings.Compare(Of(this._scalars.A), Of(this._scalars.B)));
    Assert.That(order, Is.EqualTo(sign == "positive" ? 1 : -1));
  }

  [Given(@"^the IR ""%c = StrConcat %a, %b"" with a of type " + TypeSpelling + " and b of type " + TypeSpelling + "$")]
  public void Concatenation(string a, string b) {
    var (left, right) = (Parse(a), Parse(b));
    this._node = new IrIntrinsic(IrIntrinsicOp.StrConcat, left, [EncodedStrings.Units(left.Encoding!.Value, left.Validated), EncodedStrings.Units(right.Encoding!.Value, right.Validated)]);
  }

  [Given(@"^the constant " + TypeSpelling + @"\(""(.*)""\)$")]
  public void Constant(string type, string body) => this._node = StringOpcodes.Literal(Parse(type), body);

  [When("^the module is verified$")]
  public void Verified() => this._diagnostics = EncodedStrings.Verify(this._node!);

  [Then(@"^verification fails with (PLY\d{4})$")]
  public void Fails(string code) => Assert.That(this._diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { code }));

  [Then(@"^verification fails with (PLY\d{4}) at code unit (\d+)$")]
  public void FailsAt(string code, int unit) {
    this.Fails(code);
    Assert.That(this._diagnostics[0].Message, Does.EndWith($" at code unit {unit}"));
  }

}
