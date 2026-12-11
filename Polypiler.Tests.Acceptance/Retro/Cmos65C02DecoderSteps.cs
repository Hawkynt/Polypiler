using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.BinaryFormats.Mos6502;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics.Mos6502;
using Polypiler.Core.MachineSemantics.Profiles;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>
/// The steps of <c>tests/features/retro/isa-65c02-decode.feature</c> (#1029): bytes placed in a
/// <see cref="MachineImage"/> and decoded by the <see cref="Cmos65C02Decoder"/> of the named variant.
/// </summary>
[Binding, Scope(Feature = "65C02 decoder variants")]
public sealed class Cmos65C02DecoderSteps {

  private const ushort Origin = 0xC000;

  private readonly DiagnosticBag _sink = new();
  private MachineImage? _image;
  private string _variant = "";
  private Mos6502Instruction? _instruction;
  private Mos6502Instruction?[] _results = [];

  private static ushort Address(string text) => ushort.Parse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  private static Cmos65C02Decoder Decoder(string variant) => new(variant switch {
    Cmos65C02Decoder.Synertek => Cpu65C02Variant.Synertek,
    Cmos65C02Decoder.Rockwell => Cpu65C02Variant.Rockwell,
    Cmos65C02Decoder.Wdc => Cpu65C02Variant.Wdc,
    _ => throw new ArgumentException($"no 65C02 variant '{variant}'", nameof(variant))
  });

  private void Place(ushort address, string bytes) {
    var content = Convert.FromHexString(bytes.Replace(" ", "", StringComparison.Ordinal));
    var source = new SourceArtifact("Hawkynt/Polypiler", "HEAD", "tests/features/retro/isa-65c02-decode.feature", Convert.ToHexStringLower(SHA256.HashData(content)), "mos6502");
    this._image = new(MachineProfiles.BuiltIn("mos6502-bare"), [new ImageSegment(address, content, source)]);
  }

  [Given("^an image with the bytes \"([0-9A-F ]+)\" at (0x[0-9A-F]{4}) and the CPU variant \"(\\w+)\"$")]
  public void Bytes(string bytes, string address, string variant) {
    this.Place(Address(address), bytes);
    this._variant = variant;
  }

  [Given("^an image with the byte \"([0-9A-F]{2})\" at (0x[0-9A-F]{4})$")]
  public void Byte(string value, string address) => this.Place(Address(address), value);

  [Given("^an image whose last two bytes are \"([0-9A-F]{2} [0-9A-F]{2})\" and the CPU variant \"(\\w+)\"$")]
  public void LastTwoBytes(string bytes, string variant) {
    this.Bytes(bytes, "0xC000", variant);
    Assert.That(this._image!.ByteAt(Origin + 2UL), Is.Null);
  }

  [When("^the instruction at (0x[0-9A-F]{4}) is decoded$")]
  public void Decode(string address) => this._instruction = Decoder(this._variant).Decode(this._image!, Address(address), this._sink);

  [When("^the instruction is decoded$")]
  public void DecodeFirst() => this._instruction = Decoder(this._variant).Decode(this._image!, Origin, this._sink);

  [When("^it is decoded with \"(\\w+)\" and with \"(\\w+)\"$")]
  public void DecodeWithBoth(string first, string second)
    => this._results = [Decoder(first).Decode(this._image!, Origin, this._sink), Decoder(second).Decode(this._image!, Origin, this._sink)];

  [Then("^the text is \"([^\"]+)\" and the length is (\\d)$")]
  public void Text(string text, int length) {
    Assert.That(this._sink.Items, Is.Empty, string.Join("; ", this._sink.Items));
    var instruction = this._instruction!.Value;
    Assert.That((DisassemblyFormatter.Operation(instruction), (int)instruction.Length, instruction.Reserved), Is.EqualTo((text, length, false)));
  }

  [Then("^the mnemonic is ([A-Z]{3}), the length is (\\d) and the instruction is marked reserved$")]
  public void Reserved(string mnemonic, int length) {
    var instruction = this._instruction!.Value;
    Assert.That((instruction.Mnemonic.ToString(), (int)instruction.Length, instruction.Reserved), Is.EqualTo((mnemonic, length, true)));
  }

  [Then("^the diagnostic (PLY\\d{4}) is reported as a warning$")]
  public void Warning(string code) {
    var diagnostic = this._sink.Items.Single();
    Assert.That((diagnostic.Code, diagnostic.Severity, diagnostic.Message), Is.EqualTo((code, DiagnosticSeverity.Warning, "$C000: opcode $0F is a reserved 1-byte NOP on synertek65c02")));
  }

  [Then("^the first result is ([A-Z]{3}) and the second is a reserved NOP$")]
  public void FirstAndSecond(string mnemonic) {
    Assert.That((this._results[0]!.Value.Mnemonic.ToString(), this._results[0]!.Value.Reserved), Is.EqualTo((mnemonic, false)));
    Assert.That((this._results[1]!.Value.Mnemonic, this._results[1]!.Value.Reserved, (int)this._results[1]!.Value.Length), Is.EqualTo((Mnemonic.NOP, true, 1)));
    Assert.That(this._sink.Items.Select(item => (item.Code, item.Severity)), Is.EqualTo(new[] { ("PLY3460", DiagnosticSeverity.Warning) }));
  }

  [Then("^the diagnostic (PLY\\d{4}) is reported with \"([^\"]+)\"$")]
  public void Reported(string code, string message) {
    var diagnostic = this._sink.Items.Single();
    Assert.That((diagnostic.Code, diagnostic.Message), Is.EqualTo((code, "$C000: " + message)));
    Assert.That(this._instruction, Is.Null);
  }

}
