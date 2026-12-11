using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics;
using Polypiler.Core.MachineSemantics.Tracing;
using Polypiler.Core.Verification.Emulators;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;
using static Polypiler.Tests.Verification.Running.Support.RunnerTesting;

namespace Polypiler.Tests.Acceptance.Native;

/// <summary>
/// The steps of <c>tests/features/native/isa-x86-oracle.feature</c> (#941): the fixtures of
/// <c>tests/fixtures/native/x86/oracle</c> run through the real <c>qemu-i386</c> in the isolated
/// runner and are compared with their vectors, whose expected values were derived by hand from the
/// Intel SDM; the refusals run with a runner that fails the test if a tool starts.
/// </summary>
[Binding, Scope(Feature = "x86 emulator oracle")]
public sealed class X86OracleSteps {

  private static readonly string _fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "native", "x86", "oracle");
  private static readonly Lazy<IsaProfile> _profile = new(() => IsaProfile.Load(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "machine", "x86.yaml")));

  private readonly DiagnosticBag _diagnostics = new();
  private X86OracleRequest _request = null!;
  private ImmutableArray<ObservableTrace> _traces = [];

  /// <summary>Loads a fixture: its assembly, its vectors and, for a vector file with calls, the routine named after the file.</summary>
  [Given("^the x86 oracle fixture " + StepText.Quoted + "$")]
  public void Fixture(string name) => this._request = Load(name);

  /// <summary>Loads a fixture and replaces its observed memory with one large range that starts as a counting pattern.</summary>
  [Given("^the x86 oracle fixture " + StepText.Quoted + @" observing (\d+) bytes at (0x[0-9A-F]+) that start as a counting pattern$")]
  public void LargeRange(string name, int length, string address) {
    var request = Load(name);
    var at = Number(address);
    var observe = request.Vectors.Observe with { Memory = [new(at, length)], Flags = [] };
    var vector = request.Vectors.Vectors[0];
    vector = vector with { Initial = vector.Initial with { Memory = [new(at, Pattern(length))] } };
    this._request = request with { Vectors = With(request.Vectors, observe, [vector]) };
  }

  /// <summary>A fixture whose projection observes what a user-mode run cannot report.</summary>
  [Given(@"^a fixture whose projection observes (the event kind ""device""|the register ""eip""|cycles)$")]
  public void Unobservable(string what) {
    var request = Load("self-test/load-eax");
    var observe = what switch {
      "cycles" => request.Vectors.Observe with { Cycles = true },
      "the register \"eip\"" => request.Vectors.Observe with { Registers = ["eip"] },
      _ => request.Vectors.Observe with { EventKinds = [TraceEvent.DeviceKind] }
    };
    this._request = request with { Vectors = With(request.Vectors, observe, request.Vectors.Vectors) };
  }

  /// <summary>A fixture whose one vector places a byte where the harness cannot map it.</summary>
  [Given(@"^a fixture whose vector places 1 byte at (0x[0-9A-F]+)$")]
  public void Unplaceable(string address) {
    var request = Load("self-test/load-eax");
    var vector = request.Vectors.Vectors[0];
    vector = vector with { Initial = vector.Initial with { Memory = [new(Number(address), [0x00])] } };
    this._request = request with { Vectors = With(request.Vectors, request.Vectors.Observe, [vector]) };
  }

  /// <summary>A fixture with an empty vector list.</summary>
  [Given("^a fixture without vectors$")]
  public void NoVectors() {
    var request = Load("self-test/load-eax");
    this._request = request with { Vectors = With(request.Vectors, request.Vectors.Observe, []) };
  }

  /// <summary>Runs the fixture through qemu-i386.</summary>
  [When("^the x86 oracle runs it$")]
  public void Run() => this.RunWith(null, native: false);

  /// <summary>Runs the fixture through qemu-i386 and directly on an x86-64 Linux host.</summary>
  [When("^the x86 oracle runs it with the native cross-check$")]
  public void RunNative() {
    if (!OperatingSystem.IsLinux() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64)
      Assert.Inconclusive("the native cross-check needs an x86-64 Linux host");
    this.RunWith(null, native: true);
  }

  /// <summary>Runs the fixture through qemu-i386 with a short wall-time limit.</summary>
  [When(@"^the x86 oracle runs it with a time limit of (\d+) seconds$")]
  public void RunLimited(int seconds) => this.RunWith(new RunLimits(TimeSpan.FromSeconds(seconds), RunLimits.Default.MemoryBytes, RunLimits.Default.OutputBytes, RunLimits.Default.Processes), native: false);

  /// <summary>Runs the fixture with a resolver that lacks one toolchain, in a sandbox that refuses to start anything.</summary>
  [When("^the x86 oracle runs it on a host without " + StepText.Quoted + "$")]
  public void RunWithout(string toolchain) {
    var runner = new CrossLanguageRunner(new IsolatedButIdle(), new Without(toolchain));
    this._traces = new X86EmulatorOracle(runner, native: false).Run(this._request, this._diagnostics);
  }

  /// <summary>Runs the request with a runner that fails if a tool starts.</summary>
  [When("^the x86 oracle is asked for vectors without tools$")]
  public void Validate() => this._traces = new X86EmulatorOracle(new NoTools(), native: false).Run(this._request, this._diagnostics);

  /// <summary>One returned trace with the register value.</summary>
  [Then(@"^the trace has eax = (0x[0-9A-F]+) and the outcome returned$")]
  public void Register(string value) {
    var trace = this.Single();
    Assert.That((trace.Outcome, trace.Final.Registers["eax"]), Is.EqualTo((TraceOutcome.Returned, Number(value))));
  }

  /// <summary>One trace with EAX and two flags.</summary>
  [Then(@"^the trace has eax = (0x[0-9A-F]+), cf = ([01]) and zf = ([01])$")]
  public void RegisterAndFlags(string value, int carry, int zero) {
    var trace = this.Single();
    Assert.That((trace.Final.Registers["eax"], trace.Final.Flags["cf"], trace.Final.Flags["zf"]), Is.EqualTo((Number(value), (bool?)(carry == 1), (bool?)(zero == 1))));
  }

  /// <summary>One trace with the bytes at the address.</summary>
  [Then(@"^the trace has the bytes ([0-9A-F]+) at (0x[0-9A-F]+)$")]
  public void Bytes(string hex, string address) {
    var trace = this.Single();
    Assert.That(trace.Final.Memory.Single(), Is.EqualTo(new MemoryBytes(Number(address), [.. Convert.FromHexString(hex)])));
  }

  /// <summary>One trace with the whole counting pattern at the address.</summary>
  [Then(@"^the trace has the (\d+) bytes of the counting pattern at (0x[0-9A-F]+)$")]
  public void LargeBytes(int length, string address) {
    var trace = this.Single();
    Assert.That(trace.Final.Memory.Single(), Is.EqualTo(new MemoryBytes(Number(address), Pattern(length))));
  }

  /// <summary>One trapped trace with the kind.</summary>
  [Then("^the outcome is trapped with kind " + StepText.Quoted + "$")]
  public void Trapped(string kind) {
    var trace = this.Single();
    Assert.That((trace.Outcome, trace.Events.Single()), Is.EqualTo((TraceOutcome.Trapped, (TraceEvent)new Trap(kind, null, null))));
  }

  /// <summary>One returned call with the result and the stack pointer's change.</summary>
  [Then(@"^the trace has eax = (0x[0-9A-F]+) and the stack pointer change (0x[0-9A-F]+)$")]
  public void Call(string value, string change) {
    var trace = this.Single();
    Assert.That((trace.Final.Registers["eax"], trace.Final.Registers["esp"]), Is.EqualTo((Number(value), Number(change))));
    Assert.That(trace.Events.OfType<Return>().Single().Value, Is.EqualTo(Number(value)));
  }

  /// <summary>One trace that logged the external call and returned the scripted result.</summary>
  [Then("^the trace calls " + StepText.Quoted + @" with (0x[0-9A-F]+) and has eax = (0x[0-9A-F]+)$")]
  public void External(string symbol, string argument, string value) {
    var trace = this.Single();
    var call = trace.Events.OfType<ExternalCall>().Single();
    Assert.That((call.Symbol, call.Arguments.Single(), call.Result, trace.Final.Registers["eax"]), Is.EqualTo((symbol, Number(argument), (ulong?)Number(value), Number(value))));
  }

  /// <summary>Every trace equals its vector's hand-derived expectation on the projection.</summary>
  [Then("^every trace equals the fixture's hand-derived expectation$")]
  public void EqualsExpectation() {
    this.NoDiagnostics();
    var vectors = this._request.Vectors;
    Assert.That(this._traces, Has.Length.EqualTo(vectors.Vectors.Length));
    for (var index = 0; index < vectors.Vectors.Length; ++index) {
      var difference = TraceComparer.Compare(vectors.Vectors[index].Expected, this._traces[index], vectors.Observe);
      Assert.That(difference.Equal, Is.True, $"{vectors.Vectors[index].Name}: {difference}");
    }
  }

  /// <summary>Exactly one diagnostic of the code, whose text mentions the words, and no trace.</summary>
  [Then("^the oracle reports (PLY[0-9]{4}) mentioning " + StepText.Quoted + " and produces no trace$")]
  public void Refused(string code, string text) {
    Assert.That(this._diagnostics.Items.Select(item => item.Code), Is.EqualTo(new[] { code }));
    Assert.That(this._diagnostics.Items[0].Message, Does.Contain(text));
    Assert.That(this._traces, Is.Empty);
  }

  /// <summary>No diagnostic and no trace.</summary>
  [Then("^the oracle reports nothing and produces no trace$")]
  public void Nothing() {
    Assert.That(this._diagnostics.Items, Is.Empty);
    Assert.That(this._traces, Is.Empty);
  }

  private void RunWith(RunLimits? limits, bool native) {
    var require = Environment.GetEnvironmentVariable("POLYPILER_REQUIRE_TOOLCHAINS");
    foreach (var tool in new[] { X86OracleHarness.Emulator, "bubblewrap", "clang", "lld" })
      new RequiresToolchainAttribute(tool).Check(require);
    if (Host.Isolation != IsolationLevel.Isolated && require != "1")
      Assert.Inconclusive("the current host cannot isolate the emulator run");

    var watch = Stopwatch.StartNew();
    this._traces = new X86EmulatorOracle(new CrossLanguageRunner(Host, Toolchains), limits, native).Run(this._request, this._diagnostics);
    TestContext.Progress.WriteLine($"x86 oracle: {this._request.FixtureId}, {this._request.Vectors.Vectors.Length} vector(s) in {watch.ElapsedMilliseconds} ms");
  }

  private ObservableTrace Single() {
    this.NoDiagnostics();
    return this._traces.Single();
  }

  private void NoDiagnostics() => Assert.That(this._diagnostics.Items, Is.Empty, string.Join("\n", this._diagnostics.Items.Select(item => item.ToString())));

  private static X86OracleRequest Load(string name) {
    var vectors = MachineVectorFile.Load(Path.Combine(_fixtures, name + ".mvec.json"), _profile.Value);
    var path = Path.Combine(_fixtures, name + ".s");
    var call = vectors.Vectors.Any(vector => vector.Call is not null);
    var symbol = call ? Path.GetFileName(name).Replace('-', '_') : null;
    return new(vectors.Fixture, new X86AssemblySource(path, File.ReadAllText(path), symbol), call ? HarnessShape.Call : HarnessShape.Snippet, vectors);
  }

  private static MachineVectorFile With(MachineVectorFile file, TraceProjection observe, ImmutableArray<MachineVector> vectors)
    => new(file.Fixture, file.Isa, file.Provenance, observe, file.Limits, vectors);

  private static ImmutableArray<byte> Pattern(int length) => [.. Enumerable.Range(0, length).Select(index => (byte)(index * 7 + (index >> 8)))];

  private static ulong Number(string text) => ulong.Parse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  private sealed class NoTools : ICrossLanguageRunner {

    public Task<RunResult> RunAsync(RunPlan plan, CancellationToken cancellationToken = default)
      => throw new InvalidOperationException("the refused request started a tool");

  }

  private sealed class Without(string missing) : IToolchainResolver {

    public ToolchainResolution Resolve(string toolchain) => toolchain == missing
      ? ToolchainResolution.Failed(Diagnostic.Create(Polypiler.Tooling.Toolchains.ToolchainDiagnostic.NotInstalledDescriptor, null, $"toolchain '{missing}' is not installed"))
      : ToolchainResolution.Found("/nonexistent/" + toolchain);

  }

  private sealed class IsolatedButIdle : ISandbox {

    public IsolationLevel Isolation => IsolationLevel.Isolated;

    public IReadOnlyList<string> CommandLine(SandboxCommand command) => throw new InvalidOperationException("the refused run started a process");

    public IProcessTreeMonitor Watch(Process process, RunLimits limits) => throw new InvalidOperationException("the refused run started a process");

  }

}
