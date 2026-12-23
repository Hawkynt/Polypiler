using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics;
using Polypiler.Core.MachineSemantics.Profiles;
using Polypiler.Core.MachineSemantics.Tracing;
using Polypiler.Core.Verification.Emulators;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.MachineSemantics.Support;
using Polypiler.Tests.Verification.Oracles.Support;

namespace Polypiler.Tests.Verification.Emulators;

/// <summary>
/// The py65 oracle without the emulator (#1023): the request the driver reads, the stop address, the
/// refusals (PLY3450), the parsing of the driver's output and every way a run can fail (PLY0050), the
/// self-check, the verification oracle and the registry. A scripted runner stands in for the driver;
/// its output lines are what the driver printed for the fixtures under py65 1.2.0.
/// </summary>
[TestFixture]
public sealed class Py65RequestTests {

  private static readonly string _fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "mos6502", "oracle");

  internal const string Sum8Line = """{"name":"four-bytes","outcome":"returned","registers":{"a":5,"x":0,"y":4,"sp":255,"p":55,"pc":65528},"cycles":72,"events":[{"kind":"memory-write","address":254,"value":5},{"kind":"return"}],"memory":[{"address":254,"hex":"05"}]}""";

  private const string ExternalLine = """{"name":"chrout-a","outcome":"returned","registers":{"a":65,"x":0,"y":0,"sp":255,"p":52,"pc":65528},"cycles":14,"events":[{"kind":"external","symbol":"CHROUT","arguments":[65]},{"kind":"device","address":53280,"write":true,"value":65},{"kind":"return"}],"memory":[]}""";

  private static IsaProfile Profile => MachineTesting.Profile("mos6502");

  private static MachineVectorFile Vectors(string name) => MachineVectorFile.Load(Path.Combine(_fixtures, name + ".mvec.json"), Profile);

  private static EmulatorProgram Program(string name, string mode = Py65Oracle.Mode)
    => new(File.ReadAllBytes(Path.Combine(_fixtures, name + ".bin")), 0xC000, 0xC000, mode);

  private static JsonElement Request(MachineVectorFile vectors, EmulatorProgram program, MachineProfile? platform = null)
    => JsonDocument.Parse(Py65Oracle.Request(vectors, program, platform)).RootElement;

  private static MachineVectorFile With(MachineVectorFile file, MachineSnapshot initial)
    => new(file.Fixture, file.Isa, file.Provenance, file.Observe, file.Limits, [file.Vectors[0] with { Initial = initial }]);

  private static (ImmutableArray<ObservableTrace> Traces, string[] Diagnostics, OracleTesting.ScriptedRunner Runner) Run(MachineVectorFile vectors, EmulatorProgram program, params RunResult[] results) {
    var runner = new OracleTesting.ScriptedRunner(results);
    var sink = new DiagnosticBag();
    var traces = new Py65Oracle(runner).Run(vectors, program, sink);
    return (traces, [.. sink.Items.Select(item => item.ToString())], runner);
  }

  private static RunResult Printed(params string[] lines) => OracleTesting.Run(RunOutcome.Completed, 0, string.Join('\n', lines) + "\n");

  // ---- the request ----

  [Test]
  public void TheRequest_HoldsTheImagePlaceTheStopAndTheInitialState() {
    var request = Request(Vectors("sum8"), Program("sum8"));
    var vector = request.GetProperty("vectors")[0];
    Assert.Multiple(() => {
      Assert.That((request.GetProperty("load").GetInt32(), request.GetProperty("entry").GetInt32(), request.GetProperty("stop").GetInt32()), Is.EqualTo((0xC000, 0xC000, 0xFFF8)));
      Assert.That(request.GetProperty("maxCycles").GetInt64(), Is.EqualTo(100000));
      Assert.That(request.GetProperty("externals").GetArrayLength() + request.GetProperty("mmio").GetArrayLength(), Is.Zero, "without a platform nothing is external and nothing is a device");
      Assert.That(request.GetProperty("observe")[0].GetRawText(), Is.EqualTo("""{"address":254,"length":1}"""));
      Assert.That(vector.GetProperty("name").GetString(), Is.EqualTo("four-bytes"));
      Assert.That(vector.GetProperty("registers").GetRawText(), Is.EqualTo("""{"a":0,"x":0,"y":0,"sp":255,"p":36}"""), "I set, bit 5 on");
      Assert.That(vector.GetProperty("memory").GetRawText(), Is.EqualTo("""[{"address":251,"hex":"002004"},{"address":8192,"hex":"010203FF"}]"""));
    });
  }

  [Test]
  public void ThePlatform_GivesTheExternalsAndTheDevices() {
    var request = Request(Vectors("extcall"), Program("extcall"), MachineProfiles.BuiltIn("c64"));
    Assert.Multiple(() => {
      Assert.That(request.GetProperty("externals").EnumerateArray().Select(routine => routine.GetProperty("name").GetString()), Does.Contain("CHROUT"));
      var chrout = request.GetProperty("externals").EnumerateArray().First(routine => routine.GetProperty("name").GetString() == "CHROUT");
      Assert.That(chrout.GetRawText(), Is.EqualTo("""{"name":"CHROUT","address":65490,"reads":["a"]}"""));
      Assert.That(request.GetProperty("mmio").GetRawText(), Is.EqualTo("""[{"start":53248,"end":57343}]"""));
    });
  }

  /// <summary>Registers a vector leaves out start at 0, SP at <c>$FF</c>.</summary>
  [Test]
  public void MissingRegisters_HaveTheirDefaults() {
    var request = Request(With(Vectors("sum8"), MachineSnapshot.Empty), Program("sum8"));
    Assert.That(request.GetProperty("vectors")[0].GetProperty("registers").GetRawText(), Is.EqualTo("""{"a":0,"x":0,"y":0,"sp":255,"p":32}"""));
  }

  [Test]
  public void AFileWithoutACycleLimit_RunsWithoutOne() {
    var file = Vectors("sum8");
    var unlimited = new MachineVectorFile(file.Fixture, file.Isa, file.Provenance, file.Observe, null, file.Vectors);
    Assert.That(Request(unlimited, Program("sum8")).GetProperty("maxCycles").ValueKind, Is.EqualTo(JsonValueKind.Null));
  }

  [Test]
  public void TheStatus_ComesFromPOrFromTheFlags() {
    var flags = ImmutableDictionary<string, bool?>.Empty.Add("N", true).Add("C", true).Add("Z", null).Add("V", false);
    Assert.Multiple(() => {
      Assert.That(Py65Oracle.Status(MachineSnapshot.Empty), Is.EqualTo(0x20UL));
      Assert.That(Py65Oracle.Status(MachineSnapshot.Empty with { Flags = flags }), Is.EqualTo(0xA1UL));
      Assert.That(Py65Oracle.Status(MachineSnapshot.Empty with { Registers = ImmutableDictionary<string, ulong>.Empty.Add("P", 0x03), Flags = flags }), Is.EqualTo(0x23UL), "P wins over the flags");
    });
  }

  [TestCase("A", "a")]
  [TestCase("none", "")]
  [TestCase("A,X", "a x")]
  [TestCase("A X Y", "a x y")]
  [TestCase("SP", "")]
  public void TheRegistersAnExternalReads_AreThoseTheDriverKnows(string reads, string expected)
    => Assert.That(string.Join(' ', Py65Oracle.Reads(reads)), Is.EqualTo(expected));

  /// <summary>Test design 11: the stop address moves out of an image that covers it.</summary>
  [TestCase(0xC000, 14, 0xFFF8)]
  [TestCase(0xFFF0, 8, 0xFFF8)]
  [TestCase(0xFFF0, 9, 0xFFF9)]
  [TestCase(0xFFF0, 16, 0xFFEF)]
  [TestCase(0xFFF9, 7, 0xFFF8)]
  public void TheStopAddress_LiesOutsideTheImage(int load, int length, int stop)
    => Assert.That(Py65Oracle.StopAddress(new EmulatorProgram(new byte[length], (ulong)load, (ulong)load, Py65Oracle.Mode)), Is.EqualTo((ushort)stop));

  // ---- refusals ----

  /// <summary>Test design 10 and 16: SP 0 and another ISA or mode are refused; SP 1 runs.</summary>
  [Test]
  public void AFixtureTheOracleCannotRun_IsPly3450() {
    var file = Vectors("sum8");
    var stackless = With(file, file.Vectors[0].Initial with { Registers = file.Vectors[0].Initial.Registers.SetItem("SP", 0) });
    var tight = With(file, file.Vectors[0].Initial with { Registers = file.Vectors[0].Initial.Registers.SetItem("SP", 1) });
    var other = new MachineVectorFile(file.Fixture, "wdc65c02", file.Provenance, file.Observe, file.Limits, file.Vectors);
    Assert.Multiple(() => {
      Assert.That(Run(stackless, Program("sum8")).Diagnostics, Is.EqualTo(new[] { "error PLY3450: fixture 'retro/mos6502/sum8' cannot be run by the py65 oracle: vector 'four-bytes': the stack pointer leaves no room for the return address" }));
      Assert.That(Run(other, Program("sum8")).Diagnostics, Is.EqualTo(new[] { "error PLY3450: fixture 'retro/mos6502/sum8' cannot be run by the py65 oracle: its isa is 'wdc65c02', not 'mos6502'" }));
      Assert.That(Run(file, Program("sum8", "wdc65c02")).Diagnostics, Is.EqualTo(new[] { "error PLY3450: fixture 'retro/mos6502/sum8' cannot be run by the py65 oracle: its mode is 'wdc65c02', not 'nmos'" }));
      Assert.That(Py65Oracle.Refusal(tight, Program("sum8")), Is.Null);
    });
  }

  /// <summary>Test design 9: an empty vector list runs nothing and reports nothing.</summary>
  [Test]
  public void NoVectors_RunNothing() {
    var file = Vectors("sum8");
    var (traces, diagnostics, runner) = Run(new MachineVectorFile(file.Fixture, file.Isa, file.Provenance, file.Observe, file.Limits, []), Program("sum8"));
    Assert.That((traces.Length, diagnostics.Length, runner.Plans.Count), Is.EqualTo((0, 0, 0)));
  }

  // ---- running and parsing ----

  [Test]
  public void ARun_IsTheDriverUnderPy65_AndItsOutputIsTheTrace() {
    var (traces, diagnostics, runner) = Run(Vectors("sum8"), Program("sum8"), Printed(Sum8Line));
    var plan = runner.Plans.Single();
    Assert.Multiple(() => {
      Assert.That(diagnostics, Is.Empty);
      Assert.That((plan.Execute.Toolchain, string.Join(' ', plan.Execute.Arguments), plan.Trust), Is.EqualTo(("py65", "drive.py request.json image.bin", TrustLevel.Untrusted)));
      Assert.That(Encoding.UTF8.GetString(plan.Files["drive.py"].Span), Does.Contain("from py65.devices import mpu6502"));
      Assert.That(plan.Files["image.bin"].ToArray(), Is.EqualTo(Program("sum8").Image.ToArray()));
      var trace = traces.Single();
      Assert.That((trace.Outcome, trace.Cycles), Is.EqualTo((TraceOutcome.Returned, 72L)));
      Assert.That(trace.Final.Registers["A"], Is.EqualTo(5));
      Assert.That((trace.Final.Flags["Z"], trace.Final.Flags["C"], trace.Final.Flags["N"]), Is.EqualTo((true, true, false)));
      Assert.That(trace.Events, Is.EqualTo(new TraceEvent[] { new MemoryWrite(0xFE, [5]), new Return(null) }));
      Assert.That(TraceComparer.Compare(Vectors("sum8").Vectors[0].Expected, trace, Vectors("sum8").Observe), Is.EqualTo(TraceDiff.Same));
    });
  }

  /// <summary>Test design 3, 4 and 5: every outcome and event kind the driver reports.</summary>
  [Test]
  public void EveryOutcomeAndEvent_IsRead() {
    var file = Vectors("extcall");
    string Line(string outcome, string events) => $$"""{"name":"chrout-a","outcome":"{{outcome}}","registers":{"a":0,"x":0,"y":0,"sp":253,"p":52,"pc":49152},"cycles":3,"events":[{{events}}],"memory":[]}""";
    var external = Py65Oracle.Parse(ExternalLine, file).Traces.Single();
    var trapped = Py65Oracle.Parse(Line("trapped", """{"kind":"trap","trap":"undefined-instruction","at":49152}"""), file).Traces.Single();
    var exceeded = Py65Oracle.Parse(Line("budget-exceeded", ""), file).Traces.Single();
    Assert.Multiple(() => {
      Assert.That(external.Events, Is.EqualTo(new TraceEvent[] { new ExternalCall("CHROUT", null, [0x41], null), new DeviceAccess("mmio", 0xD020, 8, true, 0x41), new Return(null) }));
      Assert.That((trapped.Outcome, trapped.Events.Single()), Is.EqualTo((TraceOutcome.Trapped, (TraceEvent)new Trap("undefined-instruction", null, 0xC000))));
      Assert.That(exceeded.Outcome, Is.EqualTo(TraceOutcome.BudgetExceeded));
    });
  }

  /// <summary>Test design 15: output that is no trace is PLY0050, whatever is wrong with it.</summary>
  [TestCase("oops", "result 0 is not a trace: oops")]
  [TestCase("", "the driver printed 0 result(s) for 1 vector(s): nothing")]
  [TestCase("""{"name":"other"}""", "result 0 is for vector 'other', expected 'four-bytes'")]
  [TestCase("""{"name":"four-bytes","outcome":"exploded","registers":{"a":0,"x":0,"y":0,"sp":0,"p":0,"pc":0},"cycles":0,"events":[],"memory":[]}""", "result 0 is not a trace")]
  [TestCase("""{"name":"four-bytes","outcome":"returned","registers":{"a":0,"x":0,"y":0,"sp":0,"p":0,"pc":0},"cycles":0,"events":[{"kind":"teleport"}],"memory":[]}""", "result 0 is not a trace")]
  [TestCase("""{"name":"four-bytes","outcome":"returned"}""", "result 0 is not a trace")]
  public void OutputThatIsNoTrace_IsPly0050(string output, string problem) {
    var (traces, diagnostics, _) = Run(Vectors("sum8"), Program("sum8"), Printed(output));
    Assert.That(traces, Is.Empty);
    Assert.That(diagnostics.Single(), Does.StartWith("error PLY0050: reference oracle 'py65' failed for 'retro/mos6502/sum8': " + problem));
  }

  [Test]
  public void ALongExcerpt_IsCut() {
    var (_, diagnostics, _) = Run(Vectors("sum8"), Program("sum8"), Printed(new string('x', 300)));
    Assert.That(diagnostics.Single(), Does.EndWith(new string('x', 200) + "…"));
  }

  /// <summary>Test design 14: a driver that fails - a missing toolchain, an exit code - passes the runner's diagnostics on, then PLY0050.</summary>
  [Test]
  public void AFailedDriver_IsPly0050AfterTheRunnersDiagnostics() {
    var missing = Diagnostic.Create(new DiagnosticDescriptor("PLY0021", DiagnosticSeverity.Error, ExitCode.EnvironmentError, "toolchain '{0}' is not installed", "t"), null, "py65");
    var (_, notRun, _) = Run(Vectors("sum8"), Program("sum8"), OracleTesting.Run(RunOutcome.Refused, -1, diagnostics: missing));
    var (_, crashed, _) = Run(Vectors("sum8"), Program("sum8"), OracleTesting.Run(RunOutcome.Completed, 1, stderr: "ModuleNotFoundError: No module named 'py65'"));
    Assert.Multiple(() => {
      Assert.That(notRun, Is.EqualTo(new[] { "error PLY0021: toolchain 'py65' is not installed", "error PLY0050: reference oracle 'py65' failed for 'retro/mos6502/sum8': the driver did not complete (Refused)" }));
      Assert.That(crashed.Single(), Is.EqualTo("error PLY0050: reference oracle 'py65' failed for 'retro/mos6502/sum8': the driver exited with 1: ModuleNotFoundError: No module named 'py65'"));
    });
  }

  // ---- the self-check ----

  private static string Sample => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "singlestep", "mos6502.json");

  [Test]
  public async Task TheSelfCheck_ReplaysTheSampleUnderPy65() {
    var runner = new OracleTesting.ScriptedRunner(OracleTesting.Run(RunOutcome.Completed, 0, """{"cases":300,"disagreements":[]}"""));
    var problems = await new Py65Oracle(runner).SelfCheckAsync(Sample);
    var plan = runner.Plans.Single();
    Assert.Multiple(() => {
      Assert.That(problems, Is.Empty);
      Assert.That(string.Join(' ', plan.Execute.Arguments), Is.EqualTo("drive.py --self-check sample.json"));
      Assert.That(plan.Files["sample.json"].ToArray(), Is.EqualTo(File.ReadAllBytes(Sample)));
    });
  }

  /// <summary>Test design 2: a disagreement, an empty sample, garbage, a failed run and a missing sample are each PLY0050.</summary>
  [TestCase("""{"cases":300,"disagreements":[{"name":"a9 cc 21","differs":["a","p"]}]}""", "py65 disagrees with 1 of 300 single-step cases: a9 cc 21 (a, p)")]
  [TestCase("""{"cases":0,"disagreements":[]}""", "the single-step sample holds no case")]
  [TestCase("oops", "the self-check printed no result: oops")]
  [TestCase("""{"cases":"many"}""", "the self-check printed no result")]
  public void ASelfCheckThatFails_IsPly0050(string output, string problem)
    => Assert.That(Py65Oracle.SelfCheckResult(output, "sample.json").Single().ToString(), Does.StartWith("error PLY0050: reference oracle 'py65' failed for 'sample.json': " + problem));

  [Test]
  public async Task ASelfCheckThatCannotRun_IsPly0050() {
    var missing = await new Py65Oracle(new OracleTesting.ScriptedRunner()).SelfCheckAsync(Path.Combine(_fixtures, "absent.json"));
    var crashed = await new Py65Oracle(new OracleTesting.ScriptedRunner(OracleTesting.Run(RunOutcome.Completed, 2, stderr: "usage"))).SelfCheckAsync(Sample);
    var refused = await new Py65Oracle(new OracleTesting.ScriptedRunner(OracleTesting.Run(RunOutcome.Refused, -1, diagnostics: Diagnostic.Create(OracleDiagnostics.OracleFailed, null, "runner", "s", "no sandbox")))).SelfCheckAsync(Sample);
    Assert.Multiple(() => {
      Assert.That(missing.Single().Message, Does.Contain("the single-step sample cannot be read: "));
      Assert.That(crashed.Single().Message, Does.EndWith("the driver exited with 2: usage"));
      Assert.That(refused.Select(item => item.Message), Is.EqualTo(new[] { "reference oracle 'runner' failed for 's': no sandbox", $"reference oracle 'py65' failed for '{Sample}': the driver did not complete (Refused)" }));
    });
  }

  /// <summary>The self-check runs before the first run only; a failed one fails the run.</summary>
  [Test]
  public void TheSelfCheck_RunsOnceBeforeTheFirstRun() {
    var passing = new OracleTesting.ScriptedRunner(OracleTesting.Run(RunOutcome.Completed, 0, """{"cases":1,"disagreements":[]}"""), Printed(Sum8Line));
    var oracle = new Py65Oracle(passing) { SelfCheckSample = Sample };
    var sink = new DiagnosticBag();
    oracle.Run(Vectors("sum8"), Program("sum8"), sink);
    oracle.Run(Vectors("sum8"), Program("sum8"), sink);
    var failing = new OracleTesting.ScriptedRunner(OracleTesting.Run(RunOutcome.Completed, 0, """{"cases":1,"disagreements":[{"name":"x","differs":["a"]}]}"""));
    var failed = new DiagnosticBag();
    var traces = new Py65Oracle(failing) { SelfCheckSample = Sample }.Run(Vectors("sum8"), Program("sum8"), failed);
    Assert.Multiple(() => {
      Assert.That(sink.Items, Is.Empty);
      Assert.That(passing.Plans.Select(plan => plan.Execute.Arguments[1]), Is.EqualTo(new[] { "--self-check", "request.json", "request.json" }));
      Assert.That(traces, Is.Empty);
      Assert.That(failed.Items.Single().Message, Does.Contain("py65 disagrees with 1 of 1 single-step cases: x (a)"));
      Assert.That(failing.Plans, Has.Count.EqualTo(1));
    });
  }

  // ---- the verification oracle and the registry ----

  [Test]
  public async Task TheVerificationOracle_RunsTheRequestedVectorsAndEncodesTheirTraces() {
    var file = Vectors("sum8");
    var oracle = new Py65EmulatorOracle("py65:sum8", new Py65Oracle(new OracleTesting.ScriptedRunner(Printed(Sum8Line))), file, Program("sum8")) { ReferenceFile = "sum8.bin" };
    var vector = file.Vectors[0];
    var result = await oracle.EvaluateAsync(new OracleRequest(file.Fixture, [new TestVector(vector.Name, MachineVectorCodec.EncodeInput(vector), MachineVectorCodec.EncodeExpected(vector, file.Observe))]));
    Assert.Multiple(() => {
      Assert.That((oracle.Id, oracle.Kind, oracle.Producer, oracle.ReferenceFile), Is.EqualTo(("py65:sum8", OracleKind.Emulator, "py65", "sum8.bin")));
      Assert.That(result.Diagnostics, Is.Empty);
      Assert.That(result.Outputs.Single(), Is.EqualTo(MachineVectorCodec.EncodeExpected(vector, file.Observe)));
    });
  }

  [Test]
  public async Task TheVerificationOracle_FailsForAnUnknownVectorOrAFailedRun() {
    var file = Vectors("sum8");
    var unknown = await new Py65EmulatorOracle("o", new Py65Oracle(new OracleTesting.ScriptedRunner()), file, Program("sum8"))
      .EvaluateAsync(new OracleRequest(file.Fixture, [new TestVector("other", [1, 2], [])]));
    var crashed = await new Py65EmulatorOracle("o", new Py65Oracle(new OracleTesting.ScriptedRunner(Printed("oops"))), file, Program("sum8"))
      .EvaluateAsync(new OracleRequest(file.Fixture, [new TestVector("v", MachineVectorCodec.EncodeInput(file.Vectors[0]), [])]));
    Assert.Multiple(() => {
      Assert.That(unknown.Diagnostics.Single().Message, Does.EndWith("vector 'other' is no vector of 'retro/mos6502/sum8'"));
      Assert.That(crashed.Diagnostics.Single().Code, Is.EqualTo("PLY0050"));
    });
  }

  [Test]
  public void TheRegistry_FindsTheOracleOfAnIsa() {
    var oracle = new Py65Oracle(new OracleTesting.ScriptedRunner());
    EmulatorOracles.Register(oracle);
    Assert.Multiple(() => {
      Assert.That(EmulatorOracles.ForIsa("mos6502"), Is.SameAs(oracle));
      Assert.That(EmulatorOracles.ForIsa("wdc65c02"), Is.Null);
      Assert.That(oracle.Isa, Is.EqualTo("mos6502"));
      Assert.That(oracle.Platform, Is.Null);
      Assert.That(() => EmulatorOracles.Register(null!), Throws.ArgumentNullException);
      Assert.That(() => EmulatorOracles.ForIsa(null!), Throws.ArgumentNullException);
    });
  }

  [Test]
  public void NullArguments_AreRefused() {
    var oracle = new Py65Oracle(new OracleTesting.ScriptedRunner());
    var file = Vectors("sum8");
    var sink = new DiagnosticBag();
    Assert.Multiple(() => {
      Assert.That(() => new Py65Oracle(null!), Throws.ArgumentNullException);
      Assert.That(() => oracle.Run(null!, Program("sum8"), sink), Throws.ArgumentNullException);
      Assert.That(() => oracle.Run(file, null!, sink), Throws.ArgumentNullException);
      Assert.That(() => oracle.Run(file, Program("sum8"), null!), Throws.ArgumentNullException);
      Assert.That(() => oracle.SelfCheckAsync(null!), Throws.ArgumentNullException);
      Assert.That(() => Py65Oracle.StopAddress(null!), Throws.ArgumentNullException);
      Assert.That(() => Py65Oracle.SelfCheckResult(null!, "s"), Throws.ArgumentNullException);
      Assert.That(() => Py65Oracle.SelfCheckResult("", null!), Throws.ArgumentNullException);
      Assert.That(() => Py65Oracle.Refusal(null!, Program("sum8")), Throws.ArgumentNullException);
      Assert.That(() => Py65Oracle.Refusal(file, null!), Throws.ArgumentNullException);
      Assert.That(() => Py65Oracle.Request(null!, Program("sum8"), null), Throws.ArgumentNullException);
      Assert.That(() => Py65Oracle.Request(file, null!, null), Throws.ArgumentNullException);
      Assert.That(() => Py65Oracle.Status(null!), Throws.ArgumentNullException);
      Assert.That(() => Py65Oracle.Reads(null!), Throws.ArgumentNullException);
      Assert.That(() => Py65Oracle.Parse(null!, file), Throws.ArgumentNullException);
      Assert.That(() => Py65Oracle.Parse("", null!), Throws.ArgumentNullException);
      Assert.That(() => new Py65EmulatorOracle(null!, oracle, file, Program("sum8")), Throws.ArgumentNullException);
      Assert.That(() => new Py65EmulatorOracle("o", null!, file, Program("sum8")), Throws.ArgumentNullException);
      Assert.That(() => new Py65EmulatorOracle("o", oracle, null!, Program("sum8")), Throws.ArgumentNullException);
      Assert.That(() => new Py65EmulatorOracle("o", oracle, file, null!), Throws.ArgumentNullException);
      Assert.That(() => new Py65EmulatorOracle("o", oracle, file, Program("sum8")).EvaluateAsync(null!), Throws.ArgumentNullException);
    });
  }

}
