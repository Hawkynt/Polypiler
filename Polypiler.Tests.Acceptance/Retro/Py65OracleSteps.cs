using System;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics;
using Polypiler.Core.MachineSemantics.Profiles;
using Polypiler.Core.MachineSemantics.Tracing;
using Polypiler.Core.Verification.Emulators;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tests.Verification.Running.Support;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>The py65 oracle on this host, the fixtures of <c>tests/fixtures/retro/mos6502/oracle/</c> and the 6502 profile.</summary>
internal static class Py65Testing {

  /// <summary>The fixtures of the oracle.</summary>
  public static string Fixtures { get; } = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "mos6502", "oracle");

  /// <summary>The single-step sample py65 is checked against.</summary>
  public static string Sample { get; } = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "singlestep", "mos6502.json");

  /// <summary>The profile the vector files are read against, <c>spec/machine/mos6502.yaml</c>.</summary>
  public static IsaProfile Profile { get; } = new MachineProfileCatalog([Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "machine")]).Find(Py65Oracle.IsaName)!;

  /// <summary>The oracle on the runner of this host, checked against the single-step sample before its first run.</summary>
  public static Py65Oracle Oracle(MachineProfile? platform = null)
    => new(new CrossLanguageRunner(RunnerTesting.Host, RunnerTesting.Toolchains), platform) { SelfCheckSample = Sample };

  /// <summary>A vector file of the fixtures.</summary>
  public static MachineVectorFile Vectors(string name) => MachineVectorFile.Load(Path.Combine(Fixtures, name), Profile);

  /// <summary>An image at <c>$C000</c>, entered there.</summary>
  public static EmulatorProgram Program(byte[] image) => new(image, 0xC000, 0xC000, Py65Oracle.Mode);

  /// <summary>A vector file with one vector from the default state - SP <c>$FF</c>, I set - observing A and every event but memory writes.</summary>
  public static MachineVectorFile OneVector(long maxCycles = 1000, MachineSnapshot? initial = null) {
    var start = initial ?? new MachineSnapshot(ImmutableDictionary<string, ulong>.Empty.Add("SP", 0xFF), ImmutableDictionary<string, bool?>.Empty.Add("I", true), []);
    var observe = new TraceProjection(["A"], [], [], [TraceEvent.ExternalKind, TraceEvent.DeviceKind, TraceEvent.TrapKind, TraceEvent.ReturnKind], false, TraceMode.Semantic);
    var expected = new ObservableTrace(MachineSnapshot.Empty, [], TraceOutcome.Returned);
    return new("retro/mos6502/inline", Py65Oracle.IsaName, new("reference-run", Py65Oracle.ProducerName, "the scenario"), observe, new(maxCycles, null), [new MachineVector("v", null, start, expected)]);
  }

  /// <summary>Ends the test as inconclusive, or as failed in CI, unless py65 is at its pinned version.</summary>
  public static void Require() => new RequiresToolchainAttribute(Py65Oracle.Toolchain).Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));

  /// <summary>Hex bytes separated by spaces.</summary>
  public static byte[] Bytes(string hex) => Convert.FromHexString(hex.Replace(" ", "", StringComparison.Ordinal));

  /// <summary>A number written as <c>0x…</c>.</summary>
  public static ulong Number(string hex) => ulong.Parse(hex.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

}

/// <summary>The steps of <c>tests/features/retro/isa-6502-oracle.feature</c>: py65 itself, on the fixtures.</summary>
[Binding, Scope(Feature = "MOS 6502 emulator oracle")]
public sealed class Py65OracleSteps {

  private MachineVectorFile? _vectors;
  private EmulatorProgram? _program;
  private MachineProfile? _platform;
  private ObservableTrace? _trace;
  private readonly DiagnosticBag _sink = new();

  private ObservableTrace Trace => this._trace ?? throw new InvalidOperationException("nothing was run: " + string.Join("; ", this._sink.Items));

  /// <summary>Every scenario starts py65: without it at its pin the scenario is inconclusive, in CI a failure.</summary>
  [BeforeScenario]
  public static void RequirePy65() => Py65Testing.Require();

  [Given("^the machine vector file " + StepText.Quoted + " with the vector " + StepText.Quoted + " and the image " + StepText.Quoted + " loaded at (0x[0-9A-F]+) with entry (0x[0-9A-F]+)$")]
  public void VectorFile(string file, string vector, string image, string load, string entry) {
    this._vectors = Py65Testing.Vectors(file);
    Assert.That(this._vectors.Vectors.Select(candidate => candidate.Name), Is.EqualTo(new[] { vector }));
    this._program = new(File.ReadAllBytes(Path.Combine(Py65Testing.Fixtures, image)), Py65Testing.Number(load), Py65Testing.Number(entry), Py65Oracle.Mode);
  }

  [Given("^the image " + StepText.Quoted + " at 0xC000 and the platform profile " + StepText.Quoted + ", whose external " + StepText.Quoted + " at (0x[0-9A-F]+) reads (\\w+)$")]
  public void ImageWithPlatform(string hex, string platform, string symbol, string address, string reads) {
    this._platform = MachineProfiles.BuiltIn(platform);
    var routine = this._platform.Externals.Single(external => external.Name == symbol);
    Assert.That((routine.Address, routine.Reads), Is.EqualTo(((ushort)Py65Testing.Number(address), reads)));
    this.Image(hex);
  }

