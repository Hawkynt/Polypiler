using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Verification.Running.Support;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.Runners;

/// <summary>
/// The Perl runner against the locked <c>perl</c>: the fixtures of <c>tests/fixtures/runner-perl</c>
/// are checked and run as written and reproduce the images their vector files state by hand; every
/// image type the runner carries round-trips, the context is the one the profile names, results are
/// checked by kind, and every failure is reported with its code.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("pyperl")]
[RequiresToolchain(PerlRunner.Toolchain)]
public sealed class PerlRunnerCaseTests {

  internal static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "runner-perl");

  private DirectoryInfo? _workspace;

  [SetUp]
  public void CreateWorkspace() => this._workspace = Directory.CreateTempSubdirectory("polypiler-perl-");

  [TearDown]
  public void DeleteWorkspace() => this._workspace?.Delete(true);

  /// <summary>The sandbox of this host, vouched for as isolating: the fixtures are this repository's own.</summary>
  private sealed class FixtureSandbox(ISandbox inner) : ISandbox {

    public IsolationLevel Isolation => IsolationLevel.Isolated;

    public IReadOnlyList<string> CommandLine(SandboxCommand command) => inner.CommandLine(command);

    public IProcessTreeMonitor Watch(Process process, RunLimits limits) => inner.Watch(process, limits);

  }

  internal static PerlRunner Runner(string workspace, RunLimits? driverLimits = null, IToolchainResolver? toolchains = null)
    => new(new CrossLanguageRunner(new FixtureSandbox(RunnerTesting.Host), toolchains ?? RunnerTesting.Toolchains), workspace, null, driverLimits);

  internal static RunnerInput Input(string name, string source, string export, string signature, string profile = "perl/5")
    => new(new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [name] = Encoding.UTF8.GetBytes(source) }, export, NodeRunnerCaseTests.Signature(signature), profile, TrustLevel.Trusted);

  internal static RunnerInput FixtureInput(string file, string export, string signature, string profile = "perl/5")
    => Input(file, File.ReadAllText(Path.Combine(Fixtures, file)), export, signature, profile);

  private IReadOnlyList<string> Calls(RunnerInput input, params string[] images) {
    var runner = Runner(this._workspace!.FullName);
    var built = runner.Compile(input);
    Assert.That(built.Outcome, Is.EqualTo(RunOutcome.Completed), string.Join("\n", built.Diagnostics.Select(diagnostic => $"{diagnostic}: {diagnostic.Cause}")));
    return [.. runner.ExecuteFunction(built.Directory, input.Export, input.Signature, [.. images.Select(Convert.FromHexString)]).Select(NodeRunnerCaseTests.Outcome)];
  }

  private LanguageRunnerException Failure(RunnerInput input, RunLimits? limits, params string[] images) {
    var runner = Runner(this._workspace!.FullName, limits);
    var built = runner.Compile(input);
    Assert.That(built.Outcome, Is.EqualTo(RunOutcome.Completed), string.Join("\n", built.Diagnostics.Select(diagnostic => $"{diagnostic}: {diagnostic.Cause}")));
    return Assert.Throws<LanguageRunnerException>(() => runner.ExecuteFunction(built.Directory, input.Export, input.Signature, [.. images.Select(Convert.FromHexString)]))!;
  }

  private static string[] Codes(IEnumerable<Polypiler.Core.Diagnostic> diagnostics) => [.. diagnostics.Select(diagnostic => diagnostic.Code)];

  [TestCase("Add.pm", "Add.vectors.json")]
  [TestCase("Div.pm", "Div.vectors.json")]
  public void AFixture_ReproducesItsVectors(string file, string vectorFile) {
    var vectors = VectorFile.Load(Path.Combine(Fixtures, vectorFile));
    var input = FixtureInput(file, vectors.Export!, "(a: i64 in, b: i64 in) -> i64");
    var report = Runner(this._workspace!.FullName).RunVectors(input, vectors);

    Assert.That((report.Total, report.Passed), Is.EqualTo((vectors.Vectors.Count, vectors.Vectors.Count)));
  }

  [Test]
  public void ExecuteFunction_PrintsOneLinePerTupleInOrder_AndATrapDoesNotStopTheRest()
    => Assert.That(this.Calls(FixtureInput("Div.pm", "Div::div", "(a: i64 in, b: i64 in) -> i64"),
      "07000000000000000200000000000000", "01000000000000000000000000000000", "f9ffffffffffffff0200000000000000"),
      Is.EqualTo(new[] { "0300000000000000", "!divide-by-zero Illegal division by zero", "fdffffffffffffff" }));

  [Test]
  public void AnIntegerThatBecameAFloat_IsAResultTypeTrap() {
    var lines = this.Calls(FixtureInput("Add.pm", "Add::add", "(a: u64 in, b: u64 in) -> u64"), "ffffffffffffff7f0100000000000000", "ffffffffffffffff0100000000000000");

    Assert.That(lines[0], Is.EqualTo("0000000000000080"));
    Assert.That(lines[1], Does.StartWith("!result-type"));
  }

  [Test]
  public void TheContext_IsTheOneTheProfileNames() {
    Assert.That(this.Calls(FixtureInput("Ctx.pm", "Ctx::ctx", "() -> i64"), ""), Is.EqualTo(new[] { "0300000000000000" }));
    Assert.That(this.Calls(FixtureInput("Ctx.pm", "Ctx::ctx", "() -> i64", "perl/5;context=scalar"), ""), Is.EqualTo(new[] { "0300000000000000" }));
    Assert.That(this.Calls(FixtureInput("Ctx.pm", "Ctx::ctx", "() -> seq<i64>", "perl/5;context=list"), ""), Is.EqualTo(new[] { "03000000040000000000000005000000000000000600000000000000" }));
    Assert.That(this.Calls(FixtureInput("Types.pm", "Types::wanted", "() -> bool"), ""), Is.EqualTo(new[] { "00" }));
    Assert.That(this.Calls(FixtureInput("Types.pm", "Types::wanted", "() -> bool", "perl/5;context=list"), ""), Is.EqualTo(new[] { "01" }));
    Assert.That(this.Calls(FixtureInput("Types.pm", "Types::pair", "(x: i64 in) -> tuple<i64,i64>", "perl/5;context=list"), "0300000000000000"), Is.EqualTo(new[] { "03000000000000000600000000000000" }));
    Assert.That(this.Calls(FixtureInput("Ctx.pm", "Ctx::ctx", "() -> i64", "perl/5;context=list"), "")[0], Does.StartWith("!result-type"));
  }

  [TestCase("i8", "80")]
  [TestCase("u8", "ff")]
  [TestCase("i16", "0080")]
  [TestCase("u16", "ffff")]
  [TestCase("i32", "00000080")]
  [TestCase("u32", "ffffffff")]
  [TestCase("i64", "0000000000000080")]
  [TestCase("u64", "ffffffffffffffff")]
  [TestCase("f64", "000000000000f87f")]
  [TestCase("f64", "010000000000f87f")]
  [TestCase("f64", "0000000000000080")]
  [TestCase("f64", "000000000000f07f")]
  [TestCase("f64", "000000000000f0ff")]
  [TestCase("f32", "0000c07f")]
  [TestCase("f32", "0000803f")]
  [TestCase("bool", "01")]
  [TestCase("bool", "00")]
  [TestCase("char16", "ffff")]
  [TestCase("enum<u8>", "07")]
  [TestCase("utf8", "0300000061c3a4")]
  [TestCase("utf16", "020000003dd800de")]
  [TestCase("utf16", "0100000000d8")]
  [TestCase("bytes", "03000000ff0001")]
  [TestCase("bytes", "00000000")]
  [TestCase("seq<i64>", "00000000")]
  [TestCase("seq<i64>", "010000000500000000000000")]
  [TestCase("seq<f64>", "02000000000000000000f03f0000000000000080")]
  [TestCase("seq<seq<u8>>", "02000000010000000700000000")]
  [TestCase("opt<i64>", "00")]
  [TestCase("opt<i64>", "010500000000000000")]
  [TestCase("record{x:i64,y:bool}", "050000000000000001")]
  [TestCase("tuple<u8,bool>", "0701")]
  public void EveryImageType_RoundTripsThroughTheIdentity(string type, string image)
    => Assert.That(this.Calls(FixtureInput("Types.pm", "Types::id", $"(x: {type} in) -> {type}"), image), Is.EqualTo(new[] { image }));

  [Test]
  public void ASequenceOf65536Elements_RoundTrips() {
    var image = Convert.ToHexStringLower([.. BitConverter.GetBytes(65_536), .. Enumerable.Range(0, 65_536).SelectMany(index => BitConverter.GetBytes((long)index))]);

    Assert.That(this.Calls(FixtureInput("Types.pm", "Types::id", "(x: seq<i64> in) -> seq<i64>"), image), Is.EqualTo(new[] { image }));
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(10_000)]
  public void EveryTuple_GetsItsOutcomeInOrder(int count) {
    var images = Enumerable.Range(0, count).Select(index => Convert.ToHexStringLower(BitConverter.GetBytes((long)index))).ToArray();

    Assert.That(this.Calls(FixtureInput("Types.pm", "Types::id", "(x: i64 in) -> i64"), images), Is.EqualTo(images));
  }

  [Test]
  public void AnArrayReference_IsSummed()
    => Assert.That(this.Calls(FixtureInput("Sum.pm", "Sum::sum", "(values: seq<i64> in) -> i64"), "0200000002000000000000000300000000000000", "00000000"),
      Is.EqualTo(new[] { "0500000000000000", "0000000000000000" }));

  [Test]
  public void InoutArguments_AreReadBackAfterTheCall() {
    Assert.That(this.Calls(FixtureInput("Types.pm", "Types::bump", "(v: i64 inout) -> void"), "0500000000000000"), Is.EqualTo(new[] { "0600000000000000" }));
    Assert.That(this.Calls(FixtureInput("Types.pm", "Types::reverse_in_place", "(v: seq<i64> inout) -> void"), "0200000001000000000000000200000000000000"),
      Is.EqualTo(new[] { "0200000002000000000000000100000000000000" }));
    Assert.That(this.Calls(FixtureInput("Types.pm", "Types::reverse_in_place", "(v: seq<i64> in) -> void"), "0200000001000000000000000200000000000000"), Is.EqualTo(new[] { "" }));
  }

  [TestCase("Overflow", "!overflow Overflow: from the fixture")]
  [TestCase("IndexOutOfRange", "!bounds IndexOutOfRange: from the fixture")]
  [TestCase("NullReference", "!null NullReference: from the fixture")]
  [TestCase("ContractViolation", "!invalid-argument ContractViolation: from the fixture")]
  [TestCase("Unreachable", "!unreachable Unreachable: from the fixture")]
  [TestCase("Unknown", "!other:Unknownfromthefixture Unknown: from the fixture")]
  public void ADieWithAKind_IsTheClassOfTheKind(string kind, string line) {
    var image = Convert.ToHexStringLower([.. BitConverter.GetBytes(kind.Length), .. Encoding.ASCII.GetBytes(kind)]);

    Assert.That(this.Calls(FixtureInput("Traps.pm", "Traps::kind", "(kind: utf8 in) -> i64"), image), Is.EqualTo(new[] { line }));
  }

  [Test]
  public void APlainDie_AnObject_AModulusByZero_AFloat_AndUndef_AreTheirOutcomes() {
    Assert.That(this.Calls(FixtureInput("Traps.pm", "Traps::plain", "() -> i64"), ""), Is.EqualTo(new[] { "!other:customfailure custom failure" }));
    Assert.That(this.Calls(FixtureInput("Traps.pm", "Traps::object", "() -> i64"), ""), Is.EqualTo(new[] { "!other:Traps::Error Traps::Error" }));
    Assert.That(this.Calls(FixtureInput("Traps.pm", "Traps::modulus", "(a: i64 in, b: i64 in) -> i64"), "01000000000000000000000000000000"), Is.EqualTo(new[] { "!divide-by-zero Illegal modulus zero" }));
    Assert.That(this.Calls(FixtureInput("Traps.pm", "Traps::undefined", "() -> i64"), ""), Is.EqualTo(new[] { "!null Can't use an undefined value as an ARRAY reference" }));
    Assert.That(this.Calls(FixtureInput("Traps.pm", "Traps::float", "() -> i64"), ""), Is.EqualTo(new[] { "!result-type 0.5" }));
    Assert.That(this.Calls(FixtureInput("Traps.pm", "Traps::nothing", "() -> i64"), ""), Is.EqualTo(new[] { "!result-type undef" }));
    Assert.That(this.Calls(FixtureInput("Traps.pm", "Traps::nothing", "() -> opt<i64>"), ""), Is.EqualTo(new[] { "00" }));
  }

  [Test]
  public void ExitInsideTheSub_IsACrashWithItsExitCode() {
    var error = this.Failure(FixtureInput("Traps.pm", "Traps::leave", "() -> i64"), null, "");

    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { "PLY1792" }));
    Assert.That(error.Diagnostics[0].Message, Does.StartWith("the Perl driver exited with code 3"));
  }

  [Test]
  public void OutputOfTheSub_AnUndefinedSub_AShortImage_AndABigint_AreProtocolErrors() {
    Assert.That(Codes(this.Failure(FixtureInput("Traps.pm", "Traps::prints", "() -> i64"), null, "").Diagnostics), Is.EqualTo(new[] { "PLY1795" }));
    Assert.That(Codes(this.Failure(FixtureInput("Add.pm", "Add::missing", "() -> i64"), null, "").Diagnostics), Is.EqualTo(new[] { "PLY1795" }));
    Assert.That(Codes(this.Failure(FixtureInput("Add.pm", "Add::add", "(a: i64 in, b: i64 in) -> i64"), null, "0100").Diagnostics), Is.EqualTo(new[] { "PLY1795" }));
    Assert.That(Codes(this.Failure(FixtureInput("Add.pm", "Add::add", "(a: bigint in, b: i64 in) -> i64"), null, "000000000000000000000000").Diagnostics), Is.EqualTo(new[] { "PLY1795" }));
  }

  [TestCase("Broken.pm", "syntax error at Broken.pm line 3, near \"= ;\"")]
  [TestCase("Missing.pm", "BEGIN failed--compilation aborted at Missing.pm line 3.")]
  public void AModuleThatDoesNotCompile_IsABuildFailureWithItsMessages(string file, string message) {
    var built = Runner(this._workspace!.FullName).Compile(FixtureInput(file, "f", "() -> i64"));

    Assert.That(built.Outcome, Is.EqualTo(RunOutcome.BuildFailed));
    Assert.That(Codes(built.Diagnostics)[..2], Is.EqualTo(new[] { "PLY0030", "PLY1791" }));
    Assert.That(built.Diagnostics.Where(diagnostic => diagnostic.Code == "PLY1791").Select(diagnostic => diagnostic.Message), Has.Some.EqualTo("the Perl toolchain rejected the input: " + message));
    Assert.That(built.Diagnostics[1].File, Is.EqualTo(file));
  }

  [Test]
  public void AFunctionThatNeverReturns_EndsAtTheTimeLimit() {
    var error = this.Failure(FixtureInput("Spin.pm", "Spin::spin", "() -> void"), RunnerTesting.Limits(wallTime: TimeSpan.FromSeconds(5)), "");

    Assert.That(Codes(error.Diagnostics), Does.Contain("PLY0031"));
  }

  [Test]
  public void AWrongExpectation_IsExplainedWithTheValuesOfTheCall() {
    var vectors = VectorFile.Load(Path.Combine(Fixtures, "Mismatch.vectors.json"));
    var report = Runner(this._workspace!.FullName).RunVectors(FixtureInput("Add.pm", "Add::add", "(a: i64 in, b: i64 in) -> i64"), vectors);
    var diagnostics = PerlRunner.Explain(report, vectors);

    Assert.That((report.Passed, report.Verified), Is.EqualTo((0, false)));
    Assert.That(Codes(diagnostics), Is.EqualTo(new[] { "PLY0051", "PLY1794" }));
    Assert.That(diagnostics[1].Message, Is.EqualTo("call 0: expected 6, actual 5"));
  }

  [Test]
  public void TheSameCall_GivesTheSameLines() {
    var input = FixtureInput("Div.pm", "Div::div", "(a: i64 in, b: i64 in) -> i64");

    var first = this.Calls(input, "07000000000000000200000000000000", "01000000000000000000000000000000");
    var second = this.Calls(input, "07000000000000000200000000000000", "01000000000000000000000000000000");

    Assert.That(second, Is.EqualTo(first));
  }

  [Test]
  public void APerlThatIsMissing_IsRefused() {
    var lockFile = Path.Combine(this._workspace!.FullName, "toolchains.lock");
    var text = File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, ToolchainLock.RepositoryPath));
    File.WriteAllText(lockFile, text.Replace("probe: [perl, -e,", "probe: [perl-missing, -e,", StringComparison.Ordinal));
    var built = Runner(this._workspace.FullName, null, RunnerTesting.Resolver(lockFile)).Compile(FixtureInput("Add.pm", "Add::add", "(a: i64 in, b: i64 in) -> i64"));

    Assert.That((built.Outcome, Codes(built.Diagnostics)), Is.EqualTo((RunOutcome.Refused, new[] { "PLY0021" })));
  }

  [Test]
  public void ARecordedFile_NamesPerl() {
    var vectors = VectorFile.Parse("""
      {"schema":1, "fixture":"runner-perl/record", "provenance":{"kind":"published","source":"fixture","detail":"inputs only","generatedBy":"hand"},
       "export":"Add::add", "signature":{"parameters":[{"name":"a","type":"i64"},{"name":"b","type":"i64"}],"result":"i64"},
       "vectors":[{"name":"add(2, 3)","input":{"hex":"02000000000000000300000000000000"}}]}
      """, "record.vectors.json");
    var recorded = Runner(this._workspace!.FullName).Record(FixtureInput("Add.pm", "Add::add", "(a: i64 in, b: i64 in) -> i64"), vectors);

    Assert.That((recorded.Provenance.Kind, recorded.Provenance.GeneratedBy), Is.EqualTo(("reference-run", "perl")));
    Assert.That(recorded.Vectors[0].Expected, Is.EqualTo(Convert.FromHexString("0500000000000000")));
  }

  [Test]
  public void TheTestsOfADistribution_ReportTheirPassingAndFailingTests() {
    var report = Runner(this._workspace!.FullName).RunTests(Path.Combine(Fixtures, "dist"));

    Assert.That((report.Total, report.Passed, report.Failed, report.Skipped), Is.EqualTo((2, 1, 1, 0)));
    Assert.That(report.Failures.Single(), Is.EqualTo(new TestFailure("one is two", "at t/calc.t line 7.\ngot: '2'\nexpected: '1'\nLooks like you failed 1 test of 2.")));
  }

  [Test]
  public void AHelper_RunsAsAScriptOrAsAModule() {
    var script = Path.Combine(this._workspace!.FullName, "echo.pl");
    File.WriteAllText(script, "print uc(join('', <STDIN>)), @ARGV;");
    var module = Path.Combine(this._workspace.FullName, "Echo.pm");
    File.WriteAllText(module, "package Echo; print 'loaded'; 1;");
    var runner = Runner(this._workspace.FullName);

    Assert.That(Encoding.UTF8.GetString(runner.RunHelper(script, ["!"], "hello"u8.ToArray()).Stdout.Span), Is.EqualTo("HELLO!"));
    Assert.That(Encoding.UTF8.GetString(runner.RunHelper(module, [], default).Stdout.Span), Is.EqualTo("loaded"));
  }

  [Test]
  public void Execute_RunsTheScriptWithTheArguments() {
    var runner = Runner(this._workspace!.FullName);
    var built = runner.Compile(Input("main.pl", "print join('+', @ARGV), \"\\n\";", "f", "() -> void"));
    var result = runner.Execute(built, ["a", "b"]);

    Assert.That(Encoding.UTF8.GetString(result.Stdout.Span), Is.EqualTo("a+b\n"));
  }

}
