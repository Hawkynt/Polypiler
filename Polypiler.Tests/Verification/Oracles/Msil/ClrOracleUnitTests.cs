using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Oracles.Msil;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Tests.Verification.Oracles.Msil;

/// <summary>
/// The CLR oracle and the ilverify runner without the toolchains (#867): the plans they make and what
/// they make of every kind of answer, given by a runner that replays recorded ones. The acceptance
/// project runs the same against the pinned <c>dotnet-sdk</c> and <c>ilverify</c>.
/// </summary>
[TestFixture]
public sealed class ClrOracleUnitTests {

  private const string Export = "Fixtures.Adler32::Compute";

  /// <summary>Answers each plan with the next result and keeps the plans.</summary>
  private sealed class Replay(params RunResult[] results) : ICrossLanguageRunner {

    private int _next;

    public List<RunPlan> Plans { get; } = [];

    public Task<RunResult> RunAsync(RunPlan plan, CancellationToken cancellationToken = default) {
      this.Plans.Add(plan);
      return Task.FromResult(results[Math.Min(this._next++, results.Length - 1)]);
    }

  }

  private static RunResult Result(RunOutcome outcome, int exitCode, string stdout = "", string stderr = "", params Diagnostic[] diagnostics)
    => new(outcome, exitCode, Encoding.UTF8.GetBytes(stdout), Encoding.UTF8.GetBytes(stderr), TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited, diagnostics);