  [Given("^the image " + StepText.Quoted + " at 0xC000 and a vector file with limits.maxCycles (\\d+)$")]
  public void ImageWithLimit(string hex, long limit) {
    this._program = Py65Testing.Program(Py65Testing.Bytes(hex));
    this._vectors = Py65Testing.OneVector(limit);
  }

  [Given("^the image " + StepText.Quoted + " at 0xC000$")]
  public void Image(string hex) => this.ImageWithLimit(hex, 1000);

  [Given("^the vector " + StepText.Quoted + " with the expected register (\\w+) = (0x[0-9A-F]+)$")]
  public void ChangedExpectation(string vector, string register, string value) {
    this.VectorFile("sum8.mvec.json", vector, "sum8.bin", "0xC000", "0xC000");
    var file = this._vectors!;
    var original = file.Vectors.Single();
    var expected = original.Expected with { Final = original.Expected.Final with { Registers = original.Expected.Final.Registers.SetItem(register, Py65Testing.Number(value)) } };
    this._vectors = new(file.Fixture, file.Isa, file.Provenance, file.Observe, file.Limits, [original with { Expected = expected }]);
  }

  [Given("^a vector whose initial register (\\w+) is (0x[0-9A-F]+)$")]
  public void InitialRegister(string register, string value) {
    this._program = Py65Testing.Program([0x60]);
    this._vectors = Py65Testing.OneVector(initial: new(ImmutableDictionary<string, ulong>.Empty.Add(register, Py65Testing.Number(value)), ImmutableDictionary<string, bool?>.Empty, []));
  }

  [When("^the py65 oracle runs it$")]
  [When("^the oracle's trace is compared with the expectation$")]
  public void Runs() => this._trace = Py65Testing.Oracle(this._platform).Run(this._vectors!, this._program!, this._sink).SingleOrDefault();

  [Then("^the outcome is (\\w+)$")]
  public void OutcomeIs(TraceOutcome outcome) => Assert.That(this.Trace.Outcome, Is.EqualTo(outcome));

  [Then("^the final registers are A = (0x[0-9A-F]+), Y = (0x[0-9A-F]+) and SP = (0x[0-9A-F]+) and the flags Z and C are true$")]
  public void FinalRegisters(string a, string y, string sp) {
    var final = this.Trace.Final;
    Assert.That((final.Registers["A"], final.Registers["Y"], final.Registers["SP"], final.Flags["Z"], final.Flags["C"]),
      Is.EqualTo((Py65Testing.Number(a), Py65Testing.Number(y), Py65Testing.Number(sp), (bool?)true, (bool?)true)));
  }

  [Then("^the observed memory at (0x[0-9A-F]+) is " + StepText.Quoted + "$")]
  public void ObservedMemory(string address, string hex) => Assert.That(this.Trace.Final.ByteAt(Py65Testing.Number(address)), Is.EqualTo(Py65Testing.Bytes(hex)[0]));

  [Then("^the memory-write events are exactly one write of " + StepText.Quoted + " to (0x[0-9A-F]+)$")]
  public void OneWrite(string hex, string address)
    => Assert.That(this.Trace.Events.OfType<MemoryWrite>(), Is.EqualTo(new[] { new MemoryWrite(Py65Testing.Number(address), [.. Py65Testing.Bytes(hex)]) }));

  [Then("^the trace's cycle count is (\\d+)$")]
  public void Cycles(long cycles) => Assert.That(this.Trace.Cycles, Is.EqualTo(cycles));

  [Then("^the events are an external call of " + StepText.Quoted + " with the argument (0x[0-9A-F]+) followed by the return$")]
  public void ExternalThenReturn(string symbol, string argument)
    => Assert.That(TraceComparer.Observed(this.Trace, this._vectors!.Observe), Is.EqualTo(new TraceEvent[] { new ExternalCall(symbol, null, [Py65Testing.Number(argument)], null), new Return(null) }));

  [Then("^comparing it with an expectation of outcome " + StepText.Quoted + " reports (PLY\\d+) with " + StepText.Quoted + "$")]
  public void ComparedWithOutcome(string outcome, string code, string text) {
    Assert.That(outcome, Is.EqualTo(TraceComparer.Name(TraceOutcome.Returned)));
    var expected = this.Trace with { Outcome = TraceOutcome.Returned };
    var diagnostic = TraceComparer.ToDiagnostic(this._vectors!.Fixture, "v", TraceComparer.Compare(expected, this.Trace, this._vectors.Observe));
    Assert.Multiple(() => {
      Assert.That(diagnostic.Code, Is.EqualTo(code));
      Assert.That(diagnostic.Message, Does.Contain(text));
    });
  }

  [Then("^the outcome is Trapped with a trap event of kind " + StepText.Quoted + " at (0x[0-9A-F]+)$")]
  public void Trapped(string kind, string at) {
    Assert.That(this.Trace.Outcome, Is.EqualTo(TraceOutcome.Trapped));
    Assert.That(this.Trace.Events, Is.EqualTo(new TraceEvent[] { new Trap(kind, null, Py65Testing.Number(at)) }));
  }

  [Then("^the diagnostic (PLY\\d+) is reported with " + StepText.Quoted + "$")]
  public void Reported(string code, string text) {
    if (this._trace is { } trace) {
      var vector = this._vectors!.Vectors.Single();
      this._sink.Report(TraceComparer.ToDiagnostic(this._vectors.Fixture, vector.Name, TraceComparer.Compare(vector.Expected, trace, this._vectors.Observe)));
    }

    Assert.That(this._sink.Items.Where(item => item.Code == code).Select(item => item.Message), Has.Some.Contains(text), string.Join("; ", this._sink.Items));
  }

}
