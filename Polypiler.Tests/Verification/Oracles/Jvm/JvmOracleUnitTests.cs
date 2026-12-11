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
using Polypiler.Core.Verification.Oracles.Jvm;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Tests.Verification.Oracles.Jvm;

/// <summary>
/// The JVM oracle and the verify runner without the JDK (#843): the plans they make and what they
/// make of every kind of answer, given by a runner that replays recorded ones. The acceptance project
/// runs the same against the pinned <c>jdk</c>.
/// </summary>
[TestFixture]
public sealed class JvmOracleUnitTests {

  private const string Export = "fixtures.Adler32.compute";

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
    Collected = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["harness/JvmHarness.class"] = new byte[] { 0xca, 0xfe } }
  };

  private static RunResult Ok(string stdout) => Result(RunOutcome.Completed, 0, stdout);

  private static readonly CallSignature _adler = new([new CallParameter("data", ImageType.Parse("seq<i8>"), ParameterMode.In)], ImageType.I32);

  private static readonly Dictionary<string, ReadOnlyMemory<byte>> _classes = new(StringComparer.Ordinal) { ["fixtures/Adler32.class"] = new byte[] { 1, 2, 3 } };

  private static JvmOracle Oracle(Replay replay, CallSignature? signature = null, IReadOnlyDictionary<string, string>? environment = null)
    => new(replay, _classes, Export, signature, environment: environment);

  private static OracleRequest Request(params string[] inputs)
    => new("formats/jvm/src/Adler32", [.. inputs.Select((input, index) => new TestVector($"v{index}", Convert.FromHexString(input), null))]);

  private static string[] Codes(IEnumerable<Diagnostic> diagnostics) => [.. diagnostics.Select(diagnostic => diagnostic.Code)];

  private static string Text(ReadOnlyMemory<byte> bytes) => Encoding.UTF8.GetString(bytes.Span);

  private static string Hex(string text) => Convert.ToHexStringLower(Encoding.UTF8.GetBytes(text));

  private static string ClassPath => string.Join(System.IO.Path.PathSeparator, "harness", "classes");

  [Test]
  public void TheOracle_IsTheJvmOfTheJdk_AndTheRunnerOfJvm() {
    var oracle = new JvmOracle(new Replay(Harness()), _classes, Export);

    Assert.That((oracle.Id, oracle.Kind, oracle.Producer, oracle.ReferenceFile, oracle.Language), Is.EqualTo(("jvm", OracleKind.SourceToolchain, "jdk", (string?)null, "jvm")));
    Assert.That(oracle.Toolchains, Is.EqualTo(new[] { "jdk", "java" }));
  }

  [Test]
  public void TheHarness_TravelsWithTheAssembly()
    => Assert.That(JvmOracle.Harness, Does.Contain("public final class JvmHarness").And.Contain("\"describe\"").And.Contain("\"call\"").And.Contain("\"load\""));

  [Test]
  public void TheConstructor_RefusesMissingArguments() {
    Assert.That(() => new JvmOracle(null!, _classes, Export), Throws.ArgumentNullException);
    Assert.That(() => new JvmOracle(new Replay(Harness()), null!, Export), Throws.ArgumentNullException);
    Assert.That(() => new JvmOracle(new Replay(Harness()), _classes, " "), Throws.ArgumentException);
  }

  [Test]
  public void Sources_AreCompiledForTheReleaseWithoutDebugInformation_InEnglish() {
    var replay = new Replay(Result(RunOutcome.Completed, 0) with {
      Collected = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["out/fixtures/Adler32.class"] = new byte[] { 7 }, ["out/fixtures/notes.txt"] = new byte[] { 8 } }
    });
    var build = JvmOracle.Build(replay, new Dictionary<string, ReadOnlyMemory<byte>> { ["B.java"] = new byte[] { 1 }, ["A.java"] = new byte[] { 2 } }, 17,
      environment: new Dictionary<string, string> { ["JAVA_HOME"] = "/jdk", ["JAVA_TOOL_OPTIONS"] = "-Xint" });

    Assert.That(build.Succeeded, Is.True);
    Assert.That(build.Classes.Keys, Is.EqualTo(new[] { "fixtures/Adler32.class" }));
    var step = replay.Plans[0].Build.Single();
    Assert.That(step.Toolchain, Is.EqualTo("jdk"));
    Assert.That(step.Arguments, Is.EqualTo(new[] { "-J-Duser.language=en", "-J-Duser.country=US", "--release", "17", "-g:none", "-encoding", "UTF-8", "-d", "out", "A.java", "B.java" }));
    Assert.That(step.Environment, Is.EqualTo(new Dictionary<string, string> { ["JAVA_HOME"] = "/jdk" }), "JAVA_TOOL_OPTIONS would change the compiler");
    Assert.That(replay.Plans[0].Collect, Is.EqualTo(new[] { "out" }));
  }

  [Test]
  public void ASourceThatDoesNotCompile_IsPLY3190WithJavacsErrors() {
    var output = "X.java:1: error: reached end of file while parsing\nclass X {\n         ^\n1 error";
    var replay = new Replay(Result(RunOutcome.BuildFailed, 1, diagnostics: Diagnostic.Create(RunnerDiagnostics.BuildFailed, null, "jdk", 1) with { Cause = output }));
    var build = JvmOracle.Build(replay, new Dictionary<string, ReadOnlyMemory<byte>> { ["X.java"] = Encoding.UTF8.GetBytes("class X {") }, 21);

    Assert.That((build.Succeeded, build.Classes.Count), Is.EqualTo((false, 0)));
    Assert.That(build.Diagnostics[^1].Code, Is.EqualTo("PLY3190"));
    Assert.That(build.Diagnostics[^1].Message, Is.EqualTo("JVM oracle failed for 'X.java': X.java:1: error: reached end of file while parsing"));
  }

  [Test]
  public void ABuildThatEndsWithoutCompilerErrors_NamesHowItEnded() {
    var build = JvmOracle.Build(new Replay(Result(RunOutcome.TimedOut, -1, "compiling")), new Dictionary<string, ReadOnlyMemory<byte>>(), 21);

    Assert.That(build.Diagnostics[^1].Message, Does.Contain("the build ended with TimedOut").And.Contain("compiling"));
  }

  [Test]
  public void AReleaseBeforeJava8_IsRefused()
    => Assert.That(() => JvmOracle.Build(new Replay(Harness()), new Dictionary<string, ReadOnlyMemory<byte>>(), 7), Throws.InstanceOf<ArgumentOutOfRangeException>());

  [Test]
  public async Task EachVector_GivesItsImageOrItsClassifiedTrapLine() {
    var arithmetic = "!raw java.lang.ArithmeticException ArithmeticException,RuntimeException,Exception,Throwable " + Hex("/ by zero");
    var replay = new Replay(Harness(), Ok("p0 in seq<i8> -> i32\n"), Ok($"27014d02\n{arithmetic}\n"));
    var result = await Oracle(replay, environment: new Dictionary<string, string> { ["JAVA_HOME"] = "/jdk", ["_JAVA_OPTIONS"] = "-Xint" }).EvaluateAsync(Request("03000000616263", "00000000"));

    Assert.That(result.Succeeded, Is.True);
    Assert.That(result.Outputs.Select(Convert.ToHexStringLower), Is.EqualTo(new[] { "27014d02", Hex("!divide-by-zero java.lang.ArithmeticException") }));
    var build = replay.Plans[0].Build.Single();
    Assert.That((build.Toolchain, build.Arguments[^3], build.Arguments[^2], build.Arguments[^1]), Is.EqualTo(("jdk", "-d", "harness", "JvmHarness.java")));
    var call = replay.Plans[2].Execute;
    Assert.That(call.Toolchain, Is.EqualTo("java"));
    Assert.That(call.Arguments, Is.EqualTo(new[] { "-XX:-UsePerfData", "-Xverify:all", "-cp", ClassPath, "JvmHarness", "call", Export, "in:seq<i8>", "->", "i32" }));
    Assert.That(call.Environment, Is.EqualTo(new Dictionary<string, string> { ["JAVA_HOME"] = "/jdk" }));
    Assert.That(replay.Plans[2].Files.Keys, Is.EquivalentTo(new[] { "harness/JvmHarness.class", "classes/fixtures/Adler32.class" }));
    Assert.That(Text(replay.Plans[2].Execute.Stdin), Is.EqualTo("03000000616263\n00000000\n"));
  }

  [TestCase("!raw java.lang.NullPointerException NullPointerException,RuntimeException,Exception,Throwable -", "!null java.lang.NullPointerException")]
  [TestCase("!raw java.lang.ArithmeticException ArithmeticException,RuntimeException,Exception,Throwable 2f206279207a65726f", "!divide-by-zero java.lang.ArithmeticException")]
  [TestCase("!raw java.lang.ArithmeticException ArithmeticException,RuntimeException,Exception,Throwable -", "!overflow java.lang.ArithmeticException")]
  [TestCase("!raw java.lang.ArrayIndexOutOfBoundsException ArrayIndexOutOfBoundsException,IndexOutOfBoundsException,RuntimeException -", "!bounds java.lang.ArrayIndexOutOfBoundsException")]
  [TestCase("!raw java.lang.StackOverflowError StackOverflowError,VirtualMachineError,Error,Throwable -", "!other:StackOverflowError java.lang.StackOverflowError")]
  [TestCase("!raw fixtures.Kinds$Oops Oops,Exception,Throwable -", "!other:Oops fixtures.Kinds$Oops")]
  [TestCase("27014d02", "27014d02")]
  [TestCase("!raw java.lang.Error Error,Throwable", "!raw java.lang.Error Error,Throwable")]
  [TestCase("!raw java.lang.Error Error,Throwable zz", "!raw java.lang.Error Error,Throwable zz")]
  public void AHarnessLine_IsClassifiedByTheJavaTable(string line, string expected) => Assert.That(JvmOracle.Classify(line), Is.EqualTo(expected));

  [Test]
  public async Task AGivenSignature_IsTheCallers_AndMarksArraysForObservationOrNull() {
    var signature = new CallSignature([new CallParameter("data", ImageType.Parse("opt<seq<i8>>"), ParameterMode.InOut)], null);
    var replay = new Replay(Harness(), Ok("01020000000001\n"));
    var result = await Oracle(replay, signature).EvaluateAsync(Request("0102000000ff00"));

    Assert.That(result.Outputs.Select(Convert.ToHexStringLower), Is.EqualTo(new[] { "01020000000001" }));
    Assert.That(replay.Plans, Has.Count.EqualTo(2), "no describe run");
    Assert.That(replay.Plans[1].Execute.Arguments.Skip(7), Is.EqualTo(new[] { "inout:opt<seq<i8>>", "->", "void" }));
  }

  [Test]
  public void TheDerivedSignature_IsEveryParameterIn_AndReadsAVoidResult() {
    var signature = Oracle(new Replay(Harness(), Ok("p0 in seq<i8> p1 in i32 -> void\n"))).Signature();

    Assert.That(signature.Parameters.Select(parameter => (parameter.Name, parameter.Type.ToString(), parameter.Mode)),
      Is.EqualTo(new[] { ("p0", "seq<i8>", ParameterMode.In), ("p1", "i32", ParameterMode.In) }));
    Assert.That(signature.Result, Is.Null);
  }

  [TestCase("unsupported 0 Ljava/lang/String;", "parameter 0 has type Ljava/lang/String;")]
  [TestCase("unsupported this Lfixtures/Kinds;", "parameter this has type Lfixtures/Kinds;")]
  [TestCase("unsupported 0 [[I", "parameter 0 has type [[I")]
  public async Task AnExportTheHarnessCannotInvoke_IsPLY3191AndNoResultLine(string stderr, string message) {
    var result = await Oracle(new Replay(Harness(), Result(RunOutcome.Completed, 3, "", stderr + "\n"))).EvaluateAsync(Request("00"));

    Assert.That(result.Outputs, Is.Empty);
    Assert.That(Codes(result.Diagnostics), Is.EqualTo(new[] { "PLY3191" }));
    Assert.That(result.Diagnostics[0].Message, Is.EqualTo($"the JVM harness cannot invoke '{Export}': {message}"));
    Assert.That(result.Diagnostics[0].ExitCode, Is.EqualTo(ExitCode.OracleFailure));
  }

  [Test]
  public async Task AHarnessThatDoesNotCompile_IsPLY3190() {
    var result = await Oracle(new Replay(Result(RunOutcome.BuildFailed, 1, "", "no javac"))).EvaluateAsync(Request("00"));

    Assert.That(Codes(result.Diagnostics), Is.EqualTo(new[] { "PLY3190" }));
    Assert.That(result.Diagnostics[0].Message, Does.Contain("the harness build ended with BuildFailed").And.Contain("no javac"));
  }

  [Test]
  public async Task AHarnessBuildWithoutClasses_IsPLY3190() {
    var result = await Oracle(new Replay(Result(RunOutcome.Completed, 0))).EvaluateAsync(Request("00"));

    Assert.That(Codes(result.Diagnostics), Is.EqualTo(new[] { "PLY3190" }));
  }

  [TestCase(RunOutcome.TimedOut, "time limit")]
  [TestCase(RunOutcome.MemoryExceeded, "memory limit")]
  [TestCase(RunOutcome.OutputExceeded, "output limit")]
  [TestCase(RunOutcome.Refused, "the run ended with Refused")]
  public async Task ACallThatHitsALimit_IsPLY3190WithTheLimit(RunOutcome outcome, string cause) {
    var result = await Oracle(new Replay(Harness(), Ok("-> void\n"), Result(outcome, -1))).EvaluateAsync(Request(""));

    Assert.That(Codes(result.Diagnostics), Is.EqualTo(new[] { "PLY3190" }));
    Assert.That(result.Diagnostics[0].Message, Does.EndWith(cause));
  }

  [Test]
  public async Task ADescribeThatHitsALimit_IsPLY3190() {
    var result = await Oracle(new Replay(Harness(), Result(RunOutcome.TimedOut, -1))).EvaluateAsync(Request("00"));

    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] { $"JVM oracle failed for '{Export}': time limit" }));
  }

  [TestCase(2, "the class path has no class 'fixtures.Adler32'", "the class path has no class 'fixtures.Adler32'")]
  [TestCase(134, "# A fatal error has been detected", "the harness ended with exit code 134: # A fatal error has been detected")]
  [TestCase(3, "something else", "the harness ended with exit code 3: something else")]
  [TestCase(3, "unsupported 0", "the harness ended with exit code 3: unsupported 0")]
  public async Task AHarnessThatEndsWithACodeOfItsOwn_IsPLY3190(int exitCode, string stderr, string cause) {
    var result = await Oracle(new Replay(Harness(), Ok("p0 in seq<i8> -> i32\n"), Result(RunOutcome.Completed, exitCode, "", stderr))).EvaluateAsync(Request("00000000"));

    Assert.That(Codes(result.Diagnostics), Is.EqualTo(new[] { "PLY3190" }));
    Assert.That(result.Diagnostics[0].Message, Does.EndWith(cause));
  }

  [Test]
  public async Task OutputOffTheProtocol_IsPLY3190() {
    var result = await Oracle(new Replay(Harness(), Ok("zz\n")), _adler).EvaluateAsync(Request("00000000"));

    Assert.That(Codes(result.Diagnostics), Is.EqualTo(new[] { "PLY3190" }));
    Assert.That(result.Diagnostics[0].Message, Does.Contain("does not follow the protocol"));
  }

  [Test]
  public async Task AnInputThatDoesNotFit_IsPLY3190BeforeAnyCall() {
    var result = await Oracle(new Replay(Harness()), _adler).EvaluateAsync(Request("ff"));

    Assert.That(Codes(result.Diagnostics), Is.EqualTo(new[] { "PLY3190" }));
    Assert.That(result.Diagnostics[0].Message, Does.Contain("does not fit the signature"));
  }

  [Test]
  public async Task AnOutParameter_IsPLY3191() {
    var signature = new CallSignature([new CallParameter("a", ImageType.I32, ParameterMode.Out)], ImageType.I32);
    var result = await Oracle(new Replay(Harness()), signature).EvaluateAsync(Request(""));

    Assert.That(Codes(result.Diagnostics), Is.EqualTo(new[] { "PLY3191" }));
    Assert.That(result.Diagnostics[0].Message, Does.EndWith("parameter 0 has type out i32"));
  }

  [Test]
  public void ACancelledEvaluation_Throws()
    => Assert.ThrowsAsync<OperationCanceledException>(() => Oracle(new Replay(Harness())).EvaluateAsync(Request(), new CancellationToken(true)));

  [Test]
  public void CompileAndExecute_RunTheHarness() {
    var replay = new Replay(Harness(), Ok("done\n"));
    var oracle = Oracle(replay);
    var input = new RunnerInput(new Dictionary<string, ReadOnlyMemory<byte>>(), Export, _adler, "jvm", TrustLevel.Trusted);
    var compiled = oracle.Compile(input);
    var run = oracle.Execute(compiled, ["describe", Export]);

    Assert.That((compiled.Outcome, Text(run.Stdout)), Is.EqualTo((RunOutcome.Completed, "done\n")));
    Assert.That(replay.Plans[1].Execute.Arguments.Skip(4), Is.EqualTo(new[] { "JvmHarness", "describe", Export }));
  }

  [Test]
  public void ACompileWhoseHarnessDoesNotCompile_IsBuildFailed() {
    var compiled = Oracle(new Replay(Result(RunOutcome.TimedOut, -1))).Compile(new RunnerInput(new Dictionary<string, ReadOnlyMemory<byte>>(), Export, _adler, "jvm", TrustLevel.Trusted));

    Assert.That((compiled.Outcome, Codes(compiled.Diagnostics)), Is.EqualTo((RunOutcome.BuildFailed, new[] { "PLY3190" })));
  }

  [Test]
  public void Classes_HaveNoTestRunner()
    => Assert.Throws<NotSupportedException>(() => Oracle(new Replay(Harness())).RunTests("."));

  [Test]
  public void ATrapOutcome_IsItsLine()
    => Assert.That(Encoding.UTF8.GetString(JvmOracle.Image(new CallOutcome(null, TrapClass.Parse("divide-by-zero")) { NativeTrapName = "java.lang.ArithmeticException" })),
      Is.EqualTo("!divide-by-zero java.lang.ArithmeticException"));

  [Test]
  public void AnAcceptedClass_HasNoDiagnostics() {
    var report = JvmVerifyRunner.Read("accepted\n", "", 0)!;

    Assert.That(report, Is.EqualTo(new JvmVerifyReport(true, null, null)));
    Assert.That(report.Diagnostics("fixtures.Adler32"), Is.Empty);
  }

  [Test]
  public void ARejectedClass_IsPLY3192WithTheErrorClass() {
    var report = JvmVerifyRunner.Read("", "rejected java.lang.VerifyError Operand stack underflow\n", 4)!;

    Assert.That(report, Is.EqualTo(new JvmVerifyReport(false, "java.lang.VerifyError", "Operand stack underflow")));
    Assert.That(report.Diagnostics("fixtures.BadStack").Select(diagnostic => (diagnostic.Code, diagnostic.Message, diagnostic.ExitCode)),
      Is.EqualTo(new[] { ("PLY3192", "the JVM rejects class 'fixtures.BadStack': java.lang.VerifyError: Operand stack underflow", (ExitCode?)ExitCode.TargetBuildFailure) }));
    Assert.That(JvmVerifyRunner.Read("", "rejected java.lang.ClassFormatError\n", 4), Is.EqualTo(new JvmVerifyReport(false, "java.lang.ClassFormatError", "")));
  }

  [TestCase("", "", 0, TestName = "nothing, exit 0")]
  [TestCase("accepted\n", "", 1, TestName = "accepted, but exit 1")]
  [TestCase("", "rejected java.lang.VerifyError x\n", 0, TestName = "rejected, but exit 0")]
  [TestCase("", "rejected java.lang.VerifyError x\n", 134, TestName = "rejected, but a crash")]
  [TestCase("", "Error: Could not find or load main class JvmHarness\n", 4, TestName = "no verdict, exit 4")]
  [TestCase("", "rejected \n", 4, TestName = "no error class")]
  public void OutputWithoutAVerdict_IsNoReport(string stdout, string stderr, int exitCode) => Assert.That(JvmVerifyRunner.Read(stdout, stderr, exitCode), Is.Null);

  [Test]
  public void TheLoad_CompilesTheHarness_ThenLoadsTheClassUnderFullVerification() {
    var replay = new Replay(Harness(), Ok("accepted\n"));
    var report = JvmVerifyRunner.Verify(replay, _classes, "fixtures.Adler32");

    Assert.That(report.Accepted, Is.True);
    Assert.That(replay.Plans[1].Execute.Toolchain, Is.EqualTo("java"));
    Assert.That(replay.Plans[1].Execute.Arguments, Is.EqualTo(new[] { "-XX:-UsePerfData", "-Xverify:all", "-cp", ClassPath, "JvmHarness", "load", "fixtures.Adler32" }));
  }

  [Test]
  public void ACrashOfTheJvm_IsNeverAccepted() {
    var error = Assert.Throws<JvmOracleException>(() => JvmVerifyRunner.Verify(new Replay(Harness(), Result(RunOutcome.Completed, 134, "", "SIGSEGV")), _classes, "fixtures.Adler32"))!;

    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { "PLY3190" }));
    Assert.That(error.Diagnostics[0].Message, Does.Contain("exit code 134").And.Contain("SIGSEGV"));
  }

  [Test]
  public void ALoadThatHitsALimit_IsPLY3190() {
    var error = Assert.Throws<JvmOracleException>(() => JvmVerifyRunner.Verify(new Replay(Harness(), Result(RunOutcome.TimedOut, -1)), _classes, "fixtures.Adler32"))!;

    Assert.That(error.Diagnostics.Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] { "JVM oracle failed for 'fixtures.Adler32': time limit" }));
  }

  [Test]
  public void AJvmThatIsNotInstalled_IsTheRunnersDiagnosticAlone() {
    var missing = new Diagnostic("PLY0021", DiagnosticSeverity.Error, "toolchain 'java' is not installed");
    var error = Assert.Throws<JvmOracleException>(() => JvmVerifyRunner.Verify(new Replay(Harness(), Result(RunOutcome.Refused, -1, diagnostics: missing)), _classes, "fixtures.Adler32"))!;

    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { "PLY0021" }));
  }

  [Test]
  public void TheVerifier_RefusesMissingArguments() {
    Assert.That(() => JvmVerifyRunner.Verify(null!, _classes, "a.B"), Throws.ArgumentNullException);
    Assert.That(() => JvmVerifyRunner.Verify(new Replay(Harness()), null!, "a.B"), Throws.ArgumentNullException);
    Assert.That(() => JvmVerifyRunner.Verify(new Replay(Harness()), _classes, ""), Throws.ArgumentException);
    Assert.That(() => JvmVerifyRunner.Read(null!, "", 0), Throws.ArgumentNullException);
    Assert.That(() => JvmVerifyRunner.Read("", null!, 0), Throws.ArgumentNullException);
  }

}
