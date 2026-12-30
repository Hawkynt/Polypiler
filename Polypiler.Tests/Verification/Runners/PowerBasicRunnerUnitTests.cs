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

/// <summary>
/// <see cref="PowerBasicRunner"/> (#248) against a scripted cross-language runner: the plans it makes,
/// how it reads what <c>pbc</c> and the emulator left behind, the 8.3 names, the test log and every
/// failure path. The acceptance tests run the real PB-Compiler and DOSBox-X.
/// </summary>
[TestFixture]
public sealed class PowerBasicRunnerUnitTests {

  private sealed class Scripted(params RunResult[] results) : ICrossLanguageRunner {

    private int _next;

    public List<RunPlan> Plans { get; } = [];

    public Task<RunResult> RunAsync(RunPlan plan, CancellationToken cancellationToken = default) {
      this.Plans.Add(plan);
      return Task.FromResult(results[Math.Min(this._next++, results.Length - 1)]);
    }

  }

  private static RunResult Result(RunOutcome outcome, int exitCode, string stdout = "", IReadOnlyDictionary<string, string>? collected = null, params Diagnostic[] diagnostics)
    => new(outcome, exitCode, Encoding.Latin1.GetBytes(stdout), ReadOnlyMemory<byte>.Empty, TimeSpan.Zero, TimeSpan.Zero, 0, IsolationLevel.Limited, diagnostics) {
      Collected = (collected ?? new Dictionary<string, string>()).ToDictionary(pair => pair.Key, pair => (ReadOnlyMemory<byte>)Encoding.Latin1.GetBytes(pair.Value), StringComparer.Ordinal)
    };

  /// <summary>An emulator run that ended: the program's output, the exit code the batch file wrote, and more collected files.</summary>
  private static RunResult Emulated(string output, string exit = "0\r\n", params (string Name, string Text)[] files) {
    var collected = new Dictionary<string, string>(StringComparer.Ordinal) { [PowerBasicRunner.Output] = output, [PowerBasicRunner.ExitFile] = exit };
    foreach (var (name, text) in files)
      collected[name] = text;
    return Result(RunOutcome.Completed, 0, "", collected);
  }

  private static Diagnostic BuildFailure(string cause) => Diagnostic.Create(RunnerDiagnostics.BuildFailed, null, "pb-compiler", 1) with { Cause = cause };

  private static readonly CallSignature _ints = new([new("a", ImageType.I16, ParameterMode.In), new("b", ImageType.I16, ParameterMode.In)], ImageType.I16);

  private const string Add = "DECLARE FUNCTION Add16%(BYVAL a AS INTEGER, BYVAL b AS INTEGER)\nFUNCTION Add16%(BYVAL a AS INTEGER, BYVAL b AS INTEGER)\n  Add16% = a + b\nEND FUNCTION\n";

  private static Dictionary<string, ReadOnlyMemory<byte>> Files(params (string Name, string Text)[] files)
    => files.ToDictionary(file => file.Name, file => (ReadOnlyMemory<byte>)Encoding.Latin1.GetBytes(file.Text), StringComparer.Ordinal);

  private static RunnerInput Input(string profile = "powerbasic/pb35", params (string Name, string Text)[] files)
    => new(Files(files.Length == 0 ? [("add16.bas", Add), ("notes.txt", "x")] : files), "Add16", _ints, profile, TrustLevel.Trusted);

  private string _workspace = "";

  [SetUp]
  public void Create() => this._workspace = Directory.CreateTempSubdirectory("polypiler-pb-unit-").FullName;

  [TearDown]
  public void Delete() => Directory.Delete(this._workspace, true);

  private PowerBasicRunner Runner(Scripted scripted) => new(scripted, this._workspace);

  /// <summary>A directory as a build leaves it: the files, and the profile when one is given.</summary>
  private string Directory_(string? profile, params (string Name, string Text)[] files) {
    var directory = Path.Combine(this._workspace, Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    foreach (var (name, text) in files) {
      Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(directory, name))!);
      File.WriteAllText(Path.Combine(directory, name), text, Encoding.Latin1);
    }

