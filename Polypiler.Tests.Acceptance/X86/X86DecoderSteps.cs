using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.X86;
using Polypiler.Core.MachineSemantics.Ports;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.X86;

/// <summary>Binds the protected32 decoder's executable feature scenarios.</summary>
[Binding, Scope(Feature = "x86 decoder integer core")]
public sealed class X86DecoderSteps {

  private readonly X86Decoder _decoder = new();
  private byte[] _bytes = [];
  private ulong _address;
  private X86DecodeResult _result = null!;
  private X86DecodeResult? _second;

  [Given("^these x86 bytes \"([^\"]+)\" at address \"([0-9A-Fa-f]+)\"$")]
  public void Input(string bytes, string address) {
    this._bytes = Convert.FromHexString(bytes.Replace(" ", "", StringComparison.Ordinal));
    this._address = ulong.Parse(address, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
  }

  [When("^the x86 decoder reads one protected32 instruction$")]
  public void Decode() => this._result = this._decoder.Decode(this._bytes, this._address, X86Mode.Protected32);

  [When("^the x86 decoder reads two protected32 instructions$")]
  public void DecodeTwo() {
    this.Decode();
    var length = this._result.Instruction!.Length;
    this._second = this._decoder.Decode(this._bytes.AsSpan(length), this._address + (uint)length, X86Mode.Protected32);
  }

  [Then("^its x86 text is \"([^\"]+)\", its length is (\\d+), and its flow is \"([^\"]+)\"$")]
  public void Check(string text, int length, string flow) {
    Assert.That(this._result.Diagnostics, Is.Empty);
    var instruction = this._result.Instruction!;
    Assert.That((instruction.ToString(), instruction.Length, instruction.Flow), Is.EqualTo((text, length, Enum.Parse<FlowKind>(flow))));
  }

  [Then("^its x86 branch target is \"([0-9A-Fa-f]+)\"$")]
  public void Branch(string target) {
    Assert.That(this._result.Diagnostics, Is.Empty);
    Assert.That(this._result.Instruction!.Target, Is.EqualTo(ulong.Parse(target, NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
  }

  [Then("^its x86 mnemonic is \"([^\"]+)\" in the group \"([^\"]+)\"$")]
  public void Group(string mnemonic, string group) {
    var instruction = this._result.Instruction!;
    Assert.That((instruction.Mnemonic.Name, instruction.Group), Is.EqualTo((mnemonic, group)));
    Assert.That(this._result.Diagnostics.Single().Code, Is.EqualTo("PLY3703"));
  }

  [Then("^x86 decoding fails with (PLY[0-9]+)$")]
  public void Refuses(string code) {
    Assert.That(this._result.Instruction, Is.Null);
    Assert.That(this._result.Diagnostics.Single().Code, Is.EqualTo(code));
  }

  [Then("^the x86 instructions are \"([^\"]+)\" with length (\\d+) and \"([^\"]+)\" with length (\\d+)$")]
  public void TwoInstructions(string first, int firstLength, string second, int secondLength) {
    var firstInstruction = this._result.Instruction!;
    var secondInstruction = this._second!.Instruction!;
    Assert.That((firstInstruction.ToString(), firstInstruction.Length, secondInstruction.ToString(), secondInstruction.Length),
      Is.EqualTo((first, firstLength, second, secondLength)));
  }

}
