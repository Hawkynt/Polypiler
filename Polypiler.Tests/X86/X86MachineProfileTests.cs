using System.IO;
using NUnit.Framework;
using Polypiler.Core.MachineSemantics;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.X86;

/// <summary>Checks the protected32 profile supplied to boundary discovery and lifting.</summary>
[TestFixture]
public sealed class X86MachineProfileTests {

  private static string Source => Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "machine", "x86.yaml");

  [Test]
  public void Protected32DeclaresItsRegistersFlagsAndStack() {
    var profile = IsaProfile.Load(Source);
    Assert.That((profile.Id, profile.AddressBits, profile.ByteOrder, profile.InterruptVectors),
      Is.EqualTo(("x86", 32, ByteOrder.Little, (int?)256)));
    Assert.That(profile.Stack, Is.EqualTo(new IsaStackLayout("esp", "ebp", true, 4, 0, 0)));
    var ah = profile.Register("ah")!;
    Assert.That((profile.Root(ah).Name, profile.OffsetInRoot(ah), ah.Bits, profile.ReplacesRoot(ah)), Is.EqualTo(("eax", 8, 8, false)));
    Assert.That((profile.Flag("df")!.Register, profile.Flag("df")!.Bit), Is.EqualTo(("eflags", 10)));
    Assert.That(profile.Validate(), Is.Empty);
  }

  [TestCase("pointer: esp", "pointer: eax", "stack pointer")]
  [TestCase("framePointer: ebp", "framePointer: bp", "frame pointer")]
  [TestCase("direction: down", "direction: sideways", "stack.direction")]
  [TestCase("slotBytes: 4", "slotBytes: 0", "stack slot")]
  [TestCase("redZoneBytes: 0", "redZoneBytes: -1", "stack.redZoneBytes")]
  [TestCase("stackOffset: 0", "stackOffset: 99999999999", "stack.stackOffset")]
  public void AStackLayoutMustNameRegistersAndUseValidSizes(string original, string replacement, string message) {
    var text = File.ReadAllText(Source).Replace(original, replacement, System.StringComparison.Ordinal);
    var error = Assert.Throws<MachineException>(() => ProfileLoader.Parse(text));
    Assert.That(error!.Message, Does.Contain(message));
  }

}
