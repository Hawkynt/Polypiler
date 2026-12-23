using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Arm32.Decoding;
using Polypiler.Core.MachineSemantics.Ports;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Arm32;

/// <summary>Binds the A32 decoder's executable feature scenarios.</summary>
[Binding, Scope(Feature = "ARM (A32) decoder")]
public sealed class A32DecoderSteps {

  private readonly ArmDecoder _decoder = new();
  private byte[] _bytes = [];
  private ulong _address;
  private ArmMode _mode;
  private ArmDecodeResult _result = null!;

  [Given("^the word 0x([0-9A-Fa-f]{8}) at address 0x([0-9A-Fa-f]+) in mode (arm|thumb)$")]
  public void WordAt(string word, string address, string mode) {
    this.Word(word, mode);
    this._address = ulong.Parse(address, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
  }

  [Given("^the word 0x([0-9A-Fa-f]{8}) in mode (arm|thumb)$")]
  public void Word(string word, string mode) {
    var value = uint.Parse(word, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    this._bytes = [(byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)];
    this._mode = Enum.Parse<ArmMode>(mode, ignoreCase: true);
  }

  [Given("^the bytes \"([^\"]+)\" in mode (arm|thumb)$")]
  public void Bytes(string bytes, string mode) {
    this._bytes = Convert.FromHexString(bytes.Replace(" ", "", StringComparison.Ordinal));
    this._mode = Enum.Parse<ArmMode>(mode, ignoreCase: true);
  }

  [When("^ArmDecoder decodes (?:it|them)$")]
  public void Decode() => this._result = this._decoder.Decode(this._bytes, this._address, this._mode, ArmFeatures.None);

  [Then("^the instruction is \"([^\"]+)\"$")]
  public void Text(string text) {
    Assert.That(this._result.Diagnostics, Is.Empty);
    Assert.That(this._result.Instruction!.ToString(), Is.EqualTo(text));
  }

  [Then("^the instruction is a (\\w+) with target 0x([0-9A-Fa-f]+)$")]
  public void Branch(string flow, string target) {
    Assert.That(this._result.Diagnostics, Is.Empty);
    Assert.That((this._result.Instruction!.Flow, this._result.Instruction.Target),
      Is.EqualTo((Enum.Parse<FlowKind>(flow), (ulong?)ulong.Parse(target, NumberStyles.HexNumber, CultureInfo.InvariantCulture))));
  }

  [Then("^decoding fails with (PLY[0-9]{4})$")]
  public void Refuses(string code) {
    Assert.That(this._result.Instruction, Is.Null);
    Assert.That(this._result.Diagnostics.Single().Code, Is.EqualTo(code));
  }

  [Then("^the group is \"([^\"]+)\" and the lifter will keep it opaque with (PLY[0-9]{4})$")]
  public void Opaque(string group, string code) {
    Assert.That((this._result.Instruction!.Group, this._result.Instruction.Mnemonic), Is.EqualTo((group, ArmMnemonic.Opaque)));
    Assert.That(this._result.Diagnostics.Single().Code, Is.EqualTo(code));
  }

  [Then("^decoding fails with (PLY[0-9]{4}) reporting ([0-9]+) of ([0-9]+) bytes$")]
  public void Truncated(string code, int count, int length) {
    this.Refuses(code);
    Assert.That(this._result.Diagnostics.Single().Message, Does.Contain($"({count} of {length} byte(s))"));
  }

}