  private static RunResult Harness() => Result(RunOutcome.Completed, 0) with {
    Collected = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["out/MsilHarness.dll"] = new byte[] { 0x4d, 0x5a } }
  };

  private static RunResult Ok(string stdout) => Result(RunOutcome.Completed, 0, stdout);

  private static readonly CallSignature _adler = new([new CallParameter("data", ImageType.Parse("seq<u8>"), ParameterMode.In)], ImageType.U32);

  private static ClrOracle Oracle(Replay replay, CallSignature? signature = null) => new(replay, new byte[] { 1, 2, 3 }, Export, signature: signature);

  private static OracleRequest Request(params string[] inputs)
    => new("formats/msil/src/Adler32", [.. inputs.Select((input, index) => new TestVector($"v{index}", Convert.FromHexString(input), null))]);

  private static string[] Codes(IEnumerable<Diagnostic> diagnostics) => [.. diagnostics.Select(diagnostic => diagnostic.Code)];

  private static string Text(ReadOnlyMemory<byte> bytes) => Encoding.UTF8.GetString(bytes.Span);

  [Test]
  public void TheOracle_IsTheClrOfTheSdk_AndTheRunnerOfMsil() {
    var oracle = Oracle(new Replay(Harness()));

    Assert.That((oracle.Id, oracle.Kind, oracle.Producer, oracle.ReferenceFile, oracle.Language), Is.EqualTo(("clr", OracleKind.SourceToolchain, "dotnet-sdk", (string?)null, "msil")));
    Assert.That(oracle.Toolchains, Is.EqualTo(new[] { "dotnet-sdk" }));
  }

  [Test]
  public void TheHarness_TravelsWithTheAssembly() {
    Assert.That(ClrOracle.Harness.Keys, Is.EquivalentTo(new[] { "MsilHarness.csproj", "Program.cs" }));
    Assert.That(ClrOracle.Harness["Program.cs"], Does.Contain("\"describe\"").And.Contain("\"call\""));
  }

  [Test]
  public void AFixture_IsBuiltDeterministicOptimizedAndOffline() {
    var replay = new Replay(Result(RunOutcome.Completed, 0) with {
      Collected = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["out/Adler32.dll"] = new byte[] { 7 } }
    });
    var build = ClrOracle.Build(replay, new Dictionary<string, ReadOnlyMemory<byte>> { ["Adler32.cs"] = Encoding.UTF8.GetBytes("class A {}") }, "Adler32");

    Assert.That((build.Succeeded, build.Assembly.ToArray()), Is.EqualTo((true, new byte[] { 7 })));
    var project = Text(replay.Plans[0].Files["Adler32.csproj"]);
    Assert.That(project, Does.Contain("<Deterministic>true</Deterministic>").And.Contain("<Optimize>true</Optimize>").And.Contain("<DebugType>none</DebugType>"));
    Assert.That(replay.Plans[0].Files.Keys, Does.Contain("NuGet.config"));
    Assert.That(replay.Plans[0].Collect, Is.EqualTo(new[] { "out/Adler32.dll" }));
  }

  [Test]
  public void AFixtureThatDoesNotCompile_IsPLY3090WithTheCompilersCode() {
    var output = "/run/X.cs(1,10): error CS1513: } expected [/run/X.csproj]";
    var replay = new Replay(Result(RunOutcome.BuildFailed, 1, diagnostics: Diagnostic.Create(RunnerDiagnostics.BuildFailed, null, "dotnet-sdk", 1) with { Cause = output }));
    var build = ClrOracle.Build(replay, new Dictionary<string, ReadOnlyMemory<byte>> { ["X.cs"] = Encoding.UTF8.GetBytes("class X {") }, "X");

    Assert.That(build.Succeeded, Is.False);
    Assert.That(build.Assembly.IsEmpty, Is.True);
    Assert.That(build.Diagnostics[^1].Code, Is.EqualTo("PLY3090"));
    Assert.That(build.Diagnostics[^1].Message, Does.Contain("CS1513"));
  }

  [Test]
  public void ABuildThatEndsWithoutCompilerErrors_NamesHowItEnded() {
    var build = ClrOracle.Build(new Replay(Result(RunOutcome.TimedOut, -1, "restoring")), new Dictionary<string, ReadOnlyMemory<byte>>(), "X");

    Assert.That(build.Diagnostics[^1].Message, Does.Contain("the build ended with TimedOut").And.Contain("restoring"));
  }

  [Test]
  public async Task TheBuilds_RunUnderTheBuildLimit_AndTheCallsUnderTheRunnersDefaults() {
    var replay = new Replay(Result(RunOutcome.Completed, 0) with {
      Collected = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["out/A.dll"] = new byte[] { 7 } }
    }, Harness(), Ok("data in seq<u8> -> u32\n"), Ok("27014d02\n"));
    _ = ClrOracle.Build(replay, new Dictionary<string, ReadOnlyMemory<byte>> { ["A.cs"] = Encoding.UTF8.GetBytes("class A {}") }, "A");
    _ = await Oracle(replay).EvaluateAsync(Request("03000000616263"));

    Assert.That(replay.Plans.Select(plan => plan.Limits.WallTime), Is.EqualTo(new[] { TimeSpan.FromSeconds(ClrOracle.BuildWallTimeSeconds), TimeSpan.FromSeconds(300), RunLimits.Default.WallTime, RunLimits.Default.WallTime }));
    Assert.That(ClrOracle.BuildLimits, Is.EqualTo(new RunLimits(TimeSpan.FromSeconds(300), RunLimits.Default.MemoryBytes, RunLimits.Default.OutputBytes, RunLimits.Default.Processes)));
  }

  [Test]
  public async Task EachVector_GivesItsImageOrItsTrapLine() {
    var replay = new Replay(Harness(), Ok("data in seq<u8> -> u32\n"), Ok("27014d02\n!raw System.DivideByZeroException\n"));
    var result = await Oracle(replay).EvaluateAsync(Request("03000000616263", "00000000"));

    Assert.That(result.Succeeded, Is.True);
    Assert.That(result.Outputs.Select(Convert.ToHexStringLower), Is.EqualTo(new[] { "27014d02", Convert.ToHexStringLower(Encoding.UTF8.GetBytes("!divide-by-zero System.DivideByZeroException")) }));
    Assert.That(replay.Plans[2].Execute.Arguments, Is.EqualTo(new[] { "out/MsilHarness.dll", "call", "fixture.dll", Export, "in:seq<u8>", "->", "u32" }));
    Assert.That(replay.Plans[2].Files.Keys, Is.EquivalentTo(new[] { "fixture.dll", "out/MsilHarness.dll" }));
    Assert.That(Convert.ToHexStringLower(replay.Plans[2].Execute.Stdin.Span), Is.EqualTo(Convert.ToHexStringLower(Encoding.ASCII.GetBytes("03000000616263\n00000000\n"))));
  }

  [Test]
  public async Task AGivenSignature_IsTheCallers_AndMarksArraysForObservation() {
    var signature = new CallSignature([new CallParameter("data", ImageType.Parse("seq<u8>"), ParameterMode.InOut)], null);
    var replay = new Replay(Harness(), Ok("020000000001\n"));
    var result = await Oracle(replay, signature).EvaluateAsync(Request("02000000ff00"));

    Assert.That(result.Outputs.Select(Convert.ToHexStringLower), Is.EqualTo(new[] { "020000000001" }));
    Assert.That(replay.Plans, Has.Count.EqualTo(2), "no describe run");
    Assert.That(replay.Plans[1].Execute.Arguments.Skip(4), Is.EqualTo(new[] { "inout:seq<u8>", "->", "void" }));
  }

  [Test]
  public void TheDerivedSignature_ReadsModesAndAVoidResult() {
    var signature = Oracle(new Replay(Harness(), Ok("data inout seq<u8> count in i32 -> void\n"))).Signature();

    Assert.That(signature.Parameters.Select(parameter => (parameter.Name, parameter.Type.ToString(), parameter.Mode)),
      Is.EqualTo(new[] { ("data", "seq<u8>", ParameterMode.InOut), ("count", "i32", ParameterMode.In) }));
    Assert.That(signature.Result, Is.Null);
  }

  [TestCase("unsupported 0 System.String", "parameter 0 has type System.String")]
  [TestCase("unsupported this Fixtures.Counter", "parameter this has type Fixtures.Counter")]
  [TestCase("unsupported generic T", "parameter generic has type T")]
  public async Task AnExportTheHarnessCannotInvoke_IsPLY3092AndNoResultLine(string stderr, string message) {
    var result = await Oracle(new Replay(Harness(), Result(RunOutcome.Completed, 3, "", stderr + "\n"))).EvaluateAsync(Request("00"));

    Assert.That(result.Outputs, Is.Empty);
    Assert.That(Codes(result.Diagnostics), Is.EqualTo(new[] { "PLY3092" }));
    Assert.That(result.Diagnostics[0].Message, Does.EndWith(message));
  }

  [Test]
  public async Task AHarnessThatDoesNotBuild_IsPLY3090() {
    var result = await Oracle(new Replay(Result(RunOutcome.BuildFailed, 1, "", "no SDK"))).EvaluateAsync(Request("00"));

    Assert.That(Codes(result.Diagnostics), Is.EqualTo(new[] { "PLY3090" }));
    Assert.That(result.Diagnostics[0].Message, Does.Contain("the harness build ended with BuildFailed").And.Contain("no SDK"));
  }

  [TestCase(RunOutcome.TimedOut, "time limit")]
  [TestCase(RunOutcome.MemoryExceeded, "memory limit")]
  [TestCase(RunOutcome.OutputExceeded, "output limit")]
  [TestCase(RunOutcome.Refused, "the run ended with Refused")]
  public async Task ACallThatHitsALimit_IsPLY3090WithTheLimit(RunOutcome outcome, string cause) {
    var result = await Oracle(new Replay(Harness(), Ok("-> void\n"), Result(outcome, -1))).EvaluateAsync(Request(""));

    Assert.That(Codes(result.Diagnostics), Is.EqualTo(new[] { "PLY3090" }));
    Assert.That(result.Diagnostics[0].Message, Does.EndWith(cause));
  }

  [Test]
  public async Task ADescribeThatHitsALimit_IsPLY3090() {
    var result = await Oracle(new Replay(Harness(), Result(RunOutcome.TimedOut, -1))).EvaluateAsync(Request("00"));

    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] { $"CLR oracle failed for '{Export}': time limit" }));
  }

  [TestCase(2, "no such export", "no such export")]
  [TestCase(134, "Fatal error", "the harness ended with exit code 134: Fatal error")]
  [TestCase(3, "something else", "the harness ended with exit code 3: something else")]
  public async Task AHarnessThatEndsWithACodeOfItsOwn_IsPLY3090(int exitCode, string stderr, string cause) {
    var result = await Oracle(new Replay(Harness(), Ok("data in seq<u8> -> u32\n"), Result(RunOutcome.Completed, exitCode, "", stderr))).EvaluateAsync(Request("00000000"));

    Assert.That(Codes(result.Diagnostics), Is.EqualTo(new[] { "PLY3090" }));
    Assert.That(result.Diagnostics[0].Message, Does.EndWith(cause));
  }

  [Test]
  public async Task OutputOffTheProtocol_IsPLY3090() {
    var result = await Oracle(new Replay(Harness(), Ok("zz\n")), _adler).EvaluateAsync(Request("00000000"));

    Assert.That(Codes(result.Diagnostics), Is.EqualTo(new[] { "PLY3090" }));
    Assert.That(result.Diagnostics[0].Message, Does.Contain("does not follow the protocol"));
  }

  [Test]
  public async Task AnInputThatDoesNotFit_IsPLY3090BeforeAnyCall() {
    var replay = new Replay(Harness());
    var result = await Oracle(replay, _adler).EvaluateAsync(Request("ff"));

    Assert.That(Codes(result.Diagnostics), Is.EqualTo(new[] { "PLY3090" }));
    Assert.That(result.Diagnostics[0].Message, Does.Contain("does not fit the signature"));
  }

  [Test]
  public async Task AnOutParameter_IsPLY3092() {
    var signature = new CallSignature([new CallParameter("a", ImageType.I32, ParameterMode.Out)], ImageType.I32);
    var result = await Oracle(new Replay(Harness()), signature).EvaluateAsync(Request(""));

    Assert.That(Codes(result.Diagnostics), Is.EqualTo(new[] { "PLY3092" }));
    Assert.That(result.Diagnostics[0].Message, Does.EndWith("parameter 0 has type out i32"));
  }

  [Test]
  public void ACancelledEvaluation_Throws()
    => Assert.ThrowsAsync<OperationCanceledException>(() => Oracle(new Replay(Harness())).EvaluateAsync(Request(), new CancellationToken(true)));

  [Test]
  public void CompileAndExecute_RunTheHarness() {
    var replay = new Replay(Harness(), Ok("done\n"));
    var oracle = Oracle(replay);
    var input = new RunnerInput(new Dictionary<string, ReadOnlyMemory<byte>>(), Export, _adler, "msil", TrustLevel.Trusted);
    var compiled = oracle.Compile(input);
    var run = oracle.Execute(compiled, ["describe", "fixture.dll", Export]);

    Assert.That((compiled.Outcome, Text(run.Stdout)), Is.EqualTo((RunOutcome.Completed, "done\n")));
    Assert.That(replay.Plans[1].Execute.Arguments, Is.EqualTo(new[] { "out/MsilHarness.dll", "describe", "fixture.dll", Export }));
  }

  [Test]
  public void ACompileWhoseHarnessDoesNotBuild_IsBuildFailed() {
    var oracle = Oracle(new Replay(Result(RunOutcome.TimedOut, -1)));
    var compiled = oracle.Compile(new RunnerInput(new Dictionary<string, ReadOnlyMemory<byte>>(), Export, _adler, "msil", TrustLevel.Trusted));

    Assert.That((compiled.Outcome, Codes(compiled.Diagnostics)), Is.EqualTo((RunOutcome.BuildFailed, new[] { "PLY3090" })));
  }

  [Test]
  public void AnAssembly_HasNoTestRunner()
    => Assert.Throws<NotSupportedException>(() => Oracle(new Replay(Harness())).RunTests("."));

  [Test]
  public void ATrapOutcome_IsItsLine()
    => Assert.That(Encoding.UTF8.GetString(ClrOracle.Image(new CallOutcome(null, TrapClass.Parse("divide-by-zero")) { NativeTrapName = "System.DivideByZeroException" })),
      Is.EqualTo("!divide-by-zero System.DivideByZeroException"));

  private const string Verified = "All Classes and Methods in /run/assembly.dll Verified.\n";
  private const string Underflow = "[IL]: Error [StackUnderflow]: [/run/assembly.dll : Hand.T::F()][offset 0x00000000] Stack underflow.\n1 Error(s) Verifying /run/assembly.dll\n";

  [Test]
  public void AVerifiedAssembly_HasNoFindings() {
    var report = IlVerifyRunner.Read(Verified, 0)!;

    Assert.That((report.Verifiable, report.Findings.Count), Is.EqualTo((true, 0)));
  }

  [Test]
  public void AFinding_NamesMethodOffsetAndMessage() {
    var report = IlVerifyRunner.Read(Underflow, 2)!;

    Assert.That(report.Verifiable, Is.False);
    Assert.That(report.Findings, Is.EqualTo(new[] { new IlVerifyFinding("Hand.T::F()", 0, "StackUnderflow: Stack underflow.") }));
    Assert.That(report.Diagnostics("bad.dll").Select(diagnostic => (diagnostic.Code, diagnostic.Message, diagnostic.ExitCode)),
      Is.EqualTo(new[] { ("PLY3091", "ilverify rejects 'bad.dll': Hand.T::F() at IL_0000: StackUnderflow: Stack underflow.", (ExitCode?)ExitCode.TargetBuildFailure) }));
  }

  [Test]
  public void SeveralFindings_KeepTheirOrderAndHexOffsets() {
    var output = "[IL]: Error [StackUnexpected]: [/a.dll : N.T::G(int32)][offset 0x0000001A][found ref 'string'][expected Int32] Unexpected type on the stack.\n"
      + "[IL]: Error [ReturnMissing]: [/a.dll : N.T::H()][offset 0x00000002] Return value missing on the stack.\n2 Error(s) Verifying /a.dll\n";
    var report = IlVerifyRunner.Read(output, 2)!;

    Assert.That(report.Findings.Select(finding => (finding.Method, finding.IlOffset)), Is.EqualTo(new[] { ("N.T::G(int32)", 0x1a), ("N.T::H()", 2) }));
    Assert.That(report.Findings[0].Message, Is.EqualTo("StackUnexpected: [found ref 'string'][expected Int32] Unexpected type on the stack."));
  }

  [TestCase("", 0, TestName = "nothing, exit 0")]
  [TestCase(Verified, 1, TestName = "verified, but exit 1")]
  [TestCase("Unhandled exception. System.IO.FileNotFoundException\n", 134, TestName = "a crash")]
  [TestCase("[IL]: Error [StackUnderflow]: [/a.dll : T::F()][offset 0x00000000] Stack underflow.\n2 Error(s) Verifying /a.dll\n", 2, TestName = "fewer findings than the summary")]
  [TestCase("0 Error(s) Verifying /a.dll\n", 2, TestName = "a summary of no findings")]
  [TestCase(Underflow, 0, TestName = "findings, but exit 0")]
  public void OutputWithoutAVerdict_IsNoReport(string output, int exitCode) => Assert.That(IlVerifyRunner.Read(output, exitCode), Is.Null);

  [Test]
  public void TheRun_IsIlverifyOverTheAssemblyWithTheReferencePack() {
    var replay = new Replay(Result(RunOutcome.Completed, 0, Verified));
    var report = IlVerifyRunner.Verify(replay, new byte[] { 1 }, "/sdk/packs/ref");

    Assert.That(report.Verifiable, Is.True);
    Assert.That(replay.Plans[0].Execute.Toolchain, Is.EqualTo("ilverify"));
    Assert.That(replay.Plans[0].Execute.Arguments, Is.EqualTo(new[] { "assembly.dll", "-r", System.IO.Path.Combine("/sdk/packs/ref", "*.dll") }));
  }

  [Test]
  public void ARejectingRun_ReadsTheFindingsFromEitherStream() {
    var report = IlVerifyRunner.Verify(new Replay(Result(RunOutcome.Completed, 2, "", Underflow)), new byte[] { 1 }, "/ref");

    Assert.That(report.Findings.Single().Method, Is.EqualTo("Hand.T::F()"));
  }

  [Test]
  public void ACrashOfIlverify_IsNeverVerifiable() {
    var error = Assert.Throws<ClrOracleException>(() => IlVerifyRunner.Verify(new Replay(Result(RunOutcome.Completed, 134, "", "Segmentation fault")), new byte[] { 1 }, "/ref"))!;

    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { "PLY3090" }));
    Assert.That(error.Diagnostics[0].Message, Does.Contain("exit code 134").And.Contain("Segmentation fault"));
  }

  [Test]
  public void AnIlverifyRunThatHitsALimit_IsPLY3090() {
    var error = Assert.Throws<ClrOracleException>(() => IlVerifyRunner.Verify(new Replay(Result(RunOutcome.TimedOut, -1)), new byte[] { 1 }, "/ref"))!;

    Assert.That(error.Diagnostics[^1].Message, Does.EndWith("ilverify ended with TimedOut"));
  }

  [Test]
  public void AMissingIlverify_IsTheProbesDiagnosticAlone() {
    var missing = new Diagnostic("PLY0021", DiagnosticSeverity.Error, "toolchain 'ilverify' is not installed");
    var error = Assert.Throws<ClrOracleException>(() => IlVerifyRunner.Verify(new Replay(Result(RunOutcome.Refused, -1, diagnostics: missing)), new byte[] { 1 }, "/ref"))!;

    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { "PLY0021" }));
  }

  [Test]
  public void TheReferencePack_IsThatOfTheRunningDotnet() {
    var directory = IlVerifyRunner.ReferenceDirectory();

    Assert.That(directory, Does.EndWith(System.IO.Path.Combine("ref", $"net{Environment.Version.Major}.{Environment.Version.Minor}")));
    Assert.That(System.IO.File.Exists(System.IO.Path.Combine(directory, "System.Runtime.dll")), Is.True, directory);
  }

  [Test]
  public void TheVerifyArguments_AreChecked() {
    Assert.Throws<ArgumentNullException>(() => IlVerifyRunner.Verify(null!, new byte[] { 1 }, "/ref"));
    Assert.Throws<ArgumentException>(() => IlVerifyRunner.Verify(new Replay(), new byte[] { 1 }, " "));
    Assert.Throws<ArgumentNullException>(() => IlVerifyRunner.Read(null!, 0));
  }

}
