using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Tests.Verification.Runners;

/// <summary>The TypeScript runner against a scripted cross-language runner: the plans it builds and how it reads their results.</summary>
[TestFixture]
public sealed class TypeScriptRunnerUnitTests {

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

  private static RunResult Built(params (string Name, string Text)[] files) => Result(RunOutcome.Completed, 0) with {
    Collected = files.ToDictionary(file => file.Name, file => (ReadOnlyMemory<byte>)Encoding.UTF8.GetBytes(file.Text), StringComparer.Ordinal)
  };

  private static RunResult Rejected(string output)
    => Result(RunOutcome.BuildFailed, -1, diagnostics: Diagnostic.Create(RunnerDiagnostics.BuildFailed, null, "typescript", 2) with { Cause = output });

  private static readonly CallSignature _add = new([new("a", ImageType.F64, ParameterMode.In), new("b", ImageType.F64, ParameterMode.In)], ImageType.F64);

  private const string _declarations = "export declare function add(a: number, b: number): number;\n";

  private static Dictionary<string, ReadOnlyMemory<byte>> Files(params (string Name, string Text)[] files)
    => files.ToDictionary(file => file.Name, file => (ReadOnlyMemory<byte>)Encoding.UTF8.GetBytes(file.Text), StringComparer.Ordinal);

  private static RunnerInput Input(params (string Name, string Text)[] files) => new(Files(files), "add", _add, "typescript", TrustLevel.Trusted);

  private DirectoryInfo? _workspace;

  [SetUp]
  public void CreateWorkspace() => this._workspace = Directory.CreateTempSubdirectory("polypiler-typescript-unit-");

  [TearDown]
  public void DeleteWorkspace() => this._workspace?.Delete(true);

  private TypeScriptRunner Runner(Replay replay) => new(replay, this._workspace!.FullName);

  /// <summary>A compiled program on disk: the unit and the declarations tsc wrote for it.</summary>
  private string Compiled(string declarations = _declarations, string module = "unit.ts") {
    var directory = Path.Combine(this._workspace!.FullName, "compiled");
    Directory.CreateDirectory(Path.Combine(directory, "out"));
    File.WriteAllText(Path.Combine(directory, module), "export function add(a: number, b: number): number { return a + b; }\n");
    File.WriteAllText(Path.Combine(directory, "out", Path.GetFileNameWithoutExtension(module) + (module.EndsWith(".mts", StringComparison.Ordinal) ? ".d.mts" : ".d.ts")), declarations);
    File.WriteAllText(Path.Combine(directory, "out", "unit.js"), "");
    return directory;
  }

  [Test]
  public void TheRunner_IsTypeScriptOnNodeAndTsc() {
    var runner = this.Runner(new Replay());

    Assert.That((runner.Language, runner.Toolchains), Is.EqualTo(("typescript", new[] { "node", "typescript" })));
  }

  [Test]
  public void Compile_BuildsWithTscAndKeepsTheSourcesTheConfigurationAndTheOutput() {
    var replay = new Replay(Built(("out/unit.js", "js"), ("out/unit.d.ts", "dts")));
    var built = this.Runner(replay).Compile(Input(("unit.ts", "ts")));
    var plan = replay.Plans.Single();

    Assert.That((built.Outcome, built.Diagnostics), Is.EqualTo((RunOutcome.Completed, Array.Empty<Diagnostic>())));
    Assert.That(plan.Build.Single(), Is.EqualTo(new ProcessSpec("typescript", "-p", ".", "--pretty", "false")).Using<ProcessSpec>((a, b) => a.Toolchain == b.Toolchain && a.Arguments.SequenceEqual(b.Arguments)));
    Assert.That((plan.Execute.Toolchain, plan.Collect.Single()), Is.EqualTo(("node", "out")));
    Assert.That(plan.Files.Keys.Order(StringComparer.Ordinal), Is.EqualTo(new[] { "package.json", "tsconfig.json", "unit.ts" }));
    Assert.That(Encoding.UTF8.GetString(plan.Files["tsconfig.json"].Span), Does.Contain("\"strict\": true").And.Contain("\"outDir\": \"out\"").And.Not.Contain("\r"));
    Assert.That(Directory.EnumerateFiles(built.Directory, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(built.Directory, path).Replace('\\', '/')).Order(StringComparer.Ordinal),
      Is.EqualTo(new[] { "out/unit.d.ts", "out/unit.js", "package.json", "tsconfig.json", "unit.ts" }));
  }

