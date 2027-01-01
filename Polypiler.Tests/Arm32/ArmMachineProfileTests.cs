using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Core.MachineSemantics;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Arm32;

/// <summary>Checks the ARM profile: the core registers, the APSR flags and the AAPCS stack model with the return address in LR.</summary>
[TestFixture]
public sealed class ArmMachineProfileTests {

  private static string Source => Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "machine", "arm32.yaml");

  [Test]
  public void TheProfileDeclaresItsRegistersFlagsAndStack() {
    var profile = IsaProfile.Load(Source);
    Assert.That((profile.Id, profile.AddressBits, profile.ByteOrder, profile.InterruptVectors), Is.EqualTo(("arm32", 32, ByteOrder.Little, (int?)null)));
    Assert.That(profile.Stack, Is.EqualTo(new IsaStackLayout("sp", null, true, 4, 0, null) { ReturnAddressRegister = "lr", AlignmentBytes = 8 }));
    foreach (var name in new[] { "r0", "r12", "sp", "lr", "pc", "apsr" })
      Assert.That((profile.Register(name)!.Bits, profile.Register(name)!.IsRoot), Is.EqualTo((32, true)), name);
    foreach (var (flag, bit) in new[] { ("n", 31), ("z", 30), ("c", 29), ("v", 28) })
      Assert.That((profile.Flag(flag)!.Register, profile.Flag(flag)!.Bit), Is.EqualTo(("apsr", bit)));
    Assert.That(profile.Validate(), Is.Empty);
  }

  [TestCase("returnAddress: {register: lr}", "returnAddress: {register: lr, stackOffset: 0}", "exactly one")]
  [TestCase("returnAddress: {register: lr}", "returnAddress: {}", "exactly one")]
  [TestCase("returnAddress: {register: lr}", "returnAddress: {register: [lr]}", "stack.returnAddress.register")]
  [TestCase("alignmentBytes: 8", "alignmentBytes: -8", "stack.alignmentBytes")]
  [TestCase("returnAddress: {register: lr}", "returnAddress: {register: r13x}", "return address register 'r13x'")]
  [TestCase("alignmentBytes: 8", "alignmentBytes: 0", "alignment must be positive")]
  public void AReturnAddressIsAtAnOffsetOrInARootRegister(string original, string replacement, string message) {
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
    var profile = ProfileLoader.Parse(Edit("    alignmentBytes: 8\n", ""));
    Assert.That(profile.Stack!.AlignmentBytes, Is.Null);
  }

  private static string Edit(string original, string replacement) {
    var text = File.ReadAllText(Source);
    Assert.That(text, Does.Contain(original));
    return text.Replace(original, replacement, StringComparison.Ordinal);
  }

}
