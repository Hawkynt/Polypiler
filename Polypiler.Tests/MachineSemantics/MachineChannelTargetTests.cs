using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics;
using Polypiler.Core.MachineSemantics.Regions;
using Polypiler.Tests.MachineSemantics.Support;

namespace Polypiler.Tests.MachineSemantics;

/// <summary>
/// The table from MachineIR's effect channels to the targets of the IR's effects (ADR 0012 §5, #146): one
/// row per channel, a memory-mapped device volatile, a write into code a barrier, and no channel without a row.
/// </summary>
[TestFixture]
public sealed class MachineChannelTargetTests {

  private static IEnumerable<TestCaseData> Rows() {
    static IrPlace Resource(IrResourceKind kind, string? identity = null) => IrResources.Of(kind, identity);
    yield return new TestCaseData("Memory:buf", true, new MachineChannelTarget(new IrPlace(IrPlaceKind.Local, "buf"))).SetName("Row_AProvenLocalAllocationIsALocal");
    yield return new TestCaseData("Memory:ram", false, new MachineChannelTarget(Resource(IrResourceKind.Memory, "ram"))).SetName("Row_ASharedRangeIsMemory");
    yield return new TestCaseData("Memory:ext.dst", false, new MachineChannelTarget(Resource(IrResourceKind.Memory, "ext.dst"))).SetName("Row_ACallerBufferIsMemory");
    yield return new TestCaseData("Memory.Unknown", false, new MachineChannelTarget(Resource(IrResourceKind.Memory, IrResources.UnknownMemory))).SetName("Row_UnknownMemory");
    yield return new TestCaseData("Device:mmio.vga", false, new MachineChannelTarget(Resource(IrResourceKind.Device, "mmio.vga"), IsVolatile: true)).SetName("Row_AMemoryMappedRangeIsAVolatileDevice");
    yield return new TestCaseData("Device:*", false, new MachineChannelTarget(Resource(IrResourceKind.Device, IrResources.AnyDevice), IsVolatile: true)).SetName("Row_EveryDevice");
    yield return new TestCaseData("Device:screen", false, new MachineChannelTarget(Resource(IrResourceKind.Device, "screen"), IsVolatile: true)).SetName("Row_AServiceDevice");
    yield return new TestCaseData("Device:console", false, new MachineChannelTarget(Resource(IrResourceKind.ConsoleOut))).SetName("Row_TheConsoleIsStandardOutput");
    yield return new TestCaseData("Memory.ExecutableWrite:code", false, new MachineChannelTarget(Resource(IrResourceKind.Memory, "code"), IsBarrier: true)).SetName("Row_AWriteIntoCodeIsABarrier");
    yield return new TestCaseData("Runtime.State:dos", false, new MachineChannelTarget(Resource(IrResourceKind.Process))).SetName("Row_RuntimeStateIsTheProcess");
    yield return new TestCaseData("Machine.Registers:test-m32/r0", false, new MachineChannelTarget(new IrPlace(IrPlaceKind.Machine, "Registers:test-m32/r0"))).SetName("Row_ARegisterIsStateOfTheMachine");
    yield return new TestCaseData("Machine.Flags:test-m32/c", false, new MachineChannelTarget(new IrPlace(IrPlaceKind.Machine, "Flags:test-m32/c"))).SetName("Row_AFlagIsStateOfTheMachine");
    yield return new TestCaseData("Trap", false, new MachineChannelTarget(null, Traps: true)).SetName("Row_ATrapIsNoStorage");
  }

  /// <summary>Test design 13: each channel maps to its row.</summary>
  [TestCaseSource(nameof(Rows))]
  public void EachChannel_MapsToItsRow(string channel, bool isLocal, MachineChannelTarget expected)
    => Assert.That(MachineChannelTargets.Of(channel, isLocal), Is.EqualTo(expected));

  [TestCase("Port:0x60")]
  [TestCase("Memory:")]
  [TestCase("Device:")]
  [TestCase("Runtime.State:")]
  [TestCase("Machine.Registers:")]
  [TestCase("Machine.Flags:")]
  [TestCase("Memory.ExecutableWrite:")]
  public void AChannelWithoutARow_IsRefused(string channel)
    => Assert.That(() => MachineChannelTargets.Of(channel), Throws.ArgumentException.With.Message.Contains($"'{channel}' has no target"));

  [Test]
  public void NoChannel_IsRefused() => Assert.That(() => MachineChannelTargets.Of(null!), Throws.ArgumentNullException);

  /// <summary>Test design 13: every channel the effects of MachineIR and the region classifier produce has a row.</summary>
  [Test]
  public void EveryChannelMachineIrProduces_HasARow() {
    var module = MachineTesting.Parse("machine test-m32\n\n@f {\nentry:\n  %l = Load.u8 0x1000\n  Store.u8 0x1000, %l\n  MachineTrap[kind=undefined-instruction, vector=6, resumes=false, id=t]\n}\n");
    var channels = module.Functions[0].Blocks[0].Instructions.Select(instruction => MachineEffects.Of(instruction, module.Profile!))
      .SelectMany(effect => effect.Reads.Concat(effect.Writes))
      .Concat([MemoryChannels.Unknown, MemoryChannels.Device("vga"), MemoryChannels.ExecutableWrite("code"), MemoryChannels.Memory("ram"), MemoryChannels.External("dst"), MemoryChannels.Runtime("dos")])
      .Concat(RegionFixtures.Files().SelectMany(file => RegionFixtures.Load(file).Expected).SelectMany(expected => expected.Channels))
      .Distinct().ToList();
    Assert.That(channels, Has.Some.StartsWith("Machine.Registers:").And.Some.StartsWith("Machine.Flags:").And.Some.EqualTo(MachineEffects.Trap).And.Some.EqualTo(MachineEffects.AnyDevice));
    foreach (var channel in channels)
      Assert.That(() => MachineChannelTargets.Of(channel), Throws.Nothing, channel);
  }

}
