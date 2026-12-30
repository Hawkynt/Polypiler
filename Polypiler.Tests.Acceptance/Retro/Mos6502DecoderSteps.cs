using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.BinaryFormats.Mos6502;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics.Mos6502;
using Polypiler.Core.MachineSemantics.Profiles;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>
/// The steps of <c>tests/features/retro/isa-6502-decode.feature</c> (#1018): bytes placed in a
/// <see cref="MachineImage"/> under the <c>mos6502-bare</c> profile and decoded by <see cref="Mos6502Decoder"/>.
/// </summary>
[Binding, Scope(Feature = "MOS 6502 instruction decoder")]
public sealed class Mos6502DecoderSteps {

  private static readonly string _fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "mos6502");

  private readonly Mos6502Decoder _decoder = new();
  private readonly DiagnosticBag _sink = new();
  private MachineImage? _image;
  private Mos6502Instruction? _instruction;
  private IReadOnlyList<Mos6502Instruction> _swept = [];

  private static ushort Address(string text) => ushort.Parse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  private void Place(ushort address, byte[] bytes) {
    var profile = MachineProfiles.BuiltIn("mos6502-bare");
    var source = new SourceArtifact("Hawkynt/Polypiler", "HEAD", "tests/features/retro/isa-6502-decode.feature", Convert.ToHexStringLower(SHA256.HashData(bytes)), "mos6502");
    this._image = new(profile, [new ImageSegment(address, bytes, source)]);
  }

  [Given("^an image with the bytes \"([0-9A-F ]+)\" at address (0x[0-9A-F]{4})$")]
  public void Bytes(string bytes, string address) => this.Place(Address(address), Convert.FromHexString(bytes.Replace(" ", "", StringComparison.Ordinal)));

  [Given("^an image whose last two bytes are \"([0-9A-F]{2}) ([0-9A-F]{2})\" at address (0x[0-9A-F]{4})$")]
  public void LastTwoBytes(string first, string second, string address) {
    this.Bytes($"{first} {second}", address);
    Assert.That(this._image!.ByteAt(Address(address) + 2UL), Is.Null);
  }

  [Given("^the image of \"([^\"]+)\" at (0x[0-9A-F]{4})$")]
  public void Fixture(string name, string address) => this.Place(Address(address), File.ReadAllBytes(Path.Combine(_fixtures, name)));

  [When("^the instruction at (0x[0-9A-F]{4}) is decoded$")]
  public void Decode(string address) => this._instruction = this._decoder.Decode(this._image!, Address(address), this._sink);

  [When("^the range (0x[0-9A-F]{4}) to (0x[0-9A-F]{4}) is swept$")]
  public void Sweep(string start, string end) => this._swept = this._decoder.Sweep(this._image!, Address(start), Address(end), this._sink);

  [Then("^the mnemonic is ([A-Z]{3}), the mode is (\\w+), the operand is (0x[0-9A-F]{4}) and the length is (\\d)$")]
  public void Decoded(string mnemonic, string mode, string operand, int length) {
    Assert.That(this._sink.Items, Is.Empty, string.Join("; ", this._sink.Items));
    var instruction = this._instruction!.Value;
    Assert.That((instruction.Mnemonic.ToString(), instruction.Mode.ToString(), instruction.Operand, (int)instruction.Length), Is.EqualTo((mnemonic, mode, Address(operand), length)));
  }

  [Then("^the mnemonic is ([A-Z]{3}) and the branch target is (0x[0-9A-F]{4})$")]
  public void Branch(string mnemonic, string target) {
    var instruction = this._instruction!.Value;
    Assert.That((instruction.Mnemonic.ToString(), instruction.BranchTarget), Is.EqualTo((mnemonic, (ushort?)Address(target))));
  }

  [Then("^(\\d+) instructions are returned$")]
  public void Count(int count) {
    Assert.That(this._sink.Items, Is.Empty, string.Join("; ", this._sink.Items));
    Assert.That(this._swept, Has.Count.EqualTo(count));
  }

  [Then("^line (\\d+) of the disassembly text is \"([^\"]+)\"$")]
  public void Line(int line, string text) => Assert.That(DisassemblyFormatter.Format(this._swept[line - 1], this._image!), Is.EqualTo(text));

  [Then("^the diagnostic (PLY\\d{4}) is reported with \"([^\"]+)\"$")]
  public void Reported(string code, string message) {
    var diagnostic = this._sink.Items.Single();
    Assert.That((diagnostic.Code, diagnostic.Message), Is.EqualTo((code, message)));
  }

  [Then("^no instruction is returned$")]
  public void Nothing() => Assert.That(this._instruction, Is.Null);

}
