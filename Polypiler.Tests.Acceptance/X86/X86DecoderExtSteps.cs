using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.X86;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.X86;

/// <summary>Binds the scenarios of the string and bit-manipulation groups (#933).</summary>
[Binding, Scope(Feature = "x86 decoder, string and bit-manipulation groups")]
public sealed class X86DecoderExtSteps {

  private byte[] _bytes = [];
  private X86Features _features;
  private string[] _names = [];
  private X86DecodeResult _result = null!;
  private Result<X86Features, Diagnostic> _parsed;

  [Given("^the bytes \"([^\"]+)\" in mode protected32 with the features \"([^\"]*)\"$")]
  public void Input(string bytes, string features) {
    this._bytes = Convert.FromHexString(bytes.Replace(" ", "", StringComparison.Ordinal));
    var parsed = X86Features.Parse(features.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    Assert.That(parsed.Succeeded, Is.True);
    this._features = parsed.Value;
  }

  [Given("^the bytes \"([^\"]+)\" in mode protected32 with no features$")]
  public void InputWithoutFeatures(string bytes) => this.Input(bytes, "");

  [Given("^a manifest with cpuFeatures \"([^\"]+)\"$")]
  public void Manifest(string names) => this._names = names.Split(',');

  [When("^X86Decoder decodes one instruction$")]
  public void Decode() => this._result = new X86Decoder().Decode(this._bytes, 0x00401000, X86Mode.Protected32, this._features);

  [When("^X86Features.Parse runs$")]
  public void Parse() => this._parsed = X86Features.Parse(this._names);

  [Then("^the instruction is \"([^\"]+)\" with length (\\d+)$")]
  public void Instruction(string text, int length) {
    Assert.That(this._result.Diagnostics, Is.Empty);
    Assert.That((this._result.Instruction!.ToString(), this._result.Instruction.Length), Is.EqualTo((text, length)));
  }

  [Then("^the instruction is \"([^\"]+)\" with length (\\d+) and the F3 prefix recorded as ignored$")]
  public void IgnoredPrefix(string text, int length) {
    this.Instruction(text, length);
    Assert.That(this._result.Instruction!.Prefixes, Is.EqualTo(new X86Prefixes([0xF3]) { RepeatIgnored = true }));
  }

  [Then("^decoding fails with (PLY[0-9]+) naming \"([^\"]+)\"$")]
  public void FailsNaming(string code, string feature) {
    this.Fails(code);
    Assert.That(this._result.Diagnostics.Single().Message, Does.Contain($"'{feature}'"));
  }

  [Then("^decoding fails with (PLY[0-9]+)$")]
  public void Fails(string code) {
    Assert.That(this._result.Instruction, Is.Null);
    Assert.That(this._result.Diagnostics.Single().Code, Is.EqualTo(code));
  }

  [Then("^it fails with (PLY[0-9]+) and the message lists the known features$")]
  public void ParseFails(string code) {
    Assert.That(this._parsed.Succeeded, Is.False);
    Assert.That(this._parsed.Error!.Code, Is.EqualTo(code));
    Assert.That(this._parsed.Error.Message, Does.Contain("'bmi3'").And.Contain("popcnt, lzcnt, bmi1, bmi2, movbe"));
  }

}