  [Test]
  public void Compile_KeepsAConfigurationAndAPackageOfTheProgramsOwn() {
    var replay = new Replay(Built());
    _ = this.Runner(replay).Compile(Input(("unit.ts", "ts"), ("tsconfig.json", "{}"), ("package.json", "{\"type\":\"module\"}")));

    Assert.That(Encoding.UTF8.GetString(replay.Plans.Single().Files["tsconfig.json"].Span), Is.EqualTo("{}"));
  }

  [Test]
  public void ARejectedBuild_IsOnePLY1991PerCompilerError() {
    var output = "unit.ts(1,14): error TS2322: Type 'string' is not assignable to type 'number'.\nsrc\\other.ts(3,2): error TS1005: ';' expected.\n";
    var built = this.Runner(new Replay(Rejected(output))).Compile(Input(("unit.ts", "")));

    Assert.That(built.Outcome, Is.EqualTo(RunOutcome.BuildFailed));
    Assert.That(built.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0030", "PLY1991", "PLY1991" }));
    Assert.That((built.Diagnostics[1].Message, built.Diagnostics[1].File, built.Diagnostics[1].Line, built.Diagnostics[1].Column),
      Is.EqualTo(("the TypeScript compiler rejected the input: unit.ts(1,14): TS2322: Type 'string' is not assignable to type 'number'.", "unit.ts", 1, 14)));
    Assert.That(built.Diagnostics[2].File, Is.EqualTo("src/other.ts"));
  }

  [Test]
  public void CompilerErrors_WithoutALocationOrWithoutAnId_AreKept() {
    Assert.That(TypeScriptRunner.CompilerErrors("error TS5083: Cannot read file 'x'.").Single().Message, Is.EqualTo("the TypeScript compiler rejected the input: TS5083: Cannot read file 'x'."));
    Assert.That(TypeScriptRunner.CompilerErrors("error TS5083: Cannot read file 'x'.").Single().File, Is.Null);
    Assert.That(TypeScriptRunner.CompilerErrors("  something else\n").Single().Message, Is.EqualTo("the TypeScript compiler rejected the input: something else"));
    Assert.Throws<ArgumentNullException>(() => TypeScriptRunner.CompilerErrors(null!));
  }

  [Test]
  public void ABuildThatEndsOtherwise_KeepsItsOwnDiagnostics() {
    var timeout = Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "time", 1000L);
    var built = this.Runner(new Replay(Result(RunOutcome.TimedOut, -1, diagnostics: timeout))).Compile(Input(("unit.ts", "")));

    Assert.That((built.Outcome, built.Diagnostics.Single().Code), Is.EqualTo((RunOutcome.TimedOut, "PLY0031")));
  }

