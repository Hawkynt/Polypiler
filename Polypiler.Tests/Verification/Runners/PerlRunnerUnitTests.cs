using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Tests.Verification.Runners;

/// <summary>The Perl runner and its driver generator against a scripted cross-language runner: the plans it builds and how it reads their results.</summary>
[TestFixture]
public sealed class PerlRunnerUnitTests {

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

  private static RunResult Rejected(string output)
    => Result(RunOutcome.BuildFailed, -1, diagnostics: Diagnostic.Create(RunnerDiagnostics.BuildFailed, null, "perl", 255) with { Cause = output });

  private static readonly CallSignature _add = new([new("a", ImageType.I64, ParameterMode.In), new("b", ImageType.I64, ParameterMode.In)], ImageType.I64);

  private static RunnerInput Input(string profile, params (string Name, string Text)[] files)
    => new(files.ToDictionary(file => file.Name, file => (ReadOnlyMemory<byte>)Encoding.UTF8.GetBytes(file.Text), StringComparer.Ordinal), "Add::add", _add, profile, TrustLevel.Trusted);

  private DirectoryInfo? _workspace;

  [SetUp]
  public void CreateWorkspace() => this._workspace = Directory.CreateTempSubdirectory("polypiler-perl-unit-");

  [TearDown]
  public void DeleteWorkspace() => this._workspace?.Delete(true);

  private PerlRunner Runner(Replay replay) => new(replay, this._workspace!.FullName);

