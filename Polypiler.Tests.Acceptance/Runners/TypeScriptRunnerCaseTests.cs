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
/// The TypeScript runner against the locked <c>typescript</c> and <c>node</c>: the fixtures of
/// <c>tests/fixtures/runner-typescript</c> are compiled as written and reproduce the images their
/// vector files state by hand; the rows of the derivation and trap tables, the integer widths a
/// <c>number</c> carries, the parameter modes and every failure are reported with their codes.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("js")]
[RequiresToolchain(TypeScriptRunner.Node), RequiresToolchain(TypeScriptRunner.TypeScript)]
public sealed class TypeScriptRunnerCaseTests {

  internal static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "runner-typescript");

  private DirectoryInfo? _workspace;

  [SetUp]
  public void CreateWorkspace() => this._workspace = Directory.CreateTempSubdirectory("polypiler-typescript-");

  [TearDown]
  public void DeleteWorkspace() => this._workspace?.Delete(true);

  /// <summary>
  /// The sandbox of this host, vouched for as isolating: the fixtures are this repository's own, so a
  /// host without isolation runs the untrusted calls of <see cref="LanguageRunnerBase.ExecuteFunction(string, string, CallSignature, IReadOnlyList{byte[]})"/> all the same.
  /// </summary>
  private sealed class FixtureSandbox(ISandbox inner) : ISandbox {

    public IsolationLevel Isolation => IsolationLevel.Isolated;

    public IReadOnlyList<string> CommandLine(SandboxCommand command) => inner.CommandLine(command);

    public IProcessTreeMonitor Watch(Process process, RunLimits limits) => inner.Watch(process, limits);

  }

  internal static TypeScriptRunner Runner(string workspace, RunLimits? driverLimits = null, IToolchainResolver? toolchains = null)
    => new(new CrossLanguageRunner(new FixtureSandbox(RunnerTesting.Host), toolchains ?? RunnerTesting.Toolchains), workspace, null, driverLimits);

  internal static Dictionary<string, ReadOnlyMemory<byte>> Files(string name, string source)
    => new(StringComparer.Ordinal) { [name] = Encoding.UTF8.GetBytes(source) };

  internal static RunnerInput Input(string name, string source, string export, string signature)
    => new(Files(name, source), export, NodeRunnerCaseTests.Signature(signature), "typescript", TrustLevel.Trusted);

  internal static RunnerInput FixtureInput(string file, string export, string signature)
    => Input(file, File.ReadAllText(Path.Combine(Fixtures, file)), export, signature);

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

  [Test]
  public void TheAdlerFixture_ReproducesItsVectors() {
    var vectors = VectorFile.Load(Path.Combine(Fixtures, "adler32.vectors.json"));
    var report = Runner(this._workspace!.FullName).RunVectors(FixtureInput("adler32.ts", "adler32", "(data: bytes in) -> u32"), vectors);

    Assert.That((report.Total, report.Passed), Is.EqualTo((3, 3)));
    Assert.That(report.Outcomes.Select(outcome => outcome.ActualHex), Is.EqualTo(new[] { "01000000", "27014d02", "9803e611" }));
  }

  [Test]
  public void ExecuteFunction_ReturnsOneOutcomePerTupleInCallOrder() {
    var signature = Runner(this._workspace!.FullName).Derive(Files("add.ts", File.ReadAllText(Path.Combine(Fixtures, "add.ts"))), "add");

    Assert.That(signature.ToString(), Is.EqualTo(NodeRunnerCaseTests.Signature("(a: f64 in, b: f64 in) -> f64").ToString()));
    Assert.That(this.Calls(FixtureInput("add.ts", "add", "(a: f64 in, b: f64 in) -> f64"),
      "9a9999999999b93f9a9999999999c93f", "00000000000000800000000000000000", "0000c0ffffffdf41000000000000f03f"),
      Is.EqualTo(new[] { "343333333333d33f", "0000000000000000", "000000000000e041" }));
  }

  [Test]
  public void ANumber_TravelsAtTheIntegerWidthTheSignatureNames()
    => Assert.That(this.Calls(FixtureInput("mix32.ts", "mix", "(x: u32 in, k: u32 in) -> u32"), "0100000000000000"), Is.EqualTo(new[] { "b179379e" }));

  [TestCase("0000000000000080", "0000000000000080")]
  [TestCase("000000000000f87f", "000000000000f87f")]
  [TestCase("000000000000f07f", "000000000000f07f")]
  [TestCase("000000000000f0ff", "000000000000f0ff")]
  [TestCase("0100000000000000", "0100000000000000")]
  public void TheEdgeValuesOfAnF64_KeepTheirBits(string input, string output)
    => Assert.That(this.Calls(FixtureInput("add.ts", "echo", "(x: f64 in) -> f64"), input), Is.EqualTo(new[] { output }));

  [Test]
  public void TheLimitsOfTheIntegerTypes_AreKeptAndAResultOutsideIsAResultTypeTrap() {
    Assert.That(this.Calls(FixtureInput("add.ts", "echo", "(x: u32 in) -> u32"), "ffffffff"), Is.EqualTo(new[] { "ffffffff" }));
    Assert.That(this.Calls(FixtureInput("add.ts", "echo", "(x: i8 in) -> i8"), "80"), Is.EqualTo(new[] { "80" }));
    Assert.That(this.Calls(FixtureInput("add.ts", "add", "(a: u32 in, b: u32 in) -> u32"), "ffffffff01000000")[0], Does.StartWith("!result-type "));
    Assert.That(this.Calls(FixtureInput("add.ts", "add", "(a: f64 in, b: f64 in) -> u32"), "000000000000d03f000000000000d03f")[0], Does.StartWith("!result-type "));
  }

  [Test]
  public void AU64BeyondTwoToTheFiftyThird_IsABigint()
    => Assert.That(this.Calls(FixtureInput("wide.ts", "same", "(x: u64 in) -> u64"), "ffffffffffffffff"), Is.EqualTo(new[] { "ffffffffffffffff" }));

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(10_000)]
  public void EveryTuple_GetsItsOutcomeInOrder(int count) {
    var images = Enumerable.Range(0, count).Select(index => Convert.ToHexStringLower(BitConverter.GetBytes((double)index))).ToArray();

    Assert.That(this.Calls(FixtureInput("add.ts", "echo", "(x: f64 in) -> f64"), images), Is.EqualTo(images));
  }

  [TestCase("total", "00", "000000000000f0bf")]
  [TestCase("total", "0100000000", "0000000000000000")]
  [TestCase("total", "0101000000000000000000f83f", "000000000000f83f")]
  [TestCase("reverse", "00000000", "00000000")]
  [TestCase("reverse", "03000000010203", "03000000030201")]
  [TestCase("isArray", "01000000000000000000f03f", "01")]
  [TestCase("swap", "000000000000004001", "010000000000000040")]
  [TestCase("manhattan", "000000000000f0bf0000000000000040", "0000000000000840")]
  [TestCase("label", "010103000000610062006300", "040000002b00610062006300")]
  [TestCase("label", "0000", "020000002d003f00")]
  [TestCase("scale", "020000000000803f00000040000000000000f03f", "020000000000803f00000040")]
  [TestCase("first", "01000000ffffffffffffffff", "09000000ffffffffffffffff00")]
  public void EveryRowOfTheDerivationTable_RoundTrips(string export, string input, string output) {
    var files = Files("wide.ts", File.ReadAllText(Path.Combine(Fixtures, "wide.ts")));
    var runner = Runner(this._workspace!.FullName);
    var signature = runner.Derive(files, export);
    var built = runner.Compile(new(files, export, signature, "typescript", TrustLevel.Trusted));

    Assert.That(runner.ExecuteFunction(built.Directory, export, signature, [Convert.FromHexString(input)]).Select(NodeRunnerCaseTests.Outcome), Is.EqualTo(new[] { output }));
  }

  [Test]
  public void TheDerivedSignatures_FollowTheTable() {
    var files = Files("wide.ts", File.ReadAllText(Path.Combine(Fixtures, "wide.ts")));
    var runner = Runner(this._workspace!.FullName);
    string Derived(string export) => runner.Derive(files, export).ToString();

    Assert.Multiple(() => {
      Assert.That(Derived("same"), Is.EqualTo("(x: bigint in) -> bigint"));
      Assert.That(Derived("scale"), Is.EqualTo("(values: seq<f32> in, factor: f64 in) -> seq<f32>"));
      Assert.That(Derived("reverse"), Is.EqualTo("(bytes: bytes in) -> bytes"));
      Assert.That(Derived("total"), Is.EqualTo("(values: opt<seq<f64>> in) -> f64"));
      Assert.That(Derived("fill"), Is.EqualTo("(values: seq<f64> in) -> void"));
      Assert.That(Derived("swap"), Is.EqualTo("(pair: tuple<f64,bool> in) -> tuple<bool,f64>"));
      Assert.That(Derived("manhattan"), Is.EqualTo("(point: record{x:f64,y:f64} in) -> f64"));
      Assert.That(Derived("label"), Is.EqualTo("(flag: bool in, name: opt<utf16> in) -> utf16"));
      Assert.That(Derived("first"), Is.EqualTo("(values: seq<u64> in) -> bigint"));
    });
  }

  [TestCase(ParameterMode.In, "")]
  [TestCase(ParameterMode.InOut, "0200000000000000000000000000000000000040")]
  public void AnArrayTheCallWrites_IsPartOfTheOutputOnlyWhenInout(ParameterMode mode, string output) {
    var source = File.ReadAllText(Path.Combine(Fixtures, "wide.ts"));
    var input = Input("wide.ts", source, "fill", "(values: seq<f64> in) -> void") with { Signature = new([new("values", ImageType.Seq(ImageType.F64), mode)], null) };

    Assert.That(this.Calls(input, "02000000000000000000f03f000000000000f03f"), Is.EqualTo(new[] { output }));
  }

  [TestCase("broken-syntax.ts", "TS1005", "broken-syntax.ts(1,29): TS1005: ',' expected.")]
  [TestCase("broken-types.ts", "TS2322", "broken-types.ts(1,14): TS2322: Type 'string' is not assignable to type 'number'.")]
  public void ACompilerError_IsABuildFailureWithItsIdAndRange(string file, string id, string message) {
    var built = Runner(this._workspace!.FullName).Compile(FixtureInput(file, "f", "() -> f64"));
    var rejection = built.Diagnostics.First(diagnostic => diagnostic.Code == TypeScriptRunnerDiagnostics.Rejected.Code);

    Assert.That(built.Outcome, Is.EqualTo(RunOutcome.BuildFailed));
    Assert.That(Codes(built.Diagnostics)[..2], Is.EqualTo(new[] { "PLY0030", "PLY1991" }));
    Assert.That((rejection.Message, rejection.File, rejection.Line), Is.EqualTo(($"the TypeScript compiler rejected the input: {message}", file, 1)));
    Assert.That(rejection.Message, Does.Contain(id));
  }

  [Test]
  public void APackageWithDependencies_IsRefusedAndNothingIsInstalled() {
    var directory = Path.Combine(Fixtures, "with-deps");
    var files = Directory.EnumerateFiles(directory).ToDictionary(path => Path.GetFileName(path), path => (ReadOnlyMemory<byte>)File.ReadAllBytes(path), StringComparer.Ordinal);
    var runner = Runner(this._workspace!.FullName);
    var built = runner.Compile(new(files, "id", NodeRunnerCaseTests.Signature("(x: f64 in) -> f64"), "typescript", TrustLevel.Trusted));

    Assert.That((built.Outcome, Codes(built.Diagnostics).Single()), Is.EqualTo((RunOutcome.Refused, "PLY1996")));
    Assert.That(Directory.Exists(built.Directory), Is.False);
    Assert.That(Codes(Assert.Throws<LanguageRunnerException>(() => runner.RunTests(directory))!.Diagnostics), Is.EqualTo(new[] { "PLY1996" }));
  }

  /// <summary>The time limit is reported wherever it falls: before the driver starts, and while the function runs (#2878).</summary>
  [TestCase(1)]
  [TestCase(5000)]
  public void AFunctionThatNeverReturns_EndsAtTheTimeLimit(int milliseconds) {
    var error = this.Failure(FixtureInput("spin.ts", "spin", "() -> void"), RunnerTesting.Limits(wallTime: TimeSpan.FromMilliseconds(milliseconds)), "");

    Assert.That(Codes(error.Diagnostics), Does.Contain("PLY0031"));
  }

  [Test]
  public void AFloodOfOutput_EndsAtTheOutputLimit() {
    var input = Input("flood.ts", "for (let index = 0; index < 100000; ++index) console.log('x'.repeat(100));\nexport function f(): number { return 1; }\n", "f", "() -> f64");

    Assert.That(Codes(this.Failure(input, RunnerTesting.Limits(outputBytes: 1 << 16), "").Diagnostics), Does.Contain("PLY0033"));
  }

  [Test]
  public void AModuleThatExitsWhileItLoads_IsACrashWithItsExitCode() {
    var error = this.Failure(FixtureInput("exits.ts", "f", "() -> f64"), null, "");

    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { "PLY1992" }));
    Assert.That(error.Diagnostics[0].Message, Does.StartWith("the TypeScript driver exited with code 3: "));
  }

  [TestCase(0, "!other:Error Error")]
  [TestCase(1, "!other:TypeError TypeError")]
  [TestCase(2, "!bounds RangeError")]
  [TestCase(3, "!invalid-argument RangeError")]
  [TestCase(4, "!divide-by-zero RangeError")]
  [TestCase(5, "!other:string string")]
  [TestCase(6, "!bounds RangeError")]
  public void EveryRowOfTheTrapTable_IsAnOutcome_AndTheRunContinues(int kind, string trap)
    => Assert.That(this.Calls(FixtureInput("throws.ts", "fail", "(kind: f64 in) -> f64"), Convert.ToHexStringLower(BitConverter.GetBytes((double)kind)), "0000000000001c40"),
      Is.EqualTo(new[] { trap, "0000000000001c40" }));

  [Test]
  public void AnErrorOfItsOwnClass_IsOtherWithItsConstructorName()
    => Assert.That(this.Calls(FixtureInput("throws.ts", "custom", "() -> f64"), ""), Is.EqualTo(new[] { "!other:Custom Custom" }));

  [Test]
  public void AWrongExpectation_IsExplainedWithTheValuesOfTheCall() {
    var vectors = VectorFile.Load(Path.Combine(Fixtures, "mismatch.vectors.json"));
    var report = Runner(this._workspace!.FullName).RunVectors(FixtureInput("adler32.ts", "adler32", "(data: bytes in) -> u32"), vectors);
    var diagnostics = TypeScriptRunner.Explain(report, vectors);

    Assert.That((report.Passed, report.Verified), Is.EqualTo((0, false)));
    Assert.That(Codes(diagnostics), Is.EqualTo(new[] { "PLY0051", "PLY1994" }));
    Assert.That(diagnostics[1].Message, Is.EqualTo($"call 0: expected {0x11E60399u}, actual {0x11E60398u}"));
  }

  [Test]
  public void OutputOfTheFunction_AMissingExport_AndAShortImage_AreProtocolErrors() {
    Assert.That(Codes(this.Failure(FixtureInput("prints.ts", "noisy", "(x: f64 in) -> f64"), null, "0000000000000000").Diagnostics), Is.EqualTo(new[] { "PLY1995" }));
    Assert.That(Codes(this.Failure(FixtureInput("add.ts", "missing", "(x: f64 in) -> f64"), null, "0000000000000000").Diagnostics), Is.EqualTo(new[] { "PLY1995" }));
    Assert.That(Codes(this.Failure(FixtureInput("add.ts", "echo", "(x: f64 in) -> f64"), null, "000000").Diagnostics), Is.EqualTo(new[] { "PLY1995" }));
    Assert.That(Codes(this.Failure(FixtureInput("add.ts", "echo", "(x: utf16 in) -> f64"), null, "00000000").Diagnostics), Is.EqualTo(new[] { "PLY1995" }));
  }

  /// <summary>A compiler that is missing is <c>PLY0021</c>; one of another version is run all the same, as the resolver of #47 decides, and the toolchain probe reports it.</summary>
  [Test]
  public void ACompilerThatIsMissing_IsRefused() {
    var lockFile = Path.Combine(this._workspace!.FullName, "toolchains.lock");
    var text = File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, ToolchainLock.RepositoryPath)).ReplaceLineEndings("\n");
    var entry = text.IndexOf("\n  typescript:\n", StringComparison.Ordinal);
    var section = text[entry..text.IndexOf("source:", entry, StringComparison.Ordinal)];
    File.WriteAllText(lockFile, text.Replace(section, section.Replace("probe: [tsc,", "probe: [tsc-missing,", StringComparison.Ordinal), StringComparison.Ordinal));
    var built = Runner(this._workspace.FullName, null, RunnerTesting.Resolver(lockFile)).Compile(FixtureInput("add.ts", "add", "(a: f64 in, b: f64 in) -> f64"));

    Assert.That((built.Outcome, Codes(built.Diagnostics)), Is.EqualTo((RunOutcome.Refused, new[] { "PLY0021" })));
  }

  [Test]
  public void ARecordedFile_NamesNode() {
    var vectors = VectorFile.Parse("""
      {"schema":1, "fixture":"runner-typescript/record", "provenance":{"kind":"published","source":"fixture","detail":"inputs only","generatedBy":"hand"},
       "export":"adler32", "signature":{"parameters":[{"name":"data","type":"bytes"}],"result":"u32"},
       "vectors":[{"name":"Wikipedia","input":{"hex":"0900000057696b697065646961"}}]}
      """, "record.vectors.json");
    var recorded = Runner(this._workspace!.FullName).Record(FixtureInput("adler32.ts", "adler32", "(data: bytes in) -> u32"), vectors);

    Assert.That((recorded.Provenance.Kind, recorded.Provenance.GeneratedBy), Is.EqualTo(("reference-run", "node")));
    Assert.That(recorded.Vectors[0].Expected, Is.EqualTo(Convert.FromHexString("9803e611")));
  }

  [Test]
  public void TheNodeTestSuite_ReportsItsPassingAndFailingTests() {
    var report = Runner(this._workspace!.FullName).RunTests(Path.Combine(Fixtures, "tests"));

    Assert.That((report.Total, report.Passed, report.Failed, report.Skipped), Is.EqualTo((3, 2, 1, 0)));
    Assert.That(report.Failures.Single().Name, Is.EqualTo("one is two"));
  }

  [Test]
  public void ATestPackageThatDoesNotCompile_IsRejected() {
    var package = Path.Combine(this._workspace!.FullName, "package");
    Directory.CreateDirectory(package);
    File.WriteAllText(Path.Combine(package, "broken.test.ts"), "export const x: number = 'a';\n");

    Assert.That(Codes(Assert.Throws<LanguageRunnerException>(() => Runner(this._workspace.FullName).RunTests(package))!.Diagnostics), Is.EqualTo(new[] { "PLY0030", "PLY1991" }));
  }

  [Test]
  public void AHelper_RunsWithItsStandardInput() {
    var helper = Path.Combine(this._workspace!.FullName, "echo-helper.mjs");
    File.WriteAllText(helper, "process.stdin.pipe(process.stdout);");
    var result = Runner(this._workspace.FullName).RunHelper(helper, [], "hello"u8.ToArray());

    Assert.That((result.ExitCode, Encoding.UTF8.GetString(result.Stdout.Span)), Is.EqualTo((0, "hello")));
  }

  [Test]
  public void Execute_RunsTheCompiledEntryModuleWithTheArguments() {
    var runner = Runner(this._workspace!.FullName);
    var built = runner.Compile(Input("index.ts", "declare const process: { argv: string[] };\nconsole.log(process.argv.slice(2).join('+'));\n", "f", "() -> void"));
    var result = runner.Execute(built, ["a", "b"]);

    Assert.That(Encoding.UTF8.GetString(result.Stdout.Span), Is.EqualTo("a+b\n"));
  }

}
