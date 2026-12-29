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

/// <summary>
/// The PHP runner without the toolchain (#727): the plans it makes and what it makes of every kind of
/// answer, given by a runner that replays recorded ones. The acceptance project runs the same against
/// the pinned php.
/// </summary>
[TestFixture]
public sealed class PhpRunnerUnitTests {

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

  private static readonly CallSignature _mod = new([new("a", ImageType.I64, ParameterMode.In), new("b", ImageType.I64, ParameterMode.In)], ImageType.I64);

  private static readonly string[] _fixed = [.. PhpRunner.Arguments([])];

  private static RunnerInput Input(params (string Name, string Text)[] files)
    => new(files.ToDictionary(file => file.Name, file => (ReadOnlyMemory<byte>)Encoding.UTF8.GetBytes(file.Text), StringComparer.Ordinal), "f", _mod, "php/8.5", TrustLevel.Trusted);

  private DirectoryInfo? _workspace;

  [SetUp]
  public void CreateWorkspace() => this._workspace = Directory.CreateTempSubdirectory("polypiler-php-unit-");

  [TearDown]
  public void DeleteWorkspace() => this._workspace?.Delete(true);

  private PhpRunner Runner(Replay replay, string? artifacts = "/cache") => new(replay, this._workspace!.FullName, artifacts: artifacts);