  private string Program(params (string Name, string Text)[] files) {
    var directory = Path.Combine(this._workspace!.FullName, "program");
    foreach (var (name, text) in files) {
      Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(directory, name))!);
      File.WriteAllText(Path.Combine(directory, name), text);
    }

    return directory;
  }

  [Test]
  public void TheRunner_IsPerlOnPerl() {
    var runner = this.Runner(new Replay());

    Assert.That((runner.Language, runner.Toolchains), Is.EqualTo(("perl", new[] { "perl" })));
  }

  [Test]
  public void Compile_ChecksEveryModuleAndKeepsTheFilesWithTheProfile() {
    var replay = new Replay(Result(RunOutcome.Completed, 0));
    var built = this.Runner(replay).Compile(Input("perl/5;context=list", ("b/B.pm", ""), ("A.pm", ""), ("main.pl", ""), ("data.txt", "")));
    var plan = replay.Plans.Single();

    Assert.That((built.Outcome, built.Diagnostics), Is.EqualTo((RunOutcome.Completed, Array.Empty<Diagnostic>())));
    Assert.That(plan.Build.Select(step => string.Join(' ', step.Arguments)), Is.EqualTo(new[] { "-c -I. A.pm", "-c -I. b/B.pm", "-c -I. main.pl" }));
    Assert.That(File.ReadAllText(Path.Combine(built.Directory, PerlRunner.ProfileFile)), Is.EqualTo("perl/5;context=list"));
    Assert.That(File.Exists(Path.Combine(built.Directory, "b", "B.pm")), Is.True);
  }

  [Test]
  public void Compile_RefusesAProfileWithAContextThatDoesNotExist()
    => Assert.Throws<ArgumentException>(() => this.Runner(new Replay()).Compile(Input("perl/5;context=void", ("A.pm", ""))));

  [Test]
  public void ARejectedCheck_IsOnePLY1791PerMessage() {
    var output = "syntax error at Broken.pm line 3, near \"= ;\"\nBroken.pm had compilation errors.\nGlobal symbol \"$y\" requires explicit package name at lib/X.pm line 7.\n";
    var built = this.Runner(new Replay(Rejected(output))).Compile(Input("perl/5", ("Broken.pm", "")));

    Assert.That(built.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0030", "PLY1791", "PLY1791" }));
    Assert.That((built.Diagnostics[1].Message, built.Diagnostics[1].File, built.Diagnostics[1].Line), Is.EqualTo(("the Perl toolchain rejected the input: syntax error at Broken.pm line 3, near \"= ;\"", "Broken.pm", 3)));
    Assert.That(built.Diagnostics[2].File, Is.EqualTo("lib/X.pm"));
    Assert.That(PerlRunner.Rejections("  odd\n").Single().Message, Is.EqualTo("the Perl toolchain rejected the input: odd"));
  }

  [Test]
  public void ACheckThatEndsOtherwise_KeepsItsDiagnostics() {
    var timeout = Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "time", 1000L);
    var built = this.Runner(new Replay(Result(RunOutcome.TimedOut, -1, diagnostics: timeout))).Compile(Input("perl/5", ("A.pm", "")));

    Assert.That((built.Outcome, built.Diagnostics.Single().Code), Is.EqualTo((RunOutcome.TimedOut, "PLY0031")));
  }

  [Test]
  public void ExecuteFunction_RequiresTheModuleOfThePackage_InTheContextOfTheBuild() {
    var replay = new Replay(Result(RunOutcome.Completed, 0, "0500000000000000\n!divide-by-zero Illegal division by zero\n"));
    var directory = this.Program(("Add.pm", ""), ("Other.pm", ""), (PerlRunner.ProfileFile, "perl/5;context=list"));
    var outcomes = this.Runner(replay).ExecuteFunction(directory, "Add::add", _add, [new byte[16], new byte[16]]);
    var plan = replay.Plans.Single();
    var driver = Encoding.UTF8.GetString(plan.Files[PerlDriverGenerator.FileName].Span);

    Assert.That(outcomes.Select(outcome => outcome.Trap?.ToString() ?? Convert.ToHexStringLower(outcome.Image!)), Is.EqualTo(new[] { "0500000000000000", "divide-by-zero" }));
    Assert.That(plan.Files.Keys.Order(StringComparer.Ordinal), Is.EqualTo(new[] { "Add.pm", "Other.pm", PerlDriverGenerator.FileName }));
    Assert.That(plan.Execute.Arguments, Is.EqualTo(new[] { "-I.", PerlDriverGenerator.FileName }));
    Assert.That(driver, Does.Contain("my @MODULES = ('Add.pm');\nmy $CONTEXT = 'list';"));
  }

  [Test]
  public void ASubOfMain_OrOfAPackageWithoutItsFile_RequiresEveryModule() {
    var replay = new Replay(Result(RunOutcome.Completed, 0, "0500000000000000\n"));
    var directory = this.Program(("b.pl", ""), ("A.pm", ""), ("notes.txt", ""));
    _ = this.Runner(replay).ExecuteFunction(directory, "add", _add, [new byte[16]]);
    _ = this.Runner(replay).ExecuteFunction(directory, "Gone::add", _add, [new byte[16]]);

    Assert.That(replay.Plans.Select(plan => Encoding.UTF8.GetString(plan.Files[PerlDriverGenerator.FileName].Span)), Has.All.Contains("my @MODULES = ('A.pm', 'b.pl');\nmy $CONTEXT = 'scalar';"));
  }

  [TestCase("a-b", "'a-b' is no Perl sub name")]
  public void AnExportThatIsNoSubName_IsRefusedBeforeAnyRun(string export, string message) {
    var replay = new Replay();
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(replay).ExecuteFunction(this.Program(("A.pm", "")), export, _add, [new byte[16]]))!;

    Assert.That((error.Diagnostics.Single().Code, error.Diagnostics.Single().Message), Is.EqualTo(("PLY1795", message)));
    Assert.That(replay.Plans, Is.Empty);
  }

  [Test]
  public void ABigint_IsRefusedBeforeAnyRun() {
    var signature = new CallSignature([new("a", ImageType.BigInt, ParameterMode.In)], null);
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay()).ExecuteFunction(this.Program(("A.pm", "")), "A::f", signature, [new byte[4]]))!;

    Assert.That(error.Diagnostics.Single().Message, Is.EqualTo("parameter 'a' has the type bigint, and bigint has no Perl value in the runner"));
  }

  [TestCase(97, "PLY1795")]
  [TestCase(98, "PLY1795")]
  [TestCase(255, "PLY1792")]
  public void ADriverThatExitsNonZero_IsAProtocolErrorOrACrash(int exitCode, string code) {
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.Completed, exitCode, "", "why\n"))).ExecuteFunction(this.Program(("Add.pm", "")), "Add::add", _add, [new byte[16]]))!;

    Assert.That(error.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message.EndsWith("why", StringComparison.Ordinal))), Is.EqualTo(new[] { (code, true) }));
  }

  [Test]
  public void ARunThatTimesOut_KeepsItsDiagnostics_AndBadOutputOrInputIsPLY1795() {
    var timeout = Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "time", 1000L);
    var timedOut = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.TimedOut, -1, diagnostics: timeout))).ExecuteFunction(this.Program(("Add.pm", "")), "Add::add", _add, [new byte[16]]))!;
    var output = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.Completed, 0, "nonsense\n"))).ExecuteFunction(this.Program(("Add.pm", "")), "Add::add", _add, [new byte[16]]))!;
    var input = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay()).ExecuteFunction(this.Program(("Add.pm", "")), "Add::add", _add, [new byte[3]]))!;

    Assert.That((timedOut.Diagnostics.Single().Code, output.Diagnostics.Single().Code, input.Diagnostics.Single().Code), Is.EqualTo(("PLY0031", "PLY1795", "PLY1795")));
  }

  [Test]
  public void Execute_RunsTheOneScript() {
    var replay = new Replay(Result(RunOutcome.Completed, 0, "ok"));
    var compiled = new CompileResult(RunOutcome.Completed, this.Program(("main.pl", ""), ("A.pm", "")), [], Result(RunOutcome.Completed, 0));
    _ = this.Runner(replay).Execute(compiled, ["x"]);

    Assert.That(replay.Plans.Single().Execute.Arguments, Is.EqualTo(new[] { "-I.", "main.pl", "x" }));
    Assert.That(Assert.Throws<ArgumentException>(() => this.Runner(replay).Execute(compiled with { Directory = this.Program(("second.pl", "")) }, []))!.Message, Does.StartWith("the program has 2 script(s)"));
  }

  [Test]
  public void RunHelper_RunsAScriptOrAModule() {
    var replay = new Replay(Result(RunOutcome.Completed, 0));
    var script = Path.Combine(this._workspace!.FullName, "dump.pl");
    var module = Path.Combine(this._workspace.FullName, "Dump.pm");
    File.WriteAllText(script, "");
    File.WriteAllText(module, "");
    _ = this.Runner(replay).RunHelper(script, ["a"], "in"u8.ToArray());
    _ = this.Runner(replay).RunHelper(module, ["a"], default);

    Assert.That(replay.Plans.Select(plan => string.Join(' ', plan.Execute.Arguments)), Is.EqualTo(new[] { "dump.pl a", "-I. -MDump -e 1 a" }));
  }

  [Test]
  public void RunTests_RunsEveryTestFileAndAddsTheirReports() {
    var replay = new Replay(Result(RunOutcome.Completed, 0, "1..1\nok 1 - a\n"), Result(RunOutcome.Completed, 1, "1..2\nok 1\nnot ok 2 - b\n", "#   Failed test 'b'\n#   at t/b.t line 3.\n"));
    var report = this.Runner(replay).RunTests(this.Program(("t/a.t", ""), ("t/b.t", ""), ("t/deep/c.t", ""), ("lib/X.pm", "")));

    Assert.That((report.Total, report.Passed, report.Failed), Is.EqualTo((3, 2, 1)));
    Assert.That(report.Failures.Single(), Is.EqualTo(new TestFailure("b", "at t/b.t line 3.")));
    Assert.That(replay.Plans.Select(plan => string.Join(' ', plan.Execute.Arguments)), Is.EqualTo(new[] { "-Ilib -I. t/a.t", "-Ilib -I. t/b.t" }));
  }

  [Test]
  public void RunTests_ReportsADistributionWithoutTests_AndARunThatDidNotComplete() {
    var none = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay()).RunTests(this.Program(("lib/X.pm", ""))))!;
    var timeout = Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "time", 1000L);
    var timedOut = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.TimedOut, -1, diagnostics: timeout))).RunTests(this.Program(("t/a.t", ""))))!;

    Assert.That((none.Diagnostics.Single().Code, timedOut.Diagnostics.Single().Code), Is.EqualTo(("PLY1792", "PLY0031")));
  }

  [TestCase("1..2\nok 1 - a\nok 2 - b # skip later\n", 0, 2, 1, 0, 1, null)]
  [TestCase("ok 1 - a\nnot ok 2 - b # TODO later\n1..2\n", 0, 2, 1, 0, 1, null)]
  [TestCase("ok 1 - a\n", 0, 2, 1, 1, 0, "no plan")]
  [TestCase("1..3\nok 1 - a\n", 0, 2, 1, 1, 0, "planned 3 test(s), ran 1")]
  [TestCase("1..1\nok 1 - a\nBail out! broken\n", 0, 2, 1, 1, 0, "Bail out! broken")]
  [TestCase("1..1\nok 1 - a\n", 255, 2, 1, 1, 0, "exited with code 255: died")]
  [TestCase("1..0 # SKIP no network\n", 0, 0, 0, 0, 0, null)]
  [TestCase("1..1\r\nnot ok 1\r\n", 1, 1, 0, 1, 0, "t/x.t test 1")]
  public void TheTapOfATestFile_IsCounted(string tap, int exitCode, int total, int passed, int failed, int skipped, string? failure) {
    var report = PerlRunner.ReadTap("t/x.t", tap, "died\n", exitCode);

    Assert.That((report.Total, report.Passed, report.Failed, report.Skipped), Is.EqualTo((total, passed, failed, skipped)));
    if (failure is not null)
      Assert.That(report.Failures.Select(found => found.Name == "t/x.t" ? found.Message : found.Name), Has.Some.EqualTo(failure));
  }

  [Test]
  public void Explain_NamesTheValuesOfAMismatchingCall() {
    var vectors = VectorFile.Parse("""
      {"schema":1, "fixture":"runner-perl/unit", "provenance":{"kind":"published","source":"fixture","detail":"by hand","generatedBy":"hand"},
       "export":"Add::add", "signature":{"parameters":[{"name":"a","type":"i64"},{"name":"b","type":"i64"}],"result":"i64"},
       "vectors":[{"name":"one","input":{"hex":"00000000000000000000000000000000"},"expected":{"hex":"0100000000000000"}},
                  {"name":"two","input":{"hex":"00000000000000000000000000000000"},"expectedTrap":"overflow"},
                  {"name":"same","input":{"hex":"00000000000000000000000000000000"},"expected":{"hex":"0300000000000000"}},
                  {"name":"short","input":{"hex":"00000000000000000000000000000000"},"expected":{"hex":"0400000000000000"}}]}
      """, "unit.vectors.json");
    var replay = new Replay(Result(RunOutcome.Completed, 0), Result(RunOutcome.Completed, 0, "0200000000000000\n!divide-by-zero Illegal division by zero\n0300000000000000\n!other:x x\n"));
    var report = this.Runner(replay).RunVectors(Input("perl/5", ("Add.pm", "")), vectors);

    Assert.That(PerlRunner.Explain(report, vectors).Where(diagnostic => diagnostic.Code == "PLY1794").Select(diagnostic => diagnostic.Message),
      Is.EqualTo(new[] { "call 0: expected 1, actual 2", "call 1: expected !overflow, actual !divide-by-zero", "call 3: expected 4, actual !other:x" }));
  }

  [Test]
  public void AnImageTheSignatureCannotDecode_IsDescribedInHex() {
    var vectors = VectorFile.Parse("""
      {"schema":1, "fixture":"runner-perl/unit", "provenance":{"kind":"published","source":"fixture","detail":"by hand","generatedBy":"hand"},
       "export":"Add::add", "signature":{"parameters":[],"result":"utf8"},
       "vectors":[{"name":"one","input":{"hex":""},"expected":{"hex":"0100000061"}}]}
      """, "unit.vectors.json");
    var report = new ComparisonReport(1, 0, [new("one", false, 0, "0100000061", "01000000ff", null)]);

    Assert.That(PerlRunner.Explain(report, vectors).Last().Message, Is.EqualTo("call 0: expected \"a\", actual 01000000ff"));
    Assert.That(PerlRunner.Explain(new(1, 1, [new("one", true, null, "x", "x", null)]), vectors), Is.Empty);
  }

  [Test]
  public void OutputsWithoutAResult_AreExplainedByName_AndAnEmptyImageAsNothing() {
    var vectors = VectorFile.Parse("""
      {"schema":1, "fixture":"runner-perl/unit", "provenance":{"kind":"published","source":"fixture","detail":"by hand","generatedBy":"hand"},
       "export":"T::v", "signature":{"parameters":[{"name":"a","type":"i32","mode":"inout"},{"name":"b","type":"i32","mode":"out"}],"result":"void"},
       "vectors":[{"name":"v","input":{"hex":"01000000"},"expected":{"hex":"0300000004000000"}}]}
      """, "unit.vectors.json");
    var empty = VectorFile.Parse("""
      {"schema":1, "fixture":"runner-perl/unit", "provenance":{"kind":"published","source":"fixture","detail":"by hand","generatedBy":"hand"},
       "export":"T::v", "signature":{"parameters":[{"name":"a","type":"i32"}],"result":"void"},
       "vectors":[{"name":"v","input":{"hex":"01000000"},"expected":{"hex":""}}]}
      """, "unit.vectors.json");

    Assert.That(PerlRunner.Explain(new(1, 0, [new("v", false, 0, "0300000004000000", "0300000005000000", null)]), vectors)[1].Message, Is.EqualTo("call 0: expected a=3, b=4, actual a=3, b=5"));
    Assert.That(PerlRunner.Explain(new(1, 0, [new("v", false, 0, "", "", null)]), empty)[1].Message, Is.EqualTo("call 0: expected nothing, actual nothing"));
  }

  [Test]
  public void AVectorFileWithoutSignature_CannotBeExplained() {
    var vectors = VectorFile.Parse("""
      {"schema":1, "fixture":"f", "provenance":{"kind":"published","source":"s","detail":"d","generatedBy":"hand"},
       "vectors":[{"name":"v","input":{"hex":"01"},"expected":{"hex":"01"}}]}
      """, "v.vectors.json");

    Assert.Throws<ImageException>(() => PerlRunner.Explain(new ComparisonReport(1, 1, []), vectors));
  }

  [Test]
  public void TheDriver_IsTheConstantsOfTheSubInFrontOfTheTemplate() {
    var signature = new CallSignature([new("a", ImageType.Seq(ImageType.Utf8), ParameterMode.InOut), new("o", ImageType.Bool, ParameterMode.Out)], null);
    var driver = PerlDriverGenerator.Generate(["it's.pm", "b\\c.pm"], "add", signature, PerlContext.Scalar);

    Assert.That(driver, Does.StartWith("# <auto-generated/> The Polypiler driver of main::add.\nmy $EXPORT = 'main::add';\nmy @MODULES = ('it\\'s.pm', 'b\\\\c.pm');\nmy $CONTEXT = 'scalar';\n"));
    Assert.That(driver, Does.Contain("my $SIGNATURE = { 'p' => [{ 'n' => 'a', 'm' => 'inout', 't' => { 'k' => 'seq', 'e' => { 'k' => 'utf8' } } }, { 'n' => 'o', 'm' => 'out', 't' => { 'k' => 'bool' } }], 'r' => undef };\n" + PerlTrapTable.Script + "\n\n"));
    Assert.That(driver, Does.EndWith(PerlDriverGenerator.Template));
    Assert.That(PerlDriverGenerator.Template, Does.Contain("sub write_value").And.Not.Contain("\r"));
  }

  [Test]
  public void ALiteral_IsPerlsSpellingOfTheValue() {
    Assert.That(PerlDriverGenerator.Literal(JsonNode.Parse("""{"a":[1,true,false,null,"x"],"b":2.5}""")), Is.EqualTo("{ 'a' => [1, 1, 0, undef, 'x'], 'b' => 2.5 }"));
    Assert.That(PerlDriverGenerator.Literal((JsonNode?)null), Is.EqualTo("undef"));
  }

  [Test]
  public void NullArguments_AreRefused() {
    var signature = new CallSignature([], null);
    Assert.Throws<ArgumentNullException>(() => _ = new PerlRunner(null!, "w"));
    Assert.Throws<ArgumentException>(() => _ = new PerlRunner(new Replay(), " "));
    Assert.Throws<ArgumentNullException>(() => this.Runner(new Replay()).Compile(null!));
    Assert.Throws<ArgumentNullException>(() => this.Runner(new Replay()).Execute(null!, []));
    Assert.Throws<ArgumentNullException>(() => this.Runner(new Replay()).Execute(new(RunOutcome.Completed, "d", [], Result(RunOutcome.Completed, 0)), null!));
    Assert.Throws<ArgumentException>(() => this.Runner(new Replay()).RunHelper(" ", [], default));
    Assert.Throws<ArgumentNullException>(() => this.Runner(new Replay()).RunHelper("h.pl", null!, default));
    Assert.Throws<ArgumentException>(() => this.Runner(new Replay()).RunTests(" "));
    Assert.Throws<ArgumentNullException>(() => PerlRunner.Rejections(null!));
    Assert.Throws<ArgumentNullException>(() => PerlRunner.ReadTap(null!, "", "", 0));
    Assert.Throws<ArgumentNullException>(() => PerlRunner.ReadTap("t", null!, "", 0));
    Assert.Throws<ArgumentNullException>(() => PerlRunner.ReadTap("t", "", null!, 0));
    Assert.Throws<ArgumentNullException>(() => PerlRunner.Explain(null!, null!));
    Assert.Throws<ArgumentNullException>(() => PerlDriverGenerator.Generate(null!, "f", signature, PerlContext.Scalar));
    Assert.Throws<ArgumentNullException>(() => PerlDriverGenerator.Generate([], "f", null!, PerlContext.Scalar));
    Assert.Throws<ArgumentNullException>(() => PerlDriverGenerator.Literal((string)null!));
  }

}
