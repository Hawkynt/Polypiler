using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.BinaryFormats.Mos6502;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics.Profiles;
using Polypiler.Core.MachineSemantics.Z80;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>
/// The steps of <c>tests/features/retro/isa-z80-decode.feature</c> (#1052): bytes placed in a
/// <see cref="MachineImage"/> under the <c>z80-bare</c> profile and decoded by <see cref="Z80Decoder"/>.
/// </summary>
[Binding, Scope(Feature = "Z80 instruction decoder")]
public sealed class Z80DecoderSteps {

  private readonly Z80Decoder _decoder = new();
  private readonly DiagnosticBag _sink = new();
  private MachineImage? _image;
  private Z80Instruction? _instruction;

  private static ushort Address(string text) => ushort.Parse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  [Given("^an image with the bytes \"([0-9A-F ]+)\" at (0x[0-9A-F]{4})$")]
  public void Bytes(string bytes, string address) {
    var content = Convert.FromHexString(bytes.Replace(" ", "", StringComparison.Ordinal));
    var source = new SourceArtifact("Hawkynt/Polypiler", "HEAD", "tests/features/retro/isa-z80-decode.feature", Convert.ToHexStringLower(SHA256.HashData(content)), "z80");
    this._image = new(MachineProfiles.BuiltIn("z80-bare"), [new ImageSegment(Address(address), content, source)]);
  }

  [Given("^an image whose last two bytes are \"([0-9A-F]{2}) ([0-9A-F]{2})\" at (0x[0-9A-F]{4})$")]
  public void LastTwoBytes(string first, string second, string address) {
    this.Bytes($"{first} {second}", address);
    Assert.That(this._image!.ByteAt(Address(address) + 2UL), Is.Null);
  }

  [When("^the instruction at (0x[0-9A-F]{4}) is decoded$")]
  public void Decode(string address) => this._instruction = this._decoder.Decode(this._image!, Address(address), this._sink);

  [Then("^the text is \"([^\"]+)\" and the length is (\\d)$")]
  public void Decoded(string text, int length) {
    Assert.That(this._sink.Items, Is.Empty, string.Join("; ", this._sink.Items));
    var instruction = this._instruction!.Value;
    Assert.That((Z80Formatter.Format(instruction), instruction.Length), Is.EqualTo((text, length)));
  }

  [Then("^the diagnostic (PLY\\d{4}) is reported$")]
  public void Reported(string code) {
    Assert.That(this._instruction, Is.Null);
    Assert.That(this._sink.Items.Single().Code, Is.EqualTo(code));
  }

  [Then("^the diagnostic (PLY\\d{4}) is reported with \"([^\"]+)\"$")]
  public void ReportedWith(string code, string message) {
    Assert.That(this._instruction, Is.Null);
    var diagnostic = this._sink.Items.Single();
    Assert.That((diagnostic.Code, diagnostic.Message), Is.EqualTo((code, message)));
  }

}