    if (profile is not null)
      File.WriteAllText(Path.Combine(directory, PowerBasicRunner.ProfileFile), profile);
    return directory;
  }

  private static string Text(RunPlan plan, string name) => Encoding.Latin1.GetString(plan.Files[name].Span);

  [Test]
  public void Identity_IsPowerBasicOnPbCompilerAndDosBoxX() {
    var runner = this.Runner(new());
    Assert.That((runner.Language, runner.Toolchains), Is.EqualTo(("powerbasic", new[] { "pb-compiler", "dosbox-x" })));
    var registry = new LanguageRunners();
    registry.Register(runner);
    Assert.That(registry.Resolve("powerbasic"), Is.SameAs(runner));
  }

  [Test]
  public void Constructor_RefusesMissingArguments() {
    Assert.That(() => new PowerBasicRunner(null!, this._workspace), Throws.ArgumentNullException);
    Assert.That(() => new PowerBasicRunner(new Scripted(), " "), Throws.ArgumentException);
  }

  /// <summary>Test design 6: the profiles and their dialects.</summary>
  [TestCase("powerbasic", "pb35")]
  [TestCase("powerbasic/pb35", "pb35")]
  [TestCase("powerbasic/pb36", "pb36")]
  public void Dialect_OfAProfile(string profile, string dialect) => Assert.That(PowerBasicRunner.Dialect(profile), Is.EqualTo(dialect));

  [Test]
  public void Dialect_RefusesAnotherProfile() {
    Assert.That(() => PowerBasicRunner.Dialect("powerbasic/pb20"), Throws.ArgumentException.With.Message.StartsWith("the profile 'powerbasic/pb20' is none of powerbasic/pb35 and powerbasic/pb36"));
    Assert.That(() => PowerBasicRunner.Dialect(null!), Throws.ArgumentNullException);
  }

  /// <summary>Test design 11: names that are DOS names keep them, upper case; others become aliases, unique in their folder.</summary>
  [Test]
  public void Aliases_KeepDosNamesAndShortenTheRest() {
    var aliases = PowerBasicRunner.Aliases(["A.BAS", "abcdefgh.bas", "ABCDEFGHI.BAS", "ABCDEFGHIJ.BAS", "Makefile", "x.y.z", "über.bas", "README.", "lib/long name.bi", "lib/X.BI", "verylongfolder/A.BI", "A.BAS"]);

    Assert.That(aliases, Is.EquivalentTo(new Dictionary<string, string> {
      ["A.BAS"] = "A.BAS",
      ["abcdefgh.bas"] = "ABCDEFGH.BAS",
      ["ABCDEFGHI.BAS"] = "ABCDEF~1.BAS",
      ["ABCDEFGHIJ.BAS"] = "ABCDEF~2.BAS",
      ["Makefile"] = "MAKEFILE",
      ["x.y.z"] = "XY~1.Z",
      ["über.bas"] = "BER~1.BAS",
      ["README."] = "README~1",
      ["lib/long name.bi"] = "LIB/LONGNA~1.BI",
      ["lib/X.BI"] = "LIB/X.BI",
      ["verylongfolder/A.BI"] = "VERYLO~1/A.BI"
    }));
  }

  [Test]
  public void Aliases_GiveNamesThatOnlyDifferInCaseAnAliasEach() {
    var aliases = PowerBasicRunner.Aliases(["a.bas", "A.BAS", "B.BAS", "$.BAS", "#.BAS"]);
    Assert.That(aliases, Is.EquivalentTo(new Dictionary<string, string> { ["A.BAS"] = "A~1.BAS", ["a.bas"] = "A~2.BAS", ["B.BAS"] = "B.BAS", ["#.BAS"] = "_~1.BAS", ["$.BAS"] = "_~2.BAS" }));
    Assert.That(() => PowerBasicRunner.Aliases(null!), Throws.ArgumentNullException);
  }

  /// <summary>#2821: the optimizer on, in every build of the runner, the one of a test program included.</summary>
  [Test]
  public void Optimize_TurnsPbcsOptimizerOn_InEveryBuild() {
    var scripted = new Scripted(Result(RunOutcome.Completed, 0, "", new Dictionary<string, string> { ["ADD16.EXE"] = "MZ" }), Emulated("", "0\r\n", (PowerBasicRunner.TestLog, "[SUITE] A\r\n[RESULT] A assertions=0 failed=0\r\n")));
    var runner = new PowerBasicRunner(scripted, this._workspace) { Optimize = true };
    Assert.That(runner.Optimize, Is.True);
    _ = runner.Compile(Input());
    _ = runner.RunTests(this.Directory_("powerbasic/pb35", ("TESTS.BAS", "PRINT 1\n")));
    Assert.That(scripted.Plans.Select(plan => plan.Steps.First().ToString()), Is.EqualTo(new[] { "pb-compiler --dialect pb35 --optimize ADD16.BAS -O ADD16.EXE", "pb-compiler --dialect pb35 --optimize TESTS.BAS -O TESTS.EXE" }));
  }

  [Test]
  public void Compile_BuildsEveryBasFileUnderItsDosName_AndKeepsTheExecutablesUnderTheirOwnNames() {
    var scripted = new Scripted(Result(RunOutcome.Completed, 0, "", new Dictionary<string, string> { ["ADD16.EXE"] = "MZ1", ["LONGNA~1.EXE"] = "MZ2" }));
    var built = this.Runner(scripted).Compile(Input("powerbasic/pb36", ("add16.bas", Add), ("long name.bas", "PRINT 1\n"), ("UNIT.BI", "' x\n")));

    var plan = scripted.Plans.Single();
    Assert.That(plan.Steps.Select(step => step.ToString()), Is.EqualTo(new[] { "pb-compiler --dialect pb36 ADD16.BAS -O ADD16.EXE", "pb-compiler --dialect pb36 LONGNA~1.BAS -O LONGNA~1.EXE" }));
    Assert.That((plan.Files.Keys.Order(), plan.Collect), Is.EqualTo((new[] { "ADD16.BAS", "LONGNA~1.BAS", "UNIT.BI" }, new[] { "ADD16.EXE", "LONGNA~1.EXE" })));
    Assert.That((built.Outcome, built.Diagnostics), Is.EqualTo((RunOutcome.Completed, Array.Empty<Diagnostic>())));
    Assert.That(Directory.EnumerateFiles(built.Directory).Select(Path.GetFileName).Order(StringComparer.Ordinal),
      Is.EqualTo(new[] { "UNIT.BI", "add16.EXE", "add16.bas", "long name.EXE", "long name.bas", "polypiler.profile" }));
    Assert.That(File.ReadAllText(Path.Combine(built.Directory, "long name.EXE")), Is.EqualTo("MZ2"));
  }

  [Test]
  public void Compile_RefusesAnInputWithoutABasFileOrWithAnotherProfile() {
    Assert.That(() => this.Runner(new()).Compile(Input("powerbasic", ("UNIT.BI", "' x\n"))), Throws.ArgumentException.With.Message.StartsWith("the input has no .BAS file"));
    Assert.That(() => this.Runner(new()).Compile(Input("perl/5")), Throws.ArgumentException);
    Assert.That(() => this.Runner(new()).Compile(null!), Throws.ArgumentNullException);
  }

  /// <summary>Test design 15: a rejecting pbc is PLY0030 with one PLY1291 per message, named by the file's own name.</summary>
  [Test]
  public void Compile_WhenAnEarlierStepFails_ReportsTheMessagesOfPbc() {
    var cause = "error: /run/x/ABCDEF~1.BAS(1,10): unexpected '' in expression\nerror: /run/x/ABCDEF~1.BAS(1,10): unexpected '' in expression\nerror: (0,0): routing is mandatory\n";
    var built = this.Runner(new(Result(RunOutcome.BuildFailed, -1, "", null, BuildFailure(cause)))).Compile(Input("powerbasic", ("abcdefghi.bas", "PRINT 1 +\n"), ("B.BAS", "PRINT 2\n")));

    Assert.That((built.Outcome, built.Diagnostics.Select(diagnostic => diagnostic.Code)), Is.EqualTo((RunOutcome.BuildFailed, new[] { "PLY0030", "PLY1291", "PLY1291" })));
    Assert.That((built.Diagnostics[1].File, built.Diagnostics[1].Line, built.Diagnostics[1].Column, built.Diagnostics[1].Message),
      Is.EqualTo(("abcdefghi.bas", 1, 10, "PB-Compiler rejected the input: abcdefghi.bas(1,10): unexpected '' in expression")));
    Assert.That((built.Diagnostics[2].File, built.Diagnostics[2].Message), Is.EqualTo(((string?)null, "PB-Compiler rejected the input: routing is mandatory")));
    Assert.That(Directory.Exists(built.Directory), Is.False);
  }

  [Test]
  public void Compile_WhenTheLastStepFails_IsABuildFailureWithItsOutput() {
    var built = this.Runner(new(Result(RunOutcome.Completed, 1, "garbled\n"))).Compile(Input());

    Assert.That((built.Outcome, built.Diagnostics.Select(diagnostic => diagnostic.Code)), Is.EqualTo((RunOutcome.BuildFailed, new[] { "PLY0030", "PLY1291" })));
    Assert.That((built.Diagnostics[0].Message, built.Diagnostics[1].Message), Is.EqualTo(("target build failed: 'pb-compiler --dialect pb35 ADD16.BAS -O ADD16.EXE' exited with 1", "PB-Compiler rejected the input: garbled")));
  }

  [Test]
  public void Compile_WhenTheBuildIsKilled_PassesItsDiagnosticsOn() {
    var limit = Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "pbc", 1);
    var built = this.Runner(new(Result(RunOutcome.TimedOut, -1, "", null, limit))).Compile(Input());
    Assert.That((built.Outcome, built.Diagnostics), Is.EqualTo((RunOutcome.TimedOut, new[] { limit })));
  }

  [Test]
  public void Rejections_WithoutAnErrorLine_IsTheWholeOutput_AndAnUnknownFileKeepsItsName() {
    Assert.That(PowerBasicRunner.Rejections("  crashed\n", new Dictionary<string, string>()).Single().Message, Is.EqualTo("PB-Compiler rejected the input: crashed"));
    Assert.That(PowerBasicRunner.Rejections("error: C:\\OTHER.BI(3,1): bad\r\n", new Dictionary<string, string> { ["a.bas"] = "A.BAS" }).Single().File, Is.EqualTo("OTHER.BI"));
    Assert.That(() => PowerBasicRunner.Rejections(null!, new Dictionary<string, string>()), Throws.ArgumentNullException);
    Assert.That(() => PowerBasicRunner.Rejections("", null!), Throws.ArgumentNullException);
  }

  /// <summary>Test design 2: the one executable runs in the emulator; its output and DOS exit code are the result's.</summary>
  [Test]
  public void Execute_RunsTheOneExecutableThroughTheBatchFile() {
    var directory = this.Directory_("powerbasic/pb35", ("arith.bas", "PRINT 1\n"), ("arith.EXE", "MZ"));
    var scripted = new Scripted(Emulated(" 3 \r\n 7 \r\n", "1\r\n"));
    var run = this.Runner(scripted).Execute(new(RunOutcome.Completed, directory, [], Result(RunOutcome.Completed, 0)), ["/A", "B"]);

    var plan = scripted.Plans.Single();
    Assert.That((plan.Build.Count, plan.Execute.ToString(), plan.Execute.Environment["SDL_VIDEODRIVER"]), Is.EqualTo((0, "dosbox-x -fastlaunch -nomenu -conf dosbox.conf", "dummy")));
    Assert.That(Text(plan, PowerBasicRunner.Batch), Is.EqualTo("ARITH.EXE /A B > OUT.TXT\r\nIF ERRORLEVEL 1 GOTO FAILED\r\nECHO 0 > EXIT.TXT\r\nGOTO DONE\r\n:FAILED\r\nECHO 1 > EXIT.TXT\r\n:DONE\r\n"));
    Assert.That((Text(plan, PowerBasicRunner.Configuration), plan.Collect), Is.EqualTo((PowerBasicRunner.ConfigurationText, new[] { "OUT.TXT", "EXIT.TXT" })));
    Assert.That(plan.Files.Keys, Does.Not.Contain(PowerBasicRunner.ProfileFile));
    Assert.That((Encoding.Latin1.GetString(run.Stdout.Span), run.ExitCode), Is.EqualTo((" 3 \n 7 \n", 1)));
  }

  [Test]
  public void Execute_WithoutAnExitFileOrOutput_HasExitCodeMinusOne_AndAKilledRunIsPassedOn() {
    var directory = this.Directory_(null, ("P.EXE", "MZ"));
    var run = this.Runner(new(Result(RunOutcome.Completed, 0))).Execute(new(RunOutcome.Completed, directory, [], Result(RunOutcome.Completed, 0)), []);
    Assert.That((run.ExitCode, run.Stdout.Length), Is.EqualTo((-1, 0)));

    var killed = Result(RunOutcome.TimedOut, -1);
    Assert.That(this.Runner(new(killed)).Execute(new(RunOutcome.Completed, directory, [], killed), []), Is.SameAs(killed));
  }

  [Test]
  public void Execute_RefusesABuildWithoutExactlyOneExecutable() {
    var none = this.Directory_(null, ("P.BAS", "PRINT 1\n"));
    var two = this.Directory_(null, ("P.EXE", "MZ"), ("Q.exe", "MZ"));
    Assert.That(() => this.Runner(new()).Execute(new(RunOutcome.Completed, none, [], Result(RunOutcome.Completed, 0)), []), Throws.ArgumentException.With.Message.StartsWith("the build has 0 executable(s)"));
    Assert.That(() => this.Runner(new()).Execute(new(RunOutcome.Completed, two, [], Result(RunOutcome.Completed, 0)), []), Throws.ArgumentException.With.Message.StartsWith("the build has 2 executable(s)"));
    Assert.That(() => this.Runner(new()).Execute(null!, []), Throws.ArgumentNullException);
    Assert.That(() => this.Runner(new()).Execute(new(RunOutcome.Completed, none, [], Result(RunOutcome.Completed, 0)), null!), Throws.ArgumentNullException);
  }

  /// <summary>Test design 1 and 10: the driver gets the images as DOS lines and the outcomes come back in order.</summary>
  [Test]
  public void ExecuteFunction_BuildsTheDriverWithTheUnitsAndReadsItsOutput() {
    var directory = this.Directory_("powerbasic/pb36", ("add16.bas", Add), ("TESTS.BAS", "PRINT 1\n"), ("ADD16.EXE", "MZ"), ("LIB.BI", "' x\n"));
    var scripted = new Scripted(Emulated("0500\r\n!divide-by-zero 11\r\n", "1\r\n", (PowerBasicDriverGenerator.EndFile, "")));
    var outcomes = this.Runner(scripted).ExecuteFunction(directory, "Add16", _ints, [Convert.FromHexString("02000300"), Convert.FromHexString("01000000")]);

    var plan = scripted.Plans.Single();
    Assert.That(outcomes.Select(outcome => outcome.Image is { } image ? Convert.ToHexStringLower(image) : $"!{outcome.Trap} {outcome.NativeTrapName}"), Is.EqualTo(new[] { "0500", "!divide-by-zero 11" }));
    Assert.That(plan.Build.Single().ToString(), Is.EqualTo("pb-compiler --dialect pb36 PLYDRV.BAS -O PLYDRV.EXE"));
    Assert.That((Text(plan, PowerBasicDriverGenerator.InputFile), plan.Trust), Is.EqualTo(("02000300\r\n01000000\r\n", TrustLevel.Untrusted)));
    Assert.That(Text(plan, PowerBasicDriverGenerator.FileName), Does.Contain("$INCLUDE \"ADD16.BAS\"\r\n").And.Not.Contain("TESTS.BAS"));
    Assert.That(plan.Files.Keys, Does.Not.Contain("ADD16.EXE").And.Contain("LIB.BI"));
    Assert.That(plan.Collect, Is.EqualTo(new[] { "OUT.TXT", "EXIT.TXT", PowerBasicDriverGenerator.EndFile }));
  }

  /// <summary>Test design 17: a driver that did not reach its end is PLY1292, whatever its exit code.</summary>
  [TestCase("0\r\n")]
  [TestCase("1\r\n")]
  public void ExecuteFunction_WithoutTheEndFile_IsPLY1292(string exit) {
    var directory = this.Directory_(null, ("ADD16.BAS", Add));
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new(Emulated("0500\r\nRUNTIME ERROR\r\n", exit))).ExecuteFunction(directory, "Add16", _ints, [new byte[4], new byte[4]]))!;

    Assert.That((error.Diagnostics.Single().Code, error.Diagnostics.Single().Message), Is.EqualTo(("PLY1292", "the PowerBASIC program ended outside its error handler: the driver stopped before the last input line")));
    Assert.That(error.Diagnostics.Single().Cause, Is.EqualTo("0500\nRUNTIME ERROR\n"));
  }

  /// <summary>Test design 19: a signature or a source the driver cannot be made for is PLY1295, before anything runs.</summary>
  [TestCase("powerbasic", "DECLARE FUNCTION Loose%(a, b)\n", "the parameter 'a' of 'Loose' is no canonical [BYVAL] <id> AS <TYPE> or <id>() AS <TYPE>")]
  [TestCase("powerbasic", "PRINT 1\n", "no source has a DECLARE line of 'Add16'")]
  [TestCase("perl/5", Add, "the profile 'perl/5' is none of powerbasic/pb35 and powerbasic/pb36")]
  public void ExecuteFunction_WhenNoDriverCanBeMade_IsPLY1295(string profile, string source, string reason) {
    var scripted = new Scripted();
    var directory = this.Directory_(profile, ("UNIT.BAS", source.Replace("Loose", "Add16", StringComparison.Ordinal)));
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(scripted).ExecuteFunction(directory, "Add16", _ints, [new byte[4]]))!;

    Assert.That((error.Diagnostics.Single().Code, error.Diagnostics.Single().Message), Is.EqualTo(("PLY1295", reason.Replace("Loose", "Add16", StringComparison.Ordinal))));
    Assert.That(scripted.Plans, Is.Empty);
  }

  [Test]
  public void ExecuteFunction_WhenTheDriverDoesNotBuild_ReportsTheMessagesOfPbc() {
    var directory = this.Directory_(null, ("ADD16.BAS", Add));
    var cause = "error: /run/x/ADD16.BAS(4,3): undefined\n";
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new(Result(RunOutcome.BuildFailed, -1, "", null, BuildFailure(cause)))).ExecuteFunction(directory, "Add16", _ints, [new byte[4]]))!;

    Assert.That(error.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.File)), Is.EqualTo(new[] { ("PLY0030", (string?)null), ("PLY1291", "ADD16.BAS") }));
  }

  [Test]
  public void ExecuteFunction_WhenTheEmulatorIsKilled_PassesItsDiagnosticsOn() {
    var directory = this.Directory_(null, ("ADD16.BAS", Add));
    var limit = Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "dosbox-x", 5);
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new(Result(RunOutcome.TimedOut, -1, "", null, limit))).ExecuteFunction(directory, "Add16", _ints, [new byte[4]]))!;

    Assert.That(error.Diagnostics, Is.EqualTo(new[] { limit }));
  }

  [Test]
  public void ExecuteFunction_WhenTheOutputBreaksTheProtocol_IsPLY1295() {
    var directory = this.Directory_(null, ("ADD16.BAS", Add));
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new(Emulated("RUNTIME ERROR\r\n", "0\r\n", (PowerBasicDriverGenerator.EndFile, "")))).ExecuteFunction(directory, "Add16", _ints, [new byte[4]]))!;

    Assert.That((error.Diagnostics.Single().Code, error.Diagnostics.Single().Message), Is.EqualTo(("PLY1295", "line 1: not an image in lower-case hexadecimal")));
  }

  /// <summary>Test design 3 and 20: the test program's log, passing, failing and crashed.</summary>
  [Test]
  public void RunTests_BuildsAndRunsTheTestProgram_AndReadsItsLog() {
    var directory = this.Directory_("powerbasic/pb36", ("tests.bas", "$INCLUDE \"TESTLIB.BI\"\n"), ("TESTLIB.BI", "' x\n"), ("TESTS.EXE", "MZ"), ("UNITTEST.LOG", "[SUITE] stale\n"));
    var log = "[SUITE] ONE\r\n  [PASS] sum :: one and one\r\n  [FAIL] product :: two times two (expected=4 actual=5)\r\n  [SKIP] vga\r\n[RESULT] ONE assertions= 2  failed= 1 \r\n";
    var scripted = new Scripted(Emulated("", "1\r\n", (PowerBasicRunner.TestLog, log)));
    var report = this.Runner(scripted).RunTests(directory);

    var plan = scripted.Plans.Single();
    Assert.That((plan.Build.Single().ToString(), Text(plan, PowerBasicRunner.Batch).Split("\r\n")[0]), Is.EqualTo(("pb-compiler --dialect pb36 TESTS.BAS -O TESTS.EXE", "TESTS.EXE > OUT.TXT")));
    Assert.That(plan.Files.Keys, Does.Not.Contain("UNITTEST.LOG").And.Not.Contain("TESTS.EXE"));
    Assert.That((report.Total, report.Passed, report.Failed, report.Skipped), Is.EqualTo((3, 1, 1, 1)));
    Assert.That(report.Failures.Single(), Is.EqualTo(new TestFailure("product", "two times two (expected=4 actual=5)")));
  }

  [Test]
  public void RunTests_ReadsLinesTheProgramPrinted() {
    var directory = this.Directory_(null, ("TESTS.BAS", "PRINT 1\n"));
    var report = this.Runner(new(Emulated("[SUITE] S\r\n[PASS] a :: b\r\n[RESULT] S assertions=1 failed=0\r\n"))).RunTests(directory);
    Assert.That((report.Total, report.Passed), Is.EqualTo((1, 1)));
  }

  [Test]
  public void RunTests_WhenTheProgramCrashed_IsPLY1292() {
    var directory = this.Directory_(null, ("TESTS.BAS", "PRINT 1\n"));
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new(Emulated("RUNTIME ERROR\r\n", "1\r\n", (PowerBasicRunner.TestLog, "[SUITE] S\r\n[PASS] a :: b\r\n")))).RunTests(directory))!;

    Assert.That((error.Diagnostics.Single().Code, error.Diagnostics.Single().Message, error.Diagnostics.Single().Cause),
      Is.EqualTo(("PLY1292", "the PowerBASIC program ended outside its error handler: the suite 'S' has no [RESULT] line", "RUNTIME ERROR\n")));
  }

  [Test]
  public void RunTests_RefusesAProjectWithoutATestProgram_OrOneThatDoesNotBuildOrEnd() {
    var none = this.Directory_(null, ("A.BAS", "PRINT 1\n"));
    Assert.That(Assert.Throws<LanguageRunnerException>(() => this.Runner(new()).RunTests(none))!.Diagnostics.Single().Code, Is.EqualTo("PLY1292"));

    var directory = this.Directory_(null, ("TESTS.BAS", "PRINT 1 +\n"));
    var broken = Assert.Throws<LanguageRunnerException>(() => this.Runner(new(Result(RunOutcome.BuildFailed, -1, "", null, BuildFailure("error: /x/TESTS.BAS(1,10): unexpected\n")))).RunTests(directory))!;
    Assert.That(broken.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0030", "PLY1291" }));

    var limit = Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "dosbox-x", 5);
    Assert.That(Assert.Throws<LanguageRunnerException>(() => this.Runner(new(Result(RunOutcome.TimedOut, -1, "", null, limit))).RunTests(directory))!.Diagnostics, Is.EqualTo(new[] { limit }));
    Assert.That(() => this.Runner(new()).RunTests(" "), Throws.ArgumentException);
  }

  [TestCase("", "the test program wrote no [SUITE] line")]
  [TestCase("[SUITE] A\n[SUITE] B\n[RESULT] B assertions=0 failed=0\n", "the suite 'A' has no [RESULT] line")]
  [TestCase("[SUITE] A\n[RESULT] B assertions=0 failed=0\n", "the [RESULT] line of 'B' ends no open suite")]
  [TestCase("[SUITE] A\n[PASS] x :: y\n[RESULT] A assertions=2 failed=0\n", "the suite 'A' reports assertions=2 failed=0, its lines 1 and 0")]
  [TestCase("[SUITE] A\n[FAIL] lonely\n[RESULT] A assertions=1 failed=1\n", null)]
  [TestCase("[SUITE] A\n[RESULT] A assertions=0 failed=0\n[SUITE] B\n[RESULT] B assertions=0 failed=0\n", null)]
  public void ReadTestLog_SaysWhyTheLinesDoNotShowAnEndedProgram(string text, string? problem) {
    var report = PowerBasicRunner.ReadTestLog(text, out var found);
    Assert.That(found, Is.EqualTo(problem));
    if (text.Contains("lonely", StringComparison.Ordinal))
      Assert.That(report.Failures.Single(), Is.EqualTo(new TestFailure("lonely", "lonely")));
  }

  [Test]
  public void ReadTestLog_RefusesNull() => Assert.That(() => PowerBasicRunner.ReadTestLog(null!, out _), Throws.ArgumentNullException);

  /// <summary>The mismatch detail of every failed vector, PLY1294 after the comparer's diagnostic.</summary>
  [Test]
  public void Explain_GivesEachFailedVectorItsDetail() {
    var vectors = VectorFile.Parse("""
      {"schema":1, "fixture":"pb/explain", "provenance":{"kind":"published","source":"x","detail":"x","generatedBy":"hand"},
       "export":"Add16", "signature":{"parameters":[{"name":"a","type":"i16"},{"name":"b","type":"i16"}],"result":"i16"},
       "vectors":[
         {"name":"right","input":{"hex":"02000300"},"expected":{"hex":"0500"}},
         {"name":"wrong","input":{"hex":"02000300"},"expected":{"hex":"0600"}},
         {"name":"trap","input":{"hex":"01000000"},"expectedTrap":"overflow"},
         {"name":"value","input":{"hex":"01000000"},"expected":{"hex":"0100"}}
       ]}
      """, "explain.vectors.json");
    var report = new ComparisonReport(4, 1, [
      new("right", true, null, "0500", "0500", null),
      new("wrong", false, 0, "0600", "0500", null),
      new("trap", false, 0, "!overflow", "!divide-by-zero", null),
      new("value", false, 0, "0100", "ff", null)
    ]);
    var diagnostics = PowerBasicRunner.Explain(report, vectors);

    Assert.That(diagnostics.Where(diagnostic => diagnostic.Code == "PLY1294").Select(diagnostic => diagnostic.Message),
      Is.EqualTo(new[] { "call 1: expected 6, actual 5", "call 2: expected !overflow, actual !divide-by-zero", "call 3: expected 1, actual ff" }));
    Assert.That(diagnostics.Count(diagnostic => diagnostic.Code != "PLY1294"), Is.EqualTo(3));
  }

  [Test]
  public void Explain_DescribesAVoidResultAndSeveralValues() {
    var vectors = VectorFile.Parse("""
      {"schema":1, "fixture":"pb/explain", "provenance":{"kind":"published","source":"x","detail":"x","generatedBy":"hand"},
       "export":"Dbl", "signature":{"parameters":[{"name":"v","type":"seq<i16>","mode":"inout"}],"result":"i16"},
       "vectors":[{"name":"one","input":{"hex":"00000000"},"expected":{"hex":"010000000000"}}]}
      """, "explain.vectors.json");
    var report = new ComparisonReport(1, 0, [new("one", false, 0, "010000000000", "020000000000", null)]);
    Assert.That(PowerBasicRunner.Explain(report, vectors)[1].Message, Is.EqualTo("call 0: expected result=1, v=[], actual result=2, v=[]"));

    var empty = VectorFile.Parse("""
      {"schema":1, "fixture":"pb/explain", "provenance":{"kind":"published","source":"x","detail":"x","generatedBy":"hand"},
       "export":"Tick", "signature":{"parameters":[],"result":"void"},
       "vectors":[{"name":"one","input":{"hex":""},"expectedTrap":"overflow"}]}
      """, "explain.vectors.json");
    Assert.That(PowerBasicRunner.Explain(new(1, 0, [new("one", false, 0, "!overflow", "", null)]), empty)[1].Message, Is.EqualTo("call 0: expected !overflow, actual nothing"));
    Assert.That(() => PowerBasicRunner.Explain(null!, empty), Throws.ArgumentNullException);
    var unsigned = VectorFile.Parse("""
      {"schema":1, "fixture":"pb/explain", "provenance":{"kind":"published","source":"x","detail":"x","generatedBy":"hand"},
       "vectors":[{"name":"one","input":{"hex":"00"},"expected":{"hex":"00"}}]}
      """, "explain.vectors.json");
    Assert.That(() => PowerBasicRunner.Explain(report, unsigned), Throws.TypeOf<ImageException>().With.Message.EqualTo("a vector file used by a language runner requires a call signature"));
    Assert.That(() => PowerBasicRunner.Explain(report, null!), Throws.ArgumentNullException);
  }

}
