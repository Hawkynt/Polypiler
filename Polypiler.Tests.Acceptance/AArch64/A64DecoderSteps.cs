using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.AArch64.Decoding;
using Polypiler.Core.MachineSemantics;
using Polypiler.Core.MachineSemantics.Ports;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.AArch64;

/// <summary>Binds the A64 decoder's executable feature scenarios.</summary>
[Binding, Scope(Feature = "A64 decoder integer core")]
public sealed class A64DecoderSteps {

  private readonly A64Decoder _decoder = new();
  private byte[] _bytes = [];
  private ulong _address;
  private A64DecodeResult _result = null!;

  [Given("^the A64 word \"([0-9A-Fa-f]{8})\" at address \"([0-9A-Fa-f]+)\"$")]
  public void Word(string word, string address) {
    this._bytes = BitConverter.GetBytes(uint.Parse(word, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    if (!BitConverter.IsLittleEndian)
      Array.Reverse(this._bytes);
    this._address = ulong.Parse(address, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
  }

  [Given("^the A64 bytes \"([^\"]+)\" at address \"([0-9A-Fa-f]+)\"$")]
  public void Bytes(string bytes, string address) {
    this._bytes = Convert.FromHexString(bytes.Replace(" ", "", StringComparison.Ordinal));
    this._address = ulong.Parse(address, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
  }

  [When("^the A64 decoder reads it$")]
  public void Decode() => this._result = this._decoder.Decode(this._bytes, this._address);

  [When("^the A64 decoder reads it with the features \"([^\"]*)\"$")]
  public void DecodeWith(string features) =>
    this._result = this._decoder.Decode(this._bytes, this._address, features == "crc" ? A64Features.Crc : A64Features.None);

  [When("^the A64 decoder reads it in the mode \"([^\"]+)\"$")]
  public void DecodeIn(string mode) => this._result = this._decoder.Decode(this._bytes, this._address, mode, ByteOrder.Little);

  [Then("^its A64 text is \"([^\"]+)\", its canonical mnemonic is \"([^\"]+)\", and its flow is \"([^\"]+)\"$")]
  public void Check(string text, string mnemonic, string flow) {
    Assert.That(this._result.Diagnostics, Is.Empty);
    var instruction = this._result.Instruction!;
    Assert.That((instruction.Alias, instruction.Mnemonic, instruction.Flow),
      Is.EqualTo((text, Enum.Parse<A64Mnemonic>(mnemonic), Enum.Parse<FlowKind>(flow))));
  }

  [Then("^its A64 branch target is \"([0-9A-Fa-f]+)\"$")]
  public void Branch(string target) {
    Assert.That(this._result.Diagnostics, Is.Empty);
    Assert.That(this._result.Instruction!.Target, Is.EqualTo(ulong.Parse(target, NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
  }

  [Then("^it is kept opaque in the group \"([^\"]+)\" with the text \"([^\"]+)\"$")]
  public void Opaque(string group, string text) {
    var instruction = this._result.Instruction!;
    Assert.That((instruction.Group, instruction.Alias), Is.EqualTo((group, text)));
    Assert.That(this._result.Diagnostics.Single().Code, Is.EqualTo("PLY3852"));
  }

  [Then("^A64 decoding fails with (PLY[0-9]+)$")]
  public void Refuses(string code) {
    Assert.That(this._result.Instruction, Is.Null);
    Assert.That(this._result.Diagnostics.Single().Code, Is.EqualTo(code));
  }

}