  private string Program(params (string Name, string Text)[] files) {
    var directory = Path.Combine(this._workspace!.FullName, "program");
    foreach (var (name, text) in files) {
      Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(directory, name))!);
      File.WriteAllText(Path.Combine(directory, name), text);
    }

    return directory;
  }

  private static string[] Codes(IEnumerable<Diagnostic> diagnostics) => [.. diagnostics.Select(diagnostic => diagnostic.Code)];

  [Test]
  public void TheRunner_IsPhpOnPhpComposerAndPhpUnit() {
    var runner = this.Runner(new Replay());
    Assert.That((runner.Language, runner.Toolchains), Is.EqualTo(("php", new[] { "php", "composer", "phpunit" })));
  }

  [Test]
  public void EveryPhp_StartsWithTheFixedConfiguration_AndTheExtensionsOfTheLock() {
    Assert.That(PhpRunner.Arguments(["mbstring", "dom"]), Is.EqualTo(new[] {
      "-n", "-d", "display_errors=stderr", "-d", "error_reporting=-1", "-d", "precision=17", "-d", "serialize_precision=-1",
      "-d", "zend.assertions=1", "-d", "assert.exception=1", "-d", "date.timezone=UTC", "-d", "opcache.enable_cli=0",
      "-d", "extension=mbstring", "-d", "extension=dom", "-d", "memory_limit=-1" }));
    var replay = new Replay(Result(RunOutcome.Completed, 0, "No syntax errors detected in a.php\n"));
    _ = new PhpRunner(replay, this._workspace!.FullName, extensions: ["zip"]).Compile(Input(("a.php", "")));
    Assert.That(replay.Plans.Single().Execute.Arguments, Is.EqualTo((string[])[.. PhpRunner.Arguments(["zip"]), "-l", "a.php"]));
  }

  [Test]
  public void Compile_LintsEveryPhpFile_AndKeepsTheFiles() {
    var replay = new Replay(Result(RunOutcome.Completed, 0, "No syntax errors detected\n"));
    var built = this.Runner(replay).Compile(Input(("b.php", "<?php"), ("a.php", "<?php"), ("src/c.php", "<?php"), ("notes.txt", "x")));

    Assert.That(built.Outcome, Is.EqualTo(RunOutcome.Completed));
    Assert.That(replay.Plans.Select(plan => plan.Execute.Arguments[^1]), Is.EqualTo(new[] { "a.php", "b.php", "src/c.php" }));
    Assert.That(replay.Plans.All(plan => plan.Execute.Toolchain == "php" && plan.Build.Count == 0), Is.True);
    Assert.That(File.ReadAllText(Path.Combine(built.Directory, "src", "c.php")), Is.EqualTo("<?php"));
    Assert.That(File.Exists(Path.Combine(built.Directory, "notes.txt")), Is.True);
  }

  [TestCase(255, "PHP Parse error:  syntax error, unexpected token \"{\", expecting variable in a.php on line 1\n", "Errors parsing a.php\n", "PHP syntax check failed: syntax error, unexpected token \"{\", expecting variable in a.php:1")]
  [TestCase(255, "Fatal error: Cannot redeclare function f() in a.php on line 7\n", "", "PHP syntax check failed: Cannot redeclare function f() in a.php:7")]
  [TestCase(0, "PHP Deprecated:  Optional parameter $a declared before required parameter $b is implicitly treated as a required parameter in a.php on line 3\n", "No syntax errors detected in a.php\n",
    "PHP syntax check failed: PHP Deprecated:  Optional parameter $a declared before required parameter $b is implicitly treated as a required parameter in a.php on line 3 in a.php:0")]
  [TestCase(1, "", "", "PHP syntax check failed: exit code 1 in a.php:0")]
  [TestCase(1, "", "Errors parsing a.php\n", "PHP syntax check failed: Errors parsing a.php in a.php:0")]
  public void ARejection_IsPLY0030AndPLY2491(int exitCode, string stderr, string stdout, string message) {
    var replay = new Replay(Result(RunOutcome.Completed, exitCode, stdout, stderr));
    var built = this.Runner(replay).Compile(Input(("a.php", "<?php"), ("b.php", "<?php")));

    Assert.That((built.Outcome, Codes(built.Diagnostics), replay.Plans.Count), Is.EqualTo((RunOutcome.BuildFailed, new[] { "PLY0030", "PLY2491" }, 1)));
    Assert.That(built.Diagnostics[1].Message, Is.EqualTo(message));
    Assert.That(built.Diagnostics[0].Message, Is.EqualTo($"target build failed: 'php -l a.php' exited with {exitCode}"));
    Assert.That(Directory.Exists(built.Directory), Is.False);
  }

  [Test]
  public void ACheckThatEndsOtherwise_KeepsItsDiagnostics() {
    var timeout = Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "time", 1000L);
    var built = this.Runner(new Replay(Result(RunOutcome.TimedOut, -1, diagnostics: timeout))).Compile(Input(("a.php", "")));

    Assert.That((built.Outcome, Codes(built.Diagnostics)), Is.EqualTo((RunOutcome.TimedOut, new[] { "PLY0031" })));
  }

  [Test]
  public void ExecuteFunction_RequiresTheSources_AndReadsTheInputFile() {
    var replay = new Replay(Result(RunOutcome.Completed, 0, "ffffffffffffffff\n!divide-by-zero DivisionByZeroError\n"));
    var directory = this.Program(("z.php", ""), ("src/b.php", ""), ("vendor/autoload.php", ""), ("tests/T.php", ""), ("a.php", ""), ("readme.md", ""));
    var outcomes = this.Runner(replay).ExecuteFunction(directory, "f", _mod, [new byte[16], new byte[16]]);
    var plan = replay.Plans.Single();
    var driver = Encoding.UTF8.GetString(plan.Files[PhpDriverGenerator.FileName].Span);

    Assert.That(outcomes.Select(outcome => outcome.Trap?.ToString() ?? Convert.ToHexStringLower(outcome.Image!)), Is.EqualTo(new[] { "ffffffffffffffff", "divide-by-zero" }));
    Assert.That(outcomes[1].NativeTrapName, Is.EqualTo("DivisionByZeroError"));
    Assert.That(plan.Execute.Arguments, Is.EqualTo((string[])[.. _fixed, PhpDriverGenerator.FileName, PhpDriverGenerator.InputFileName]));
    Assert.That(Encoding.ASCII.GetString(plan.Files[PhpDriverGenerator.InputFileName].Span), Is.EqualTo(new string('0', 32) + "\n" + new string('0', 32) + "\n"));
    Assert.That(driver, Does.Contain("const POLYPILER_REQUIRES = ['a.php', 'z.php', 'src/b.php'];"));
  }

  [Test]
  public void ADriverWithoutAPhpFile_RequiresNothing() {
    var replay = new Replay(Result(RunOutcome.Completed, 0, "0100000000000000\n"));
    _ = this.Runner(replay).ExecuteFunction(this.Program(("polypiler_driver.php", "old")), "f", _mod, [new byte[16]]);

    Assert.That(Encoding.UTF8.GetString(replay.Plans.Single().Files[PhpDriverGenerator.FileName].Span), Does.Contain("const POLYPILER_REQUIRES = [];"));
  }

  [TestCase(97, "f: line 1: the input image ends inside a value", "'f': line 1: the input image ends inside a value")]
  [TestCase(98, "f: not a defined function or static method of a.php", "'f': not a defined function or static method of a.php")]
  [TestCase(97, "something else", "'f': something else")]
  public void AProtocolExit_IsPLY2495(int exitCode, string stderr, string message) {
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.Completed, exitCode, "", stderr + "\n")))
      .ExecuteFunction(this.Program(("a.php", "")), "f", _mod, [new byte[16]]))!;

    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { "PLY2495" }));
    Assert.That(error.Diagnostics[0].Message, Is.EqualTo(message));
  }

  [Test]
  public void APlatformExit_IsPLY2496() {
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.Completed, 96, "", "4\n")))
      .ExecuteFunction(this.Program(("a.php", "")), "f", _mod, [new byte[16]]))!;

    Assert.That(error.Diagnostics.Single().Message, Is.EqualTo("the php build has 4-byte integers; 8 are required"));
  }

  [Test]
  public void TheIntegerSize_IsWhatThePlatformCheckSees() {
    var replay = new Replay(Result(RunOutcome.Completed, 0, "0100000000000000\n"));
    _ = new PhpRunner(replay, this._workspace!.FullName) { IntegerSize = 4 }.ExecuteFunction(this.Program(("a.php", "")), "f", _mod, [new byte[16]]);

    Assert.That(Encoding.UTF8.GetString(replay.Plans.Single().Files[PhpDriverGenerator.FileName].Span), Does.Contain("const POLYPILER_INT_SIZE = 4;"));
  }

  [Test]
  public void AnyOtherExit_IsPLY2492WithTheCodeAndStandardError() {
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.Completed, 255, "", "PHP Fatal error:  Uncaught Error\n")))
      .ExecuteFunction(this.Program(("a.php", "")), "f", _mod, [new byte[16]]))!;

    Assert.That(error.Diagnostics.Single().Message, Is.EqualTo("php exited with 255: PHP Fatal error:  Uncaught Error"));
  }

  [Test]
  public void ADriverRunThatHitsALimit_KeepsItsDiagnostic() {
    var timeout = Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "time", 1000L);
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.TimedOut, -1, diagnostics: timeout)))
      .ExecuteFunction(this.Program(("a.php", "")), "f", _mod, [new byte[16]]))!;

    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { "PLY0031" }));
  }

  [Test]
  public void ASignatureOrExportWithoutAPhpValue_IsRefusedBeforeAnyRun() {
    var replay = new Replay();
    var signature = new CallSignature([new("s", ImageType.Parse("utf16"), ParameterMode.In)], null);
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(replay).ExecuteFunction(this.Program(("a.php", "")), "f", signature, [new byte[4]]))!;
    var export = Assert.Throws<LanguageRunnerException>(() => this.Runner(replay).ExecuteFunction(this.Program(("a.php", "")), "f()", _mod, [new byte[16]]))!;

    Assert.That((Codes(error.Diagnostics), replay.Plans.Count), Is.EqualTo((new[] { "PLY2495" }, 0)));
    Assert.That(error.Diagnostics[0].Message, Is.EqualTo("'f': parameter 's' has the type utf16, which has no PHP value in the runner"));
    Assert.That(export.Diagnostics.Single().Message, Is.EqualTo("'f()': the export 'f()' has 'f()', which is no PHP name"));
  }

  [Test]
  public void AnInputThatDoesNotFit_IsPLY2495() {
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay()).ExecuteFunction(this.Program(("a.php", "")), "f", _mod, [new byte[3]]))!;

    Assert.That((Codes(error.Diagnostics), error.Diagnostics[0].Message), Is.EqualTo((new[] { "PLY2495" }, error.Diagnostics[0].Message)));
    Assert.That(error.Diagnostics[0].Message, Does.StartWith("'input': "));
  }

  [Test]
  public void OutputOffTheProtocol_IsPLY2495() {
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.Completed, 0, "zz\n")))
      .ExecuteFunction(this.Program(("a.php", "")), "f", _mod, [new byte[16]]))!;

    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { "PLY2495" }));
    Assert.That(error.Diagnostics[0].Message, Does.StartWith("'driver': "));
  }

  [Test]
  public void Reflect_ReadsTheDeclarations() {
    var replay = new Replay(Result(RunOutcome.Completed, 0, """{"p":[{"n":"a","t":"int","r":false},{"n":"b","t":"?string","r":true}],"r":"void"}""" + "\n"));
    var signature = this.Runner(replay).Reflect(this.Program(("a.php", "")), "Ns\\f");

    Assert.That(signature.ToString(), Is.EqualTo("(a: i64 in, b: opt<bytes> inout) -> void"));
    Assert.That(Encoding.UTF8.GetString(replay.Plans.Single().Files[PhpDriverGenerator.FileName].Span), Does.Contain("define('POLYPILER_SIGNATURE', null);"));
    Assert.That(replay.Plans.Single().Files[PhpDriverGenerator.InputFileName].Length, Is.Zero);
  }

  [TestCase("""{"p":[{"n":"a","t":"array","r":false}],"r":"int"}""", "PLY0064", "signature: parameter 'a' is declared 'array', and PHP does not declare the element type of an array; state the signature")]
  [TestCase("""{"p":[{"n":"a","t":null,"r":false}],"r":"int"}""", "PLY0064", "signature: parameter 'a' declares no type")]
  [TestCase("not json", "PLY2495", "'f': the declarations are no JSON: ")]
  [TestCase("""{"r":"int"}""", "PLY2495", "'f': the declarations are no JSON: ")]
  [TestCase("""{"p":[{"n":"a","t":1,"r":false}],"r":"int"}""", "PLY2495", "'f': the declarations are no JSON: ")]
  public void DeclarationsWithoutASignature_AreRefused(string stdout, string code, string message) {
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.Completed, 0, stdout))).Reflect(this.Program(("a.php", "")), "f"))!;

    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { code }));
    Assert.That(error.Diagnostics[0].Message, Does.StartWith(message));
  }

  [Test]
  public void AReflectionThatFails_KeepsItsDiagnostics() {
    var missing = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.Completed, 98, "", "f: not a defined function or static method of a.php")))
      .Reflect(this.Program(("a.php", "")), "f"))!;
    var timeout = Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "time", 1000L);
    var limited = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.TimedOut, -1, diagnostics: timeout))).Reflect(this.Program(("a.php", "")), "f"))!;
    var refused = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay()).Reflect(this.Program(("a.php", "")), "1f"))!;

    Assert.That((Codes(missing.Diagnostics), Codes(limited.Diagnostics), Codes(refused.Diagnostics)), Is.EqualTo((new[] { "PLY2495" }, new[] { "PLY0031" }, new[] { "PLY2495" })));
    Assert.That(missing.Message, Does.StartWith("reflecting 'f' ended with Completed"));
  }

  [Test]
  public void Execute_RunsTheFirstFileWithItsArguments() {
    var replay = new Replay(Result(RunOutcome.Completed, 0, "hi\n"));
    var run = this.Runner(replay).Execute(new(RunOutcome.Completed, this.Program(("main.php", ""), ("util.php", "")), [], Result(RunOutcome.Completed, 0)), ["one"]);

    Assert.That(Encoding.UTF8.GetString(run.Stdout.Span), Is.EqualTo("hi\n"));
    Assert.That(replay.Plans.Single().Execute.Arguments, Is.EqualTo((string[])[.. _fixed, "main.php", "one"]));
  }

  [Test]
  public void Execute_RefusesAProgramWithoutPhpFile()
    => Assert.Throws<ArgumentException>(() => this.Runner(new Replay()).Execute(new(RunOutcome.Completed, this.Program(("a.txt", "")), [], Result(RunOutcome.Completed, 0)), []));

  [Test]
  public void RunHelper_RunsTheScriptWithItsInput() {
    var replay = new Replay(Result(RunOutcome.Completed, 0, "ok"));
    var script = Path.Combine(this.Program(("helper.php", "<?php echo 1;")), "helper.php");
    _ = this.Runner(replay).RunHelper(script, ["x"], Encoding.UTF8.GetBytes("in"));
    var plan = replay.Plans.Single();

    Assert.That(plan.Execute.Arguments, Is.EqualTo((string[])[.. _fixed, "helper.php", "x"]));
    Assert.That(Encoding.UTF8.GetString(plan.Execute.Stdin.Span), Is.EqualTo("in"));
  }

  private const string JUnit = """
    <?xml version="1.0" encoding="UTF-8"?>
    <testsuites><testsuite name="sample" tests="2">
      <testcase name="testAdd" class="Sample\Tests\CalcTest"/>
      <testcase name="testWrong" class="Sample\Tests\CalcTest"><failure type="PHPUnit\Framework\ExpectationFailedException">Failed asserting that 5 is identical to 6.</failure></testcase>
    </testsuite></testsuites>
    """;

  private string Package(bool locked = true) {
    var files = new List<(string, string)> { ("composer.json", "{}"), ("src/Calc.php", "<?php"), ("tests/CalcTest.php", "<?php"), ("vendor/autoload.php", "<?php"), ("junit.xml", "old") };
    if (locked)
      files.Add(("composer.lock", "{}"));
    return this.Program([.. files]);
  }

  [Test]
  public void RunTests_InstallsFromTheCacheOffline_AndReadsTheJUnitReport() {
    var replay = new Replay(Result(RunOutcome.Completed, 1, "FAILURES!") with { Collected = new Dictionary<string, ReadOnlyMemory<byte>> { ["junit.xml"] = Encoding.UTF8.GetBytes(JUnit) } });
    var report = this.Runner(replay, "/var/cache/php").RunTests(this.Package());
    var plan = replay.Plans.Single();
    var install = plan.Build.Single();

    Assert.That((report.Total, report.Passed, report.Failed, report.Failures.Single().Name), Is.EqualTo((2, 1, 1, "testWrong")));
    Assert.That((install.Toolchain, install.Arguments), Is.EqualTo(("composer", new[] { "install", "--no-interaction", "--no-progress", "--no-scripts" })));
    Assert.That(install.Environment, Is.EquivalentTo(new Dictionary<string, string> { ["COMPOSER_HOME"] = ".composer", ["COMPOSER_NO_INTERACTION"] = "1", ["COMPOSER_DISABLE_NETWORK"] = "1" }));
    Assert.That(JsonNode.Parse(Encoding.UTF8.GetString(plan.Files[".composer/config.json"].Span))!.ToJsonString(), Is.EqualTo("""{"config":{"cache-dir":"/var/cache/php","cache-read-only":true}}"""));
    Assert.That(plan.Execute.Arguments, Is.EqualTo((string[])[.. _fixed, "vendor/bin/phpunit", "--log-junit", "junit.xml"]));
    Assert.That((plan.Collect, plan.Files.Keys.Where(name => name.StartsWith("vendor/", StringComparison.Ordinal) || name == "junit.xml")), Is.EqualTo((new[] { "junit.xml" }, Array.Empty<string>())));
    Assert.That(PhpRunner.Explain(report).Single().Message, Is.EqualTo("phpunit: 1 of 2 tests failed"));
    Assert.That(PhpRunner.Explain(new TestReport(3, 3, 0, 0, [])), Is.Empty);
  }

  [Test]
  public void RunTests_TakesTheCacheFromTheEnvironment() {
    var before = Environment.GetEnvironmentVariable(PhpRunner.ArtifactsVariable);
    try {
      Environment.SetEnvironmentVariable(PhpRunner.ArtifactsVariable, "/from/env");
      var replay = new Replay(Result(RunOutcome.Completed, 0) with { Collected = new Dictionary<string, ReadOnlyMemory<byte>> { ["junit.xml"] = Encoding.UTF8.GetBytes(JUnit) } });
      _ = new PhpRunner(replay, this._workspace!.FullName).RunTests(this.Package());
      Assert.That(Encoding.UTF8.GetString(replay.Plans.Single().Files[".composer/config.json"].Span), Does.Contain("/from/env"));
      Environment.SetEnvironmentVariable(PhpRunner.ArtifactsVariable, null);
      var error = Assert.Throws<LanguageRunnerException>(() => new PhpRunner(new Replay(), this._workspace.FullName).RunTests(this.Package()))!;
      Assert.That(error.Diagnostics[1].Message, Is.EqualTo("composer: POLYPILER_PHP_ARTIFACTS names no Composer cache"));
    } finally {
      Environment.SetEnvironmentVariable(PhpRunner.ArtifactsVariable, before);
    }
  }

  [Test]
  public void RunTests_WithoutComposerLock_IsPLY0030AndPLY2497BeforeAnyRun() {
    var replay = new Replay();
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(replay).RunTests(this.Package(false)))!;

    Assert.That((Codes(error.Diagnostics), replay.Plans.Count), Is.EqualTo((new[] { "PLY0030", "PLY2497" }, 0)));
    Assert.That(error.Diagnostics[0].Message, Is.EqualTo("target build failed: 'composer install --no-interaction --no-progress --no-scripts' exited with -1"));
    Assert.That(error.Diagnostics[1].Message, Does.StartWith("composer: ").And.EndWith("has no composer.lock"));
  }

  [TestCase("Installing dependencies from lock file\n  - Installing phpunit/phpunit (13.5.2)\nThe download is disabled by COMPOSER_DISABLE_NETWORK\n", "composer: The download is disabled by COMPOSER_DISABLE_NETWORK")]
  [TestCase("", "composer: exit code 2")]
  public void AComposerInstallThatFails_IsPLY0030AndPLY2497(string stderr, string message) {
    var failed = Diagnostic.Create(RunnerDiagnostics.BuildFailed, null, "composer install", 2);
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.BuildFailed, 2, "", stderr, failed))).RunTests(this.Package()))!;

    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { "PLY0030", "PLY2497" }));
    Assert.That(error.Diagnostics[1].Message, Is.EqualTo(message));
  }

  [Test]
  public void ATestRunWithoutReport_IsPLY2492() {
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.Completed, 255, "", "PHP Fatal error: Class not found"))).RunTests(this.Package()))!;

    Assert.That(error.Diagnostics.Single().Message, Is.EqualTo("php exited with 255: PHP Fatal error: Class not found"));
  }

  [Test]
  public void ATestRunThatHitsALimit_KeepsItsDiagnostic() {
    var timeout = Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "time", 1000L);
    var error = Assert.Throws<LanguageRunnerException>(() => this.Runner(new Replay(Result(RunOutcome.TimedOut, -1, diagnostics: timeout))).RunTests(this.Package()))!;

    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { "PLY0031" }));
  }

  [Test]
  public void AWrongExpectation_IsExplainedWithTheValues() {
    var vectors = VectorFile.Parse("""
      {"schema":1,"fixture":"php/runner/unit","provenance":{"kind":"published","source":"x","detail":"by hand","generatedBy":"hand"},
       "export":"f","signature":{"parameters":[{"name":"a","type":"i64"},{"name":"b","type":"i64"}],"result":"i64"},
       "vectors":[{"name":"ok","input":{"hex":"f9ffffffffffffff0300000000000000"},"expected":{"hex":"ffffffffffffffff"}},
                  {"name":"wrong","input":{"hex":"f9ffffffffffffff0300000000000000"},"expected":{"hex":"0200000000000000"}},
                  {"name":"trap","input":{"hex":"01000000000000000000000000000000"},"expectedTrap":"divide-by-zero"},
                  {"name":"class","input":{"hex":"01000000000000000000000000000000"},"expectedTrap":"divide-by-zero"}]}
      """, "unit.vectors.json");
    var replay = new Replay(Result(RunOutcome.Completed, 0, "No syntax errors detected\n"),
      Result(RunOutcome.Completed, 0, "ffffffffffffffff\nffffffffffffffff\nffffffffffffffff\n!invalid-argument TypeError\n"));
    var report = this.Runner(replay).RunVectors(Input(("a.php", "")), vectors);
    var diagnostics = PhpRunner.Explain(report, vectors);

    Assert.That(Codes(diagnostics), Is.EqualTo(new[] { "PLY0051", "PLY2494", "PLY0051", "PLY2494", "PLY0051", "PLY2494" }));
    Assert.That(diagnostics.Where(diagnostic => diagnostic.Code == "PLY2494").Select(diagnostic => diagnostic.Message),
      Is.EqualTo(new[] { "call 1: expected 2, actual -1", "call 2: expected !divide-by-zero, actual -1", "call 3: expected !divide-by-zero, actual !invalid-argument" }));
  }

  [TestCase("(x: i64 inout) -> void", "2a00000000000000", "2b00000000000000", "call 0: expected x=43, actual x=42")]
  [TestCase("(x: i64 inout) -> i64", "01000000000000002a00000000000000", "01000000000000002b00000000000000", "call 0: expected result=1, x=43, actual result=1, x=42")]
  public void AMismatchOfSeveralValues_NamesEach(string signature, string actual, string expected, string message) {
    var parsed = Signature(signature);
    var parameters = string.Join(",", parsed.Parameters.Select(parameter => $$"""{"name":"{{parameter.Name}}","type":"{{parameter.Type}}","mode":"inout"}"""));
    var input = parsed.Parameters.Count == 0 ? "" : "2900000000000000";
    var vectors = VectorFile.Parse($$$"""
      {"schema":1,"fixture":"php/runner/unit","provenance":{"kind":"published","source":"x","detail":"by hand","generatedBy":"hand"},
       "export":"f","signature":{"parameters":[{{{parameters}}}],"result":"{{{parsed.Result?.ToString() ?? "void"}}}"},
       "vectors":[{"name":"one","input":{"hex":"{{{input}}}"},"expected":{"hex":"{{{expected}}}"}}]}
      """, "unit.vectors.json");
    var replay = new Replay(Result(RunOutcome.Completed, 0, "No syntax errors detected\n"), Result(RunOutcome.Completed, 0, actual + "\n"));
    var report = this.Runner(replay).RunVectors(Input(("a.php", "")) with { Signature = parsed }, vectors);

    Assert.That(PhpRunner.Explain(report, vectors)[1].Message, Is.EqualTo(message));
  }

  private static CallSignature Signature(string text) => text switch {
    "(x: i64 inout) -> void" => new([new("x", ImageType.I64, ParameterMode.InOut)], null),
    _ => new([new("x", ImageType.I64, ParameterMode.InOut)], ImageType.I64)
  };

  [Test]
  public void AVectorFileWithoutSignature_IsPLY0064() {
    var vectors = VectorFile.Parse("""
      {"schema":1,"fixture":"php/runner/unit","provenance":{"kind":"published","source":"x","detail":"by hand","generatedBy":"hand"},
       "vectors":[{"name":"ok","input":{"hex":"00"},"expected":{"hex":"00"}}]}
      """, "unit.vectors.json");

    Assert.Throws<ImageException>(() => PhpRunner.Explain(new(0, 0, []), vectors));
  }

  [Test]
  public void SyntaxError_ReadsTheMessageAndLine() {
    Assert.That(PhpRunner.SyntaxError("PHP Parse error:  unexpected end of file in x.php on line 12\nErrors parsing x.php", "x.php", 255), Is.EqualTo(("unexpected end of file", "12")));
    Assert.That(PhpRunner.SyntaxError("\n\n", "x.php", 3), Is.EqualTo(("exit code 3", "0")));
  }

  [Test]
  public void TheArguments_AreChecked() {
    Assert.Throws<ArgumentNullException>(() => new PhpRunner(null!, "w"));
    Assert.Throws<ArgumentException>(() => new PhpRunner(new Replay(), " "));
    var runner = this.Runner(new Replay());
    Assert.Throws<ArgumentNullException>(() => runner.Compile(null!));
    Assert.Throws<ArgumentNullException>(() => runner.Execute(null!, []));
    Assert.Throws<ArgumentNullException>(() => runner.Execute(new(RunOutcome.Completed, "x", [], Result(RunOutcome.Completed, 0)), null!));
    Assert.Throws<ArgumentException>(() => runner.RunHelper(" ", [], default));
    Assert.Throws<ArgumentNullException>(() => runner.RunHelper("x.php", null!, default));
    Assert.Throws<ArgumentException>(() => runner.RunTests(" "));
    Assert.Throws<ArgumentException>(() => runner.Reflect(" ", "f"));
    Assert.Throws<ArgumentNullException>(() => PhpRunner.Explain(null!, null!));
    Assert.Throws<ArgumentNullException>(() => PhpRunner.Explain(new ComparisonReport(0, 0, []), null!));
    Assert.Throws<ArgumentNullException>(() => PhpRunner.Explain((TestReport)null!));
    Assert.Throws<ArgumentNullException>(() => PhpRunner.Arguments(null!));
    Assert.Throws<ArgumentNullException>(() => PhpRunner.SyntaxError(null!, "x", 0));
  }

}
