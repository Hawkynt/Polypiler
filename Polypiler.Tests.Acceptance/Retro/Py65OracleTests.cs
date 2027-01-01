using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics.Profiles;
using Polypiler.Core.MachineSemantics.Tracing;
using Polypiler.Core.Verification.Emulators;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>
/// The py65 oracle on real 6502 code (#1023), the rows of the test design the scenarios do not cover:
/// py65 against the published single-step sample, every fixture's expectation, both outcomes of a trap,
/// the cycle limit on and just below the routine's cycles, external calls with and without arguments,
/// device traces, projections and an image that covers the default stop address.
/// </summary>
[TestFixture, Category("ExternalInterop"), Layer("pyperl")]
[RequiresToolchain(Py65Oracle.Toolchain)]
public sealed class Py65OracleTests {

  private static ObservableTrace Run(MachineVectorFile vectors, EmulatorProgram program, MachineProfile? platform = null) {
    var sink = new DiagnosticBag();
    var traces = Py65Testing.Oracle(platform).Run(vectors, program, sink);
    Assert.That(sink.Items, Is.Empty, string.Join("; ", sink.Items));
    return traces.Single();
  }

  private static EmulatorProgram Image(string name) => Py65Testing.Program(File.ReadAllBytes(Path.Combine(Py65Testing.Fixtures, name)));

  /// <summary>Test design 2: py65 agrees with every case of the sample, registers, memory and cycles.</summary>
  [Test]
  public async Task Py65_AgreesWithTheSingleStepSample() {
    var problems = await Py65Testing.Oracle().SelfCheckAsync(Py65Testing.Sample);
    Assert.That(problems, Is.Empty, string.Join("; ", problems));
  }

  /// <summary>Test design 1, 3, 4: every fixture's trace is its expectation under its own projection.</summary>
  [TestCase("sum8", null)]
  [TestCase("loop-forever", null)]
  [TestCase("illegal", null)]
  [TestCase("extcall", "c64")]
  public void EveryFixture_MatchesItsExpectation(string name, string? platform) {
    var vectors = Py65Testing.Vectors(name + ".mvec.json");
    var trace = Run(vectors, Image(name + ".bin"), platform is null ? null : MachineProfiles.BuiltIn(platform));
    var vector = vectors.Vectors.Single();
    Assert.That(TraceComparer.Compare(vector.Expected, trace, vectors.Observe), Is.EqualTo(TraceDiff.Same));
  }

  /// <summary>Test design 8: a limit of exactly the routine's 72 cycles returns, one less does not.</summary>
  [TestCase(72, TraceOutcome.Returned)]
  [TestCase(71, TraceOutcome.BudgetExceeded)]
  public void TheCycleLimit_IsHeldExactly(long limit, TraceOutcome outcome) {
    var file = Py65Testing.Vectors("sum8.mvec.json");
    var limited = new MachineVectorFile(file.Fixture, file.Isa, file.Provenance, file.Observe, new(limit, null), file.Vectors);
    Assert.That(Run(limited, Image("sum8.bin")).Outcome, Is.EqualTo(outcome));
  }

  /// <summary>Test design 3: BRK is a breakpoint trap where it stands.</summary>
  [Test]
  public void Brk_IsABreakpointTrap() {
    var trace = Run(Py65Testing.OneVector(), Py65Testing.Program([0xEA, 0x00]));
    Assert.That((trace.Outcome, trace.Events.Single()), Is.EqualTo((TraceOutcome.Trapped, (TraceEvent)new Trap("breakpoint", null, 0xC001))));
  }

  /// <summary>Test design 4 and 5: an external that reads nothing has no argument; a store to <c>$D020</c> is one device write.</summary>
  [Test]
  public void ExternalsAndDevices_AreRecorded() {
    var program = Py65Testing.Program([0x20, 0xE4, 0xFF, 0xA9, 0x06, 0x8D, 0x20, 0xD0, 0x60]);
    var trace = Run(Py65Testing.OneVector(), program, MachineProfiles.BuiltIn("c64"));
    Assert.That(TraceComparer.Observed(trace, Py65Testing.OneVector().Observe), Is.EqualTo(new TraceEvent[] {
      new ExternalCall("GETIN", null, [], null), new DeviceAccess("mmio", 0xD020, 8, true, 0x06), new Return(null)
    }));
  }

  /// <summary>Test design 6: only what a projection observes is compared - a raw projection sees the stack writes of a JSR, a semantic one does not.</summary>
  [Test]
  public void OnlyTheProjection_IsCompared() {
    var trace = Run(Py65Testing.OneVector(), Py65Testing.Program([0x20, 0x04, 0xC0, 0x60, 0x60]));
    var semantic = Py65Testing.OneVector().Observe;
    var raw = semantic with { EventKinds = [.. semantic.EventKinds, TraceEvent.MemoryWriteKind], Mode = TraceMode.Raw };
    var registersOnly = semantic with { EventKinds = [] };
    var expected = new ObservableTrace(trace.Final, [new Return(null)], TraceOutcome.Returned);
    Assert.Multiple(() => {
      Assert.That(TraceComparer.Compare(expected, trace, semantic).Equal, Is.True);
      Assert.That(TraceComparer.Compare(expected with { Events = [] }, trace, registersOnly).Equal, Is.True);
      Assert.That(TraceComparer.Compare(expected, trace, raw).Equal, Is.False, "the JSR's two stack writes are memory-write events");
    });
  }

  /// <summary>Test design 11: an image that covers <c>$FFF8</c> returns to an address outside it.</summary>
  [Test]
  public void AnImageOverTheStopAddress_ReturnsOutsideIt() {
    var image = new byte[16];
    image[0] = 0xA9;
    image[1] = 0x2A;
    image[2] = 0x60;
    var trace = Run(Py65Testing.OneVector(), new EmulatorProgram(image, 0xFFF0, 0xFFF0, Py65Oracle.Mode));
    Assert.That((trace.Outcome, trace.Final.Registers["A"], trace.Final.Registers["PC"]), Is.EqualTo((TraceOutcome.Returned, 0x2AUL, 0xFFEFUL)));
  }

  /// <summary>Test design 10: SP 1 leaves exactly the room for the return address and runs.</summary>
  [Test]
  public void AStackPointerOfOne_Runs() {
    var initial = new MachineSnapshot(ImmutableDictionary<string, ulong>.Empty.Add("SP", 1), ImmutableDictionary<string, bool?>.Empty, []);
    Assert.That(Run(Py65Testing.OneVector(initial: initial), Py65Testing.Program([0x60])).Outcome, Is.EqualTo(TraceOutcome.Returned));
  }

}
