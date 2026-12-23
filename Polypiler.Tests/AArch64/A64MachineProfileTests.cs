using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Core.MachineSemantics;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.AArch64;

/// <summary>Checks the AArch64 profile: the X and W registers, NZCV and the AAPCS64 stack model.</summary>
[TestFixture]
public sealed class A64MachineProfileTests {

  private static string Source => Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "machine", "aarch64.yaml");

  [Test]
  public void TheProfileDeclaresItsRegistersFlagsAndStack() {
    var profile = IsaProfile.Load(Source);
    Assert.That((profile.Id, profile.AddressBits, profile.ByteOrder), Is.EqualTo(("aarch64", 64, ByteOrder.Little)));
    Assert.That(profile.Stack, Is.EqualTo(new IsaStackLayout("sp", "x29", true, 8, 0, null) { ReturnAddressRegister = "x30", AlignmentBytes = 16 }));
    var w5 = profile.Register("w5")!;
    Assert.That((profile.Root(w5).Name, profile.OffsetInRoot(w5), w5.Bits, profile.ReplacesRoot(w5)), Is.EqualTo(("x5", 0, 32, true)));
    Assert.That(profile.Root(profile.Register("wsp")!).Name, Is.EqualTo("sp"));
    Assert.That(profile.Register("xzr"), Is.Null);
    foreach (var (flag, bit) in new[] { ("n", 31), ("z", 30), ("c", 29), ("v", 28) })
      Assert.That((profile.Flag(flag)!.Register, profile.Flag(flag)!.Bit), Is.EqualTo(("nzcv", bit)));
    Assert.That(profile.Validate(), Is.Empty);
  }

  [TestCase("returnAddress: {register: x30}", "returnAddress: {register: x30, stackOffset: 0}", "exactly one")]
  [TestCase("returnAddress: {register: x30}", "returnAddress: {}", "exactly one")]
  [TestCase("returnAddress: {register: x30}", "returnAddress: {register: [x30]}", "stack.returnAddress.register")]
  [TestCase("alignmentBytes: 16", "alignmentBytes: -16", "stack.alignmentBytes")]
  public void AReturnAddressIsAtAnOffsetOrInARegister(string original, string replacement, string message) {
    var error = Assert.Throws<MachineException>(() => ProfileLoader.Parse(Edit(original, replacement)));
    Assert.That(error!.Message, Does.Contain(message));
  }

  [TestCase("returnAddress: {register: x30}", "returnAddress: {register: w30}", "return address register 'w30'")]
  [TestCase("returnAddress: {register: x30}", "returnAddress: {register: x31}", "return address register 'x31'")]
  [TestCase("alignmentBytes: 16", "alignmentBytes: 0", "alignment must be positive")]
  public void AValidatedStackNamesARootLinkRegisterAndAPositiveAlignment(string original, string replacement, string message) {
    var error = Assert.Throws<MachineException>(() => ProfileLoader.Parse(Edit(original, replacement)));
    Assert.That(error!.Message, Does.Contain(message));
  }

  [Test]
  public void ARecordWithBothOrNeitherReturnAddressIsInvalid() {
    var profile = IsaProfile.Load(Source);
    var both = profile with { Stack = profile.Stack! with { ReturnAddressOffset = 0 } };
    var neither = profile with { Stack = profile.Stack! with { ReturnAddressRegister = null } };
    Assert.That(both.Validate()[0].Message, Does.Contain("not both or neither"));
    Assert.That(neither.Validate()[0].Message, Does.Contain("not both or neither"));
  }

  [Test]
  public void AProfileWithoutAnAlignmentRecordsNone() {
    var profile = ProfileLoader.Parse(Edit("    alignmentBytes: 16\n", ""));
    Assert.That(profile.Stack!.AlignmentBytes, Is.Null);
  }

  private static string Edit(string original, string replacement) {
    var text = File.ReadAllText(Source);
    Assert.That(text, Does.Contain(original));
    return text.Replace(original, replacement, StringComparison.Ordinal);
  }

}
