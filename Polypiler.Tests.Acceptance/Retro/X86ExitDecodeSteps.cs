using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.BinaryFormats;
using Polypiler.Core.MachineSemantics;
using Polypiler.Core.MachineSemantics.X86.RealMode;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Retro;

[Binding, Scope(Feature = "Decode the 8086 DOS exit instructions")]
public sealed class X86ExitDecodeSteps {

  private readonly DiagnosticBag _diagnostics = new();
  private readonly X86RealModeDecoder _decoder = new();
  private BinaryImage _image = null!;
  private X86Instruction? _first;
  private X86Instruction? _second;

  [Given("the pinned five-byte DOS exit program at 0100:0100")]
  public void PinnedExitProgram() {
    var path = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "batch", "dos622", "PLYRC.COM");
    var bytes = File.ReadAllBytes(path);
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(bytes)), Is.EqualTo("ef892afebf7fabb6142f6f024536a9c51bc48f3b2158a060c7ba1eae0dcaa956"));
    this.SetImage(bytes);
  }

  [Given("the single byte CD at 0100:0100")]
  public void TruncatedInterrupt() => this.SetImage([0xcd]);

  [When("its first and second instructions are decoded")]
  public void DecodePair() {
    this.DecodeOne();
    this._second = this._decoder.Decode(this._image, 0x0100, (ushort)(0x0100 + this._first!.Value.Bytes.Length), this._diagnostics);
  }

  [When("an instruction there is decoded")]
  public void DecodeOne() => this._first = this._decoder.Decode(this._image, 0x0100, 0x0100, this._diagnostics);

  [Then("^the instructions are \"([^\"]+)\" and \"([^\"]+)\"$")]
  public void TextMatches(string first, string second) {
    Assert.That(this._diagnostics.Items, Is.Empty);
    Assert.That(NasmFormatter.Format(this._first!.Value), Is.EqualTo(first));
    Assert.That(NasmFormatter.Format(this._second!.Value), Is.EqualTo(second));
  }

  [Then("^their lengths are ([0-9]+) and ([0-9]+) bytes$")]
  public void LengthsMatch(int first, int second)
    => Assert.That((this._first!.Value.Bytes.Length, this._second!.Value.Bytes.Length), Is.EqualTo((first, second)));

  [Then("^decoding reports \"([^\"]+)\" with one byte read$")]
  public void ReportsTruncation(string code) {
    Assert.That(this._first, Is.Null);
    var diagnostic = this._diagnostics.Items.Single();
    Assert.That(diagnostic.Code, Is.EqualTo(code));
    Assert.That(diagnostic.Message, Is.EqualTo("0100:0100: instruction is truncated after 1 byte(s)"));
  }

  private void SetImage(byte[] bytes)
    => this._image = new("raw", "i8086", "real16", ByteOrder.Little, [new("code", 0x1100, bytes, (ulong)bytes.Length, true, false, true)], [], [], [], [0x1100]);

}