  [TestCase("unit.cts", "{}", "'unit.cts' is a CommonJS module; the package must be an ES module")]
  [TestCase("package.json", "{", "package.json is not JSON: ")]
  [TestCase("package.json", "[]", "package.json is not a JSON object")]
  [TestCase("package.json", "{\"type\":\"module\",\"dependencies\":{\"a\":\"1\",\"b\":\"2\"}}", "package.json declares dependencies (a, b), and nothing is installed")]
  [TestCase("package.json", "{\"type\":\"module\",\"devDependencies\":{\"c\":\"1\"}}", "package.json declares devDependencies (c), and nothing is installed")]
  [TestCase("package.json", "{}", "package.json does not declare \"type\": \"module\"; the package must be an ES module")]
  [TestCase("package.json", "{\"type\":\"commonjs\"}", "package.json does not declare \"type\": \"module\"; the package must be an ES module")]
  [TestCase("package.json", "{\"type\":1}", "package.json does not declare \"type\": \"module\"; the package must be an ES module")]
  public void AnUnacceptablePackage_IsRefusedWithoutABuild(string name, string text, string reason) {
    var replay = new Replay();
    var built = this.Runner(replay).Compile(Input(("index.ts", ""), (name, text)));

    Assert.That((built.Outcome, built.Diagnostics.Single().Code, built.Build.Outcome), Is.EqualTo((RunOutcome.Refused, "PLY1996", RunOutcome.Refused)));
    Assert.That(built.Diagnostics.Single().Message, Does.StartWith("the package is not acceptable for the sandbox: " + reason));
    Assert.That(replay.Plans, Is.Empty);
  }

  [TestCase("{\"type\":\"module\"}")]
  [TestCase("{\"type\":\"module\",\"dependencies\":{},\"devDependencies\":[]}")]
  public void AnEsPackageWithoutDependencies_IsAcceptable(string package)
    => Assert.That(TypeScriptRunner.Unacceptable(Files(("package.json", package))), Is.Null);

  [Test]
  public void Derive_ReadsTheDeclarationsOfOneBuild_AndLeavesNothingBehind() {
    var replay = new Replay(Built(("out/unit.d.ts", _declarations)));
    var signature = this.Runner(replay).Derive(Files(("unit.ts", "")), "add");

    Assert.That(signature.ToString(), Is.EqualTo("(a: f64 in, b: f64 in) -> f64"));
    Assert.That(Directory.EnumerateFileSystemEntries(this._workspace!.FullName), Is.Empty);
  }

