using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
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
using Reqnroll;
using static Polypiler.Tests.Verification.Running.Support.RunnerTesting;

namespace Polypiler.Tests.Acceptance.Native;

/// <summary>Compares real isolated QEMU snippet traces with an independently captured integer state.</summary>
[Binding, Scope(Feature = "Observe Linux x86-64 user-mode snippet state")]
public sealed class X64SnippetSteps {

  private const string CaptureHash = "4c76b6d7786f973820d43821d35643270024c404822a496668faec573921cc27";

  private static readonly string _fixture = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "native", "x64", "qemu-snippet");
  private readonly DiagnosticBag _diagnostics = new();
  private MachineVectorFile _vectors = null!;
  private EmulatorProgram _program = null!;
  private ImmutableArray<ObservableTrace> _traces = [];

  [Given("^the pinned x64 long-mode integer snippet and its hand-derived vector$")]
  public void SelectGoodSnippet() => this.Select("register-flags.hex");

  [Given("^the pinned UD2 snippet$")]
  public void SelectUndefinedInstruction() => this.Select("illegal.hex");

  [Given("^a call-shaped vector presented to the snippet oracle$")]
  public void SelectCall() {
    this.Select("register-flags.hex");
    var vector = this._vectors.Vectors.Single() with { Call = new("sysv () -> i32", []) };
    this._vectors = new(this._vectors.Fixture, this._vectors.Isa, this._vectors.Provenance, this._vectors.Observe, this._vectors.Limits, [vector]);
  }

  private void Select(string code) {
    var profile = IsaProfile.Load(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "machine", "x64.yaml"));
    this._vectors = MachineVectorFile.Load(Path.Combine(_fixture, "register-flags.mvec.json"), profile);
    this._program = new(Convert.FromHexString(File.ReadAllText(Path.Combine(_fixture, code)).Trim()), 0x500000, 0x500000, "long64");
  }

  [When("^QEMU runs the unmodified snippet through the isolated oracle$")]
  public void Run() {
    var require = Environment.GetEnvironmentVariable("POLYPILER_REQUIRE_TOOLCHAINS");
    foreach (var tool in new[] { "qemu-user", "bubblewrap", "clang", "lld" })
      new RequiresToolchainAttribute(tool).Check(require);

    if (Host.Isolation != IsolationLevel.Isolated && require != "1")
      Assert.Inconclusive("the current host cannot isolate the QEMU run");
    this._traces = new X64SnippetOracle(new CrossLanguageRunner(Host, Toolchains)).Run(this._vectors, this._program, this._diagnostics);
  }

  [When("^the snippet request is validated without tools$")]
  public void Validate() => this._traces = new X64SnippetOracle(new NoTools()).Run(this._vectors, this._program, this._diagnostics);

  [Then("^the projected GPR and modeled flag trace equals the native observation$")]
  public async Task Compare() {
    Assert.That(this._diagnostics.Items, Is.Empty, string.Join("\n", this._diagnostics.Items.Select(item => item.ToString())));
    var difference = TraceComparer.Compare(this._vectors.Vectors.Single().Expected, this._traces.Single(), this._vectors.Observe);
    Assert.That(difference.Equal, Is.True, difference.ToString());

    if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64)
      return;

    var source = File.ReadAllBytes(Path.Combine(_fixture, "register-flags.s"));
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(source)), Is.EqualTo("eb9bfdf7fed1469ff92ee45cd903edf342f1a50639fdece37227eeaff8db697e"));
    var plan = new RunPlan(new Dictionary<string, ReadOnlyMemory<byte>> { ["register-flags.s"] = source },
      [new("clang", "--target=x86_64-unknown-linux-gnu", "-c", "register-flags.s", "-o", "register-flags.o"),
        new("lld", "-m", "elf_x86_64", "-static", "-nostdlib", "--entry=_start", "--build-id=none",
          "--section-start=.snippet=0x500000", "-o", "native.elf", "register-flags.o")],
      ProcessSpec.Built("native.elf"), RunLimits.Default, TrustLevel.Untrusted);
    var native = await new CrossLanguageRunner(Host, Toolchains).RunAsync(plan);
    Assert.That(native.Diagnostics, Is.Empty, string.Join("\n", native.Diagnostics.Select(item => item.ToString())));
    Assert.That((native.Outcome, native.ExitCode, native.Stderr.Length), Is.EqualTo((RunOutcome.Completed, 0, 0)));
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(native.Stdout.Span)), Is.EqualTo(CaptureHash));
  }

  [Then("^the snippet oracle reports (PLY[0-9]+) and publishes no returned trace$")]
  public void NoTrace(string code) {
    Assert.That(this._diagnostics.Items.Select(item => item.Code), Is.EqualTo(new[] { code }));
    Assert.That(this._traces, Is.Empty);
  }

  private sealed class NoTools : ICrossLanguageRunner {

    public Task<RunResult> RunAsync(RunPlan plan, CancellationToken cancellationToken = default)
      => throw new InvalidOperationException("the invalid request started a tool");

  }

}