  [Test]
  public void Derive_ReportsABuildThatFails_AndAnExportWithoutASignature() {
    var rejected = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Rejected("unit.ts(1,1): error TS1005: ';' expected."))).Derive(Files(("unit.ts", "")), "add"))!;
    var missing = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Built(("out/unit.d.ts", _declarations)))).Derive(Files(("unit.ts", "")), "sub"))!;
    var undeclared = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Built())).Derive(Files(("unit.ts", "")), "add"))!;

    Assert.That(rejected.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0030", "PLY1991" }));
    Assert.That(missing.Diagnostics.Single().Message, Is.EqualTo("the export 'sub' does not exist or is not a function"));
    Assert.That(undeclared.Diagnostics.Single().Message, Is.EqualTo("the build wrote no declarations 'out/unit.d.ts' for the entry module 'unit.ts'"));
    Assert.Throws<ArgumentNullException>(() => this.Runner(new Replay()).Derive(null!, "add"));
    Assert.Throws<ArgumentException>(() => this.Runner(new Replay()).Derive(Files(), " "));
  }

  [TestCase(new[] { "index.ts", "other.ts" }, "index.ts")]
  [TestCase(new[] { "index.mts", "other.ts" }, "index.mts")]
  [TestCase(new[] { "lib/unit.mts", "types.d.ts", "more.d.mts", "driver.ts", "out/x.ts", "README.md" }, "lib/unit.mts")]
  public void TheEntryModule_FollowsItsRules(string[] files, string entry)
    => Assert.That(TypeScriptRunner.Entry(Files([.. files.Select(name => (name, ""))])), Is.EqualTo(entry));

  [TestCase(new string[0], "there is no entry module among 0 TypeScript module(s)")]
  [TestCase(new[] { "a.ts", "b.ts" }, "there is no entry module among 2 TypeScript module(s)")]
  public void AProgramWithoutAnEntryModule_IsRefused(string[] files, string message)
    => Assert.That(Assert.Throws<ArgumentException>(() => TypeScriptRunner.Entry(Files([.. files.Select(name => (name, ""))])))!.Message, Does.StartWith(message));

  [Test]
  public void Execute_RunsTheCompiledEntryModule() {
    var replay = new Replay(Result(RunOutcome.Completed, 0, "ok"));
    var result = this.Runner(replay).Execute(new(RunOutcome.Completed, this.Compiled(), [], Result(RunOutcome.Completed, 0)), ["x"]);

    Assert.That(Encoding.UTF8.GetString(result.Stdout.Span), Is.EqualTo("ok"));
    Assert.That(replay.Plans.Single().Execute.Arguments, Is.EqualTo(new[] { "out/unit.js", "x" }));
    Assert.That(replay.Plans.Single().Build, Is.Empty);
  }

  [Test]
  public void RunHelper_RunsTheScriptOnNode() {
    var helper = Path.Combine(this._workspace!.FullName, "helper.mjs");
    File.WriteAllText(helper, "");
    var replay = new Replay(Result(RunOutcome.Completed, 0));
    _ = this.Runner(replay).RunHelper(helper, ["a"], "in"u8.ToArray());

    Assert.That((replay.Plans.Single().Execute.Toolchain, replay.Plans.Single().Execute.Arguments), Is.EqualTo(("node", new[] { "helper.mjs", "a" })));
    Assert.That(replay.Plans.Single().Files.Keys, Is.EqualTo(new[] { "helper.mjs" }));
  }

  private const string _tap = "TAP version 13\nnot ok 1 - fails\n  ---\n  error: 'no'\n  ...\nok 2 - passes\n# tests 2\n# pass 1\n# fail 1\n";

  private string Package(params (string Name, string Text)[] files) {
    var directory = Path.Combine(this._workspace!.FullName, "package");
    foreach (var (name, text) in files) {
      Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(directory, name))!);
      File.WriteAllText(Path.Combine(directory, name), text);
    }

    return directory;
  }

  [Test]
  public void RunTests_CompilesThePackageAndRunsItsCompiledTests() {
    var replay = new Replay(Result(RunOutcome.Completed, 1, _tap));
    var report = this.Runner(replay).RunTests(this.Package(("a.test.ts", ""), ("node_modules/x/index.js", ""), ("out/stale.js", "")));
    var plan = replay.Plans.Single();

    Assert.That((report.Total, report.Passed, report.Failed, report.Failures.Single().Name), Is.EqualTo((2, 1, 1, "fails")));
    Assert.That(plan.Files.Keys.Order(StringComparer.Ordinal), Is.EqualTo(new[] { "a.test.ts", "package.json", "tsconfig.json" }));
    Assert.That(plan.Execute.Arguments, Is.EqualTo(new[] { "--test", "--test-reporter=tap", "out/**/*.test.js", "out/**/*.test.mjs", "out/**/*-test.js", "out/**/*_test.js" }));
    Assert.That(plan.Build.Single().Toolchain, Is.EqualTo("typescript"));
  }

  [Test]
  public void RunTests_ReportsAnUnacceptablePackage_ABuildThatFails_AndARunWithoutAReport() {
    var unacceptable = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay()).RunTests(this.Package(("package.json", "{}"))))!;
    Directory.Delete(Path.Combine(this._workspace!.FullName, "package"), true);
    var directory = this.Package(("a.test.ts", ""));
    var rejected = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Rejected("a.test.ts(1,1): error TS2304: Cannot find name 'x'."))).RunTests(directory))!;
    var silent = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.Completed, 1, "", "boom\n"))).RunTests(directory))!;

    Assert.That(unacceptable.Diagnostics.Single().Code, Is.EqualTo("PLY1996"));
    Assert.That(rejected.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0030", "PLY1991" }));
    Assert.That(silent.Diagnostics.Single().Message, Is.EqualTo("the TypeScript driver exited with code 1: boom"));
    Assert.Throws<ArgumentException>(() => this.Runner(new Replay()).RunTests(" "));
  }

  [Test]
  public void ExecuteFunction_CompilesTheUnitWithItsDriverAndReadsOneLinePerCall() {
    var replay = new Replay(Result(RunOutcome.Completed, 0, "000000000000f03f\n!other:Error Error\n"));
    var outcomes = this.Runner(replay).ExecuteFunction(this.Compiled(), "add", _add, [new byte[16], new byte[16]]);
    var plan = replay.Plans.Single();

    Assert.That(outcomes.Select(outcome => outcome.Trap?.ToString() ?? Convert.ToHexStringLower(outcome.Image!)), Is.EqualTo(new[] { "000000000000f03f", "other:Error" }));
    Assert.That(plan.Files.Keys.Order(StringComparer.Ordinal), Is.EqualTo(new[] { "driver.ts", "unit.ts" }));
    Assert.That((plan.Execute.Toolchain, plan.Execute.Arguments), Is.EqualTo(("node", new[] { "out/driver.js", "add" })));
    Assert.That(plan.Trust, Is.EqualTo(TrustLevel.Untrusted));
  }

  [Test]
  public void ASignatureThatDoesNotFitTheDeclaration_IsRefusedBeforeAnyRun() {
    var replay = new Replay();
    var bools = new CallSignature([new("a", ImageType.Bool, ParameterMode.In), new("b", ImageType.Bool, ParameterMode.In)], ImageType.F64);
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(replay).ExecuteFunction(this.Compiled(), "add", bools, [[0, 0]]))!;

    Assert.That(error.Diagnostics.Single().Code, Is.EqualTo("PLY1995"));
    Assert.That(error.Diagnostics.Single().Message, Does.StartWith("the signature (a: bool in, b: bool in) -> f64 does not fit the declaration of 'add': parameter 'a' is bool, declared number"));
    Assert.That(replay.Plans, Is.Empty);
  }

  [Test]
  public void AProgramWithoutDeclarations_OrWithoutAnEntry_IsAProtocolError() {
    var directory = this.Compiled();
    File.Delete(Path.Combine(directory, "out", "unit.d.ts"));
    var undeclared = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay()).ExecuteFunction(directory, "add", _add, [new byte[16]]))!;
    File.WriteAllText(Path.Combine(directory, "second.ts"), "");
    var ambiguous = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay()).ExecuteFunction(directory, "add", _add, [new byte[16]]))!;

    Assert.That(undeclared.Diagnostics.Single().Message, Is.EqualTo("the build wrote no declarations 'out/unit.d.ts' for the entry module 'unit.ts'"));
    Assert.That(ambiguous.Diagnostics.Single().Message, Does.StartWith("there is no entry module among 2 TypeScript module(s)"));
  }

  [Test]
  public void AnMtsModule_HasItsDeclarationsInADmtsFile() {
    var replay = new Replay(Result(RunOutcome.Completed, 0, "000000000000f03f\n"));
    _ = this.Runner(replay).ExecuteFunction(this.Compiled(module: "unit.mts"), "add", _add, [new byte[16]]);

    Assert.That(Encoding.UTF8.GetString(replay.Plans.Single().Files["driver.ts"].Span), Does.Contain("const ENTRY = \"./out/unit.mjs\";"));
  }

  [TestCase(97, "PLY1995")]
  [TestCase(98, "PLY1995")]
  [TestCase(3, "PLY1992")]
  public void ADriverThatExitsNonZero_IsAProtocolErrorOrACrash(int exitCode, string code) {
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.Completed, exitCode, "", "why\n"))).ExecuteFunction(this.Compiled(), "add", _add, [new byte[16]]))!;

    Assert.That(error.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message.EndsWith("why", StringComparison.Ordinal))), Is.EqualTo(new[] { (code, true) }));
  }

  [Test]
  public void ADriverBuildThatFails_OrARunThatTimesOut_KeepsItsDiagnostics() {
    var rejected = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Rejected("driver.ts(1,1): error TS1005: ';' expected."))).ExecuteFunction(this.Compiled(), "add", _add, [new byte[16]]))!;
    var timeout = Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "time", 1000L);
    var timedOut = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.TimedOut, -1, diagnostics: timeout))).ExecuteFunction(this.Compiled(), "add", _add, [new byte[16]]))!;

    Assert.That(rejected.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0030", "PLY1991" }));
    Assert.That(timedOut.Diagnostics.Single().Code, Is.EqualTo("PLY0031"));
  }

  /// <summary>A run ended at its time limit is that, whatever part of an answer it had written (#2878).</summary>
  [TestCase("")]
  [TestCase("0000")]
  [TestCase("0000000000000040\n")]
  public void ARunThatTimesOut_IsNoProtocolError(string output) {
    var timeout = Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "time", 1000L);
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.TimedOut, -1, output, diagnostics: timeout))).ExecuteFunction(this.Compiled(), "add", _add, [new byte[16]]))!;

    Assert.That(error.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0031" }));
  }

  [Test]
  public void OutputOutsideTheProtocol_AndAnInputOutsideTheSignature_ArePLY1995() {
    var output = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.Completed, 0, "nonsense\n"))).ExecuteFunction(this.Compiled(), "add", _add, [new byte[16]]))!;
    var input = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay()).ExecuteFunction(this.Compiled(), "add", _add, [new byte[3]]))!;

    Assert.That(output.Diagnostics.Single().Code, Is.EqualTo("PLY1995"));
    Assert.That(input.Diagnostics.Single().Code, Is.EqualTo("PLY1995"));
  }

  [Test]
  public void Explain_NamesTheValuesOfAMismatchingCall() {
    var vectors = VectorFile.Parse("""
      {"schema":1, "fixture":"runner-typescript/unit", "provenance":{"kind":"published","source":"fixture","detail":"by hand","generatedBy":"hand"},
       "export":"add", "signature":{"parameters":[{"name":"a","type":"f64"},{"name":"b","type":"f64"}],"result":"f64"},
       "vectors":[{"name":"one","input":{"hex":"00000000000000000000000000000000"},"expected":{"hex":"000000000000f03f"}}]}
      """, "unit.vectors.json");
    var replay = new Replay(Built(("out/unit.d.ts", _declarations)), Result(RunOutcome.Completed, 0, "0000000000000040\n"));
    var report = this.Runner(replay).RunVectors(Input(("unit.ts", "")), vectors);

    Assert.That(TypeScriptRunner.Explain(report, vectors).Select(diagnostic => diagnostic.Message).Last(), Is.EqualTo("call 0: expected 0x3ff0000000000000, actual 0x4000000000000000"));
  }

  [Test]
  public void NullArguments_AreRefused() {
    Assert.Throws<ArgumentNullException>(() => _ = new TypeScriptRunner(null!, "w"));
    Assert.Throws<ArgumentException>(() => _ = new TypeScriptRunner(new Replay(), " "));
    Assert.Throws<ArgumentNullException>(() => this.Runner(new Replay()).Compile(null!));
    Assert.Throws<ArgumentNullException>(() => this.Runner(new Replay()).Execute(null!, []));
    Assert.Throws<ArgumentNullException>(() => this.Runner(new Replay()).Execute(new(RunOutcome.Completed, "d", [], Result(RunOutcome.Completed, 0)), null!));
    Assert.Throws<ArgumentException>(() => this.Runner(new Replay()).RunHelper(" ", [], default));
    Assert.Throws<ArgumentNullException>(() => this.Runner(new Replay()).RunHelper("h.mjs", null!, default));
    Assert.Throws<ArgumentNullException>(() => TypeScriptRunner.Unacceptable(null!));
    Assert.Throws<ArgumentNullException>(() => TypeScriptRunner.Entry(null!));
  }

}
