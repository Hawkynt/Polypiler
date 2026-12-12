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
/// The PHP runner against the locked <c>php</c> (#727), along the test design of the work order: the
/// fixtures of <c>tests/fixtures/php/runner</c> are checked and run as written and reproduce the images
/// their vector files state by hand; every image type the runner carries round-trips at its limits,
/// results are checked by type, every throwable is classified by the trap table, and every failure is
/// reported with its code.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("pyperl")]
[RequiresToolchain(PhpRunner.Toolchain)]
public sealed class PhpRunnerCaseTests {

  internal static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "php", "runner");

  private DirectoryInfo? _workspace;

  [SetUp]
  public void CreateWorkspace() => this._workspace = Directory.CreateTempSubdirectory("polypiler-php-");

  [TearDown]
  public void DeleteWorkspace() => this._workspace?.Delete(true);

  /// <summary>The sandbox of this host, vouched for as isolating: the fixtures are this repository's own.</summary>
  private sealed class FixtureSandbox(ISandbox inner) : ISandbox {

    public IsolationLevel Isolation => IsolationLevel.Isolated;

    public IReadOnlyList<string> CommandLine(SandboxCommand command) => inner.CommandLine(command);

    public IProcessTreeMonitor Watch(Process process, RunLimits limits) => inner.Watch(process, limits);

  }

  /// <summary>The extensions the <c>php</c> entry of the lock lists.</summary>
  internal static IReadOnlyList<string> Extensions => ToolchainLock.Load(Path.Combine(PrototypeFixture.RepositoryRoot, "tooling", "toolchains.lock"))[PhpRunner.Toolchain].Extensions;

  /// <summary>The cross-language runner of these tests: the host's sandbox, vouched for, and the lock's toolchains.</summary>
  internal static ICrossLanguageRunner CrossRunner(IToolchainResolver? toolchains = null) => new CrossLanguageRunner(new FixtureSandbox(RunnerTesting.Host), toolchains ?? RunnerTesting.Toolchains);

  internal static PhpRunner Runner(string workspace, RunLimits? driverLimits = null, IToolchainResolver? toolchains = null, string? artifacts = null)
    => new(CrossRunner(toolchains), workspace, null, driverLimits, Extensions, artifacts);

  internal static RunnerInput Input(string name, string source, string export, string signature)
    => new(new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [name] = Encoding.UTF8.GetBytes(source) }, export, NodeRunnerCaseTests.Signature(signature), "php/8.5", TrustLevel.Trusted);

  internal static RunnerInput FixtureInput(string file, string export, string signature)
    => Input(file, File.ReadAllText(Path.Combine(Fixtures, file)), export, signature);

  private static RunnerInput Php(string source, string export, string signature) => Input("f.php", "<?php\n\n" + source + "\n", export, signature);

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

  private const string Identity = "function id(mixed $x): mixed { return $x; }";

  /// <summary>Test design 1: the vector file of <c>mod.php</c> passes, and a recording of it is byte-stable and passes again.</summary>
  [Test]
  public void TheModFixture_ReproducesItsVectors_AndRecordsThemStably() {
    var vectors = VectorFile.Load(Path.Combine(Fixtures, "mod.vectors.json"));
    var input = FixtureInput("mod.php", vectors.Export!, "(a: i64 in, b: i64 in) -> i64");
    var runner = Runner(this._workspace!.FullName);
    var report = runner.RunVectors(input, vectors);

    Assert.That((report.Total, report.Passed), Is.EqualTo((3, 3)), string.Join("\n", PhpRunner.Explain(report, vectors)));
    Assert.That(report.Outcomes[0].ActualHex, Is.EqualTo("ffffffffffffffff"));

    var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "mod.vectors.json")))!;
    foreach (var vector in json["vectors"]!.AsArray()) {
      _ = vector!.AsObject().Remove("expected");
      _ = vector.AsObject().Remove("expectedTrap");
    }
    var blank = VectorFile.Parse(json.ToJsonString(), "mod.vectors.json");
    var first = runner.Record(input, blank);
    var second = runner.Record(input, blank);
    Assert.That(first.Provenance.GeneratedBy, Is.EqualTo("php"));
    Assert.That(second.Vectors.Select(vector => vector.Expected is null ? $"!{vector.ExpectedTrap}" : Convert.ToHexStringLower(vector.Expected)),
      Is.EqualTo(first.Vectors.Select(vector => vector.Expected is null ? $"!{vector.ExpectedTrap}" : Convert.ToHexStringLower(vector.Expected))));
    Assert.That(runner.RunVectors(input, first).Verified, Is.True);
  }

  /// <summary>Test design 11: one line per input image in order; the trap does not stop the calls after it.</summary>
  [Test]
  public void ExecuteFunction_PrintsOneLinePerImageInOrder_AndATrapDoesNotStopTheRest()
    => Assert.That(this.Calls(FixtureInput("mod.php", "f", "(a: i64 in, b: i64 in) -> i64"), "f9ffffffffffffff0300000000000000", "01000000000000000000000000000000", "0700000000000000fdffffffffffffff"),
      Is.EqualTo(new[] { "ffffffffffffffff", "!divide-by-zero DivisionByZeroError", "0100000000000000" }));

  /// <summary>Test designs 3, 6, 7 and 9: one value per row of the declaration table and the limits of each come back unchanged.</summary>
  [TestCase("i64", "0500000000000000")]
  [TestCase("i64", "0000000000000080")]
  [TestCase("i64", "ffffffffffffff7f")]
  [TestCase("f64", "0000000000000080")]
  [TestCase("f64", "000000000000f07f")]
  [TestCase("f64", "010000000000f87f")]
  [TestCase("bool", "01")]
  [TestCase("bool", "00")]
  [TestCase("bytes", "00000000")]
  [TestCase("bytes", "0100000041")]
  [TestCase("bytes", "0300000000ff80")]
  [TestCase("utf8", "02000000c3a9")]
  [TestCase("seq<i64>", "020000000100000000000000" + "0200000000000000")]
  [TestCase("seq<bytes>", "02000000" + "0100000061" + "00000000")]
  [TestCase("seq<seq<i64>>", "02000000" + "00000000" + "01000000" + "0700000000000000")]
  [TestCase("opt<i64>", "00")]
  [TestCase("opt<i64>", "010500000000000000")]
  [TestCase("union<i64|f64>", "000500000000000000")]
  [TestCase("union<i64|f64>", "01000000000000f03f")]
  [TestCase("union<i64|bytes|null>", "02")]
  [TestCase("i32", "ffffff7f")]
  [TestCase("i32", "00000080")]
  [TestCase("u32", "ffffffff")]
  [TestCase("i8", "80")]
  [TestCase("u16", "ffff")]
  [TestCase("f32", "0000c0ff")]
  public void EachImageType_RoundTripsThroughTheIdentity(string type, string image)
    => Assert.That(this.Calls(Php(Identity, "id", $"(x: {type} in) -> {type}"), image), Is.EqualTo(new[] { image }));

  /// <summary>Test design 9: a byte string of 1 MiB comes back identical.</summary>
  [Test]
  public void AByteStringOfOneMebibyte_RoundTrips() {
    var bytes = new byte[1 << 20];
    new Random(2490).NextBytes(bytes);
    var image = Convert.ToHexStringLower([.. BitConverter.GetBytes(bytes.Length), .. bytes]);
    Assert.That(this.Calls(Php(Identity, "id", "(x: bytes in) -> bytes"), image), Is.EqualTo(new[] { image }));
  }

  /// <summary>Test design 8: no, one and 10 000 input images give as many outcomes in order.</summary>
  [Test]
  public void TheNumberOfOutcomes_IsTheNumberOfImages() {
    var input = Php(Identity, "id", "(x: i64 in) -> i64");
    var images = Enumerable.Range(0, 10_000).Select(index => Convert.ToHexStringLower(BitConverter.GetBytes((long)index - 5_000))).ToArray();
    Assert.That(this.Calls(input), Is.Empty);
    Assert.That(this.Calls(input, images[0]), Is.EqualTo(new[] { images[0] }));
    Assert.That(this.Calls(input, images), Is.EqualTo(images));
  }

  /// <summary>Measurement: 10 000 random values per row of the declaration table through the identity, seed 2490, without a mismatch.</summary>
  [Test]
  public void RandomValuesOfEachRow_RoundTripWithoutAMismatch() {
    var random = new Random(2490);
    string Bytes(int length) { var bytes = new byte[length]; random.NextBytes(bytes); return Convert.ToHexStringLower(bytes); }
    string Int64() => Bytes(8);
    string Float64() { var value = BitConverter.Int64BitsToDouble(random.NextInt64()); return double.IsNaN(value) ? "000000000000f87f" : Convert.ToHexStringLower(BitConverter.GetBytes(value)); }
    string ByteString() { var length = random.Next(0, 16); return Convert.ToHexStringLower(BitConverter.GetBytes(length)) + Bytes(length); }
    string Sequence() { var count = random.Next(0, 4); return Convert.ToHexStringLower(BitConverter.GetBytes(count)) + string.Concat(Enumerable.Range(0, count).Select(_ => Int64())); }
    var rows = new (string Type, Func<string> Image)[] {
      ("i64", Int64), ("f64", Float64), ("bool", () => random.Next(2) == 0 ? "00" : "01"), ("bytes", ByteString), ("seq<i64>", Sequence),
      ("opt<i64>", () => random.Next(2) == 0 ? "00" : "01" + Int64()), ("union<i64|f64>", () => random.Next(2) == 0 ? "00" + Int64() : "01" + Float64())
    };
    foreach (var (type, image) in rows) {
      var images = Enumerable.Range(0, 10_000).Select(_ => image()).ToArray();
      Assert.That(this.Calls(Php(Identity, "id", $"(x: {type} in) -> {type}"), images), Is.EqualTo(images), type);
    }
  }

  /// <summary>Test design 4: a by-reference parameter is <c>inout</c>; an array passed by value and changed inside leaves nothing to report.</summary>
  [Test]
  public void ParameterModes_AreObservedAsDeclared() {
    Assert.That(this.Calls(FixtureInput("bytes.php", "inc", "(x: i64 inout) -> void"), "2900000000000000"), Is.EqualTo(new[] { "2a00000000000000" }));
    Assert.That(this.Calls(Php("function z(array $a): void { $a[0] = 9; }", "z", "(a: seq<i64> in) -> void"), "010000000100000000000000"), Is.EqualTo(new[] { "" }));
  }

  /// <summary>The overflow fixture: integer overflow comes back as the float alternative of the union.</summary>
  [Test]
  public void IntegerOverflow_IsTheFloatAlternative()
    => Assert.That(this.Calls(FixtureInput("overflow.php", "g", "(a: i64 in) -> union<i64|f64>"), "ffffffffffffff7f", "0100000000000000"),
      Is.EqualTo(new[] { "01000000000000e043", "000200000000000000" }));

  /// <summary>Test design 11 and the throwable table: each row, thrown by PHP itself, is its trap class with the class name.</summary>
  [TestCase("return intdiv(1, 0);", "!divide-by-zero DivisionByZeroError")]
  [TestCase("return 1 % 0;", "!divide-by-zero DivisionByZeroError")]
  [TestCase("return intdiv(PHP_INT_MIN, -1);", "!overflow ArithmeticError")]
  [TestCase("return 1 << -1;", "!invalid-shift ArithmeticError")]
  [TestCase("return [1][5];", "!bounds ErrorException")]
  [TestCase("return ord('ab'[5]);", "!bounds ErrorException")]
  [TestCase("$o = null; return $o->m();", "!null Error")]
  [TestCase("$o = null; return $o->p;", "!null ErrorException")]
  [TestCase("return strlen([]);", "!invalid-argument TypeError")]
  [TestCase("return str_repeat('x', -1);", "!invalid-argument ValueError")]
  [TestCase("return strlen();", "!invalid-argument ArgumentCountError")]
  [TestCase("return match (5) { 1 => 1 };", "!unreachable UnhandledMatchError")]
  [TestCase("return fopen('/polypiler/missing', 'r') ? 1 : 0;", "!other:ErrorException ErrorException")]
  [TestCase("throw new \\LogicException('no');", "!other:LogicException LogicException")]
  [TestCase("throw new \\App\\Failure();", "!other:App\\Failure App\\Failure")]
  [TestCase("assert(false); return 1;", "!other:AssertionError AssertionError")]
  public void EachRowOfTheThrowableTable_IsClassified(string body, string line) {
    var source = "namespace App { class Failure extends \\Exception {} }\nnamespace { function t(): int { " + body + " } }";
    Assert.That(this.Calls(Input("t.php", "<?php\n" + source + "\n", "t", "() -> i64"), ""), Is.EqualTo(new[] { line }));
  }

  /// <summary>Test design 12: a result that does not fit its image type is <c>result-type</c> with its PHP type, not coerced.</summary>
  [TestCase("function g(): float { return 1.5; }", "() -> i64", "!result-type float")]
  [TestCase("function g(): int { return 256; }", "() -> u8", "!result-type int")]
  [TestCase("function g(): int { return 1; }", "() -> bool", "!result-type int")]
  [TestCase("function g(): array { return ['a' => 1]; }", "() -> seq<i64>", "!result-type array")]
  [TestCase("function g(): string { return \"\\xff\"; }", "() -> utf8", "!result-type string")]
  [TestCase("function g(): float { return 0.1; }", "() -> f32", "!result-type float")]
  [TestCase("function g(): string { return 'x'; }", "() -> union<i64|f64>", "!result-type string")]
  [TestCase("function g(): ?int { return null; }", "() -> union<i64|f64>", "!result-type null")]
  public void AResultOfAnotherType_IsAResultTypeTrap(string source, string signature, string line)
    => Assert.That(this.Calls(Php(source, "g", signature), ""), Is.EqualTo(new[] { line }));

  /// <summary>Exports in a namespace and static methods are called as written.</summary>
  [TestCase("namespace Ns; function f(int $a): int { return $a + 1; }", "Ns\\f")]
  [TestCase("namespace Ns; function f(int $a): int { return $a + 1; }", "\\Ns\\f")]
  [TestCase("namespace Ns\\Sub; final class C { public static function f(int $a): int { return $a + 1; } }", "Ns\\Sub\\C::f")]
  public void NamespacedFunctionsAndStaticMethods_AreCalled(string source, string export)
    => Assert.That(this.Calls(Php(source, export, "(a: i64 in) -> i64"), "0100000000000000"), Is.EqualTo(new[] { "0200000000000000" }));

  /// <summary>Test design 13: a syntax error fails the check with PLY0030 and PLY2491, and nothing runs.</summary>
  [Test]
  public void ASyntaxError_IsPLY0030AndPLY2491() {
    var built = Runner(this._workspace!.FullName).Compile(FixtureInput("syntax-error.php", "f", "() -> i64"));

    Assert.That((built.Outcome, Codes(built.Diagnostics)), Is.EqualTo((RunOutcome.BuildFailed, new[] { "PLY0030", "PLY2491" })));
    Assert.That(built.Diagnostics[1].Message, Does.StartWith("PHP syntax check failed: syntax error").And.EndWith(" in syntax-error.php:1"));
  }

  /// <summary>A deprecation at compile time fails the check too: every PHP frontend profile treats warnings as errors.</summary>
  [Test]
  public void ACompileTimeDeprecation_IsPLY2491() {
    var built = Runner(this._workspace!.FullName).Compile(Php("function f(?int $a = null, int $b): int { return $b; }", "f", "() -> i64"));

    Assert.That((built.Outcome, Codes(built.Diagnostics)), Is.EqualTo((RunOutcome.BuildFailed, new[] { "PLY0030", "PLY2491" })));
    Assert.That(built.Diagnostics[1].Message, Does.Contain("Deprecated").Or.Contain("Optional parameter"));
  }

  /// <summary>Test design 14: a fatal error while the file loads is PLY2492 with standard error.</summary>
  [Test]
  public void AFatalErrorAtLoad_IsPLY2492() {
    var error = this.Failure(Php("nope();\nfunction f(): int { return 1; }", "f", "() -> i64"), null, "");

    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { "PLY2492" }));
    Assert.That(error.Diagnostics[0].Message, Does.StartWith("php exited with 255: ").And.Contain("Call to undefined function nope()"));
  }

  /// <summary>Test designs 15 and 18: an unknown export, a signature that contradicts the declarations, and output from the call are PLY2495.</summary>
  [TestCase("function f(int $a): int { return $a; }", "nope", "(a: i64 in) -> i64", "0100000000000000", "not a defined function")]
  [TestCase("final class C { public function f(int $a): int { return $a; } }", "C::f", "(a: i64 in) -> i64", "0100000000000000", "not a defined function or static method")]
  [TestCase("function f(int $a, int $b): int { return $a; }", "f", "(a: i64 in) -> i64", "0100000000000000", "the stated signature has 1 parameter(s), the function 2")]
  [TestCase("function f(int &$a): int { return $a; }", "f", "(a: i64 in) -> i64", "0100000000000000", "parameter 'a' is in in the stated signature but by reference")]
  [TestCase("function f(int $a): void { }", "f", "(a: i64 inout) -> void", "0100000000000000", "parameter 'a' is inout in the stated signature but by value")]
  [TestCase("function f(int $a): int { echo $a; return $a; }", "f", "(a: i64 in) -> i64", "0100000000000000", "the function under test wrote to standard output")]
  public void AMalformedCall_IsPLY2495(string source, string export, string signature, string image, string text) {
    var error = this.Failure(Php(source, export, signature), null, image);

    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { "PLY2495" }));
    Assert.That(error.Diagnostics[0].Message, Does.StartWith($"'{export}': ").And.Contain(text));
  }

  /// <summary>Output while a file loads is PLY2495 too.</summary>
  [Test]
  public void OutputWhileLoading_IsPLY2495()
    => Assert.That(this.Failure(Input("f.php", "hello\n<?php function f(): int { return 1; }\n", "f", "() -> i64"), null, "").Diagnostics[0].Message, Does.Contain("wrote to standard output while it loaded"));

  /// <summary>Test design 15: a truncated input image is refused before php runs.</summary>
  [Test]
  public void ATruncatedInputImage_IsRefused()
    => Assert.That(this.Failure(FixtureInput("mod.php", "f", "(a: i64 in, b: i64 in) -> i64"), null, "f9ff").Diagnostics.Single().Message, Does.Contain("truncated"));

  /// <summary>A signature with a type that has no PHP value is refused before php runs.</summary>
  [Test]
  public void ATypeWithoutAPhpValue_IsPLY2495()
    => Assert.That(this.Failure(FixtureInput("mod.php", "f", "(a: u64 in, b: i64 in) -> i64"), null, "01000000000000000100000000000000").Diagnostics.Single().Message,
      Does.Contain("has the type u64, which has no PHP value"));

  /// <summary>Test design 20: a build whose integers are 4 bytes wide is PLY2496.</summary>
  [Test]
  public void FourByteIntegers_ArePLY2496() {
    var input = FixtureInput("mod.php", "f", "(a: i64 in, b: i64 in) -> i64");
    var built = Runner(this._workspace!.FullName).Compile(input);
    var runner = new PhpRunner(CrossRunner(), this._workspace.FullName, null, null, Extensions) { IntegerSize = 4 };
    var error = Assert.Throws<LanguageRunnerException>(() => runner.ExecuteFunction(built.Directory, "f", input.Signature, [Convert.FromHexString("01000000000000000100000000000000")]))!;

    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { "PLY2496" }));
    Assert.That(error.Diagnostics[0].Message, Is.EqualTo("the php build has 4-byte integers; 8 are required"));
  }

  /// <summary>Reflection derives a signature from the declarations, and refuses an array whose element type PHP does not declare (PLY0064).</summary>
  [Test]
  public void Reflect_DerivesTheSignature_OrRefusesAnArray() {
    var runner = Runner(this._workspace!.FullName);
    var built = runner.Compile(Input("f.php", "<?php\nnamespace Ns;\nfunction f(int $a, ?float $b, int|string|null $c, bool &$d): int|float { return 1; }\nfunction v(string $s): void {}\nfunction z(array $a): int { return 0; }\n", "Ns\\f", "() -> i64"));

    Assert.That(runner.Reflect(built.Directory, "Ns\\f").ToString(), Is.EqualTo("(a: i64 in, b: opt<f64> in, c: union<i64|bytes|null> in, d: bool inout) -> union<i64|f64>"));
    Assert.That(runner.Reflect(built.Directory, "Ns\\v").ToString(), Is.EqualTo("(s: bytes in) -> void"));
    var error = Assert.Throws<LanguageRunnerException>(() => runner.Reflect(built.Directory, "Ns\\z"))!;
    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { "PLY0064" }));
    Assert.That(Codes(Assert.Throws<LanguageRunnerException>(() => runner.Reflect(built.Directory, "Ns\\nope"))!.Diagnostics), Is.EqualTo(new[] { "PLY2495" }));
  }

  /// <summary>Test design 10: the time limit ends a function that never returns, and no outcome is returned; one that finishes inside it gives its result.</summary>
  [Test]
  public void AFunctionThatNeverReturns_HitsTheTimeLimit() {
    Assert.That(Codes(this.Failure(FixtureInput("spin.php", "s", "() -> i64"), RunnerTesting.Limits(wallTime: TimeSpan.FromSeconds(2)), "").Diagnostics), Does.Contain("PLY0031"));
    Assert.That(this.Calls(Php("function q(): int { usleep(100000); return 1; }", "q", "() -> i64"), ""), Is.EqualTo(new[] { "0100000000000000" }));
  }

  /// <summary>Test design 17: a function that takes too much memory hits the sandbox's limit.</summary>
  [Test]
  public void AFunctionThatTakesTooMuchMemory_HitsTheMemoryLimit()
    => Assert.That(Codes(this.Failure(Php("function m(): int { return strlen(str_repeat('x', 2 << 30)); }", "m", "() -> i64"), RunnerTesting.Limits(memoryBytes: 256L << 20), "").Diagnostics),
      Has.Some.Matches<string>(code => code is "PLY0032" or "PLY2492"));

  /// <summary>Test design 16: without php the run is refused with the probe's diagnostic.</summary>
  [Test]
  public void AMissingPhp_IsPLY0021() {
    var toolchains = new MissingToolchain(RunnerTesting.Toolchains, PhpRunner.Toolchain);
    var built = Runner(this._workspace!.FullName, null, toolchains).Compile(FixtureInput("mod.php", "f", "(a: i64 in, b: i64 in) -> i64"));

    Assert.That(built.Outcome, Is.EqualTo(RunOutcome.Refused));
    Assert.That(Codes(built.Diagnostics), Is.EqualTo(new[] { "PLY0021" }));
  }

  /// <summary>A helper runs on the pinned php with the fixed configuration and reads standard input.</summary>
  [Test]
  public void RunHelper_RunsTheScriptWithTheFixedConfiguration() {
    var helper = Path.Combine(this._workspace!.FullName, "helper.php");
    File.WriteAllText(helper, "<?php echo ini_get('precision'), ' ', $argv[1], ' ', stream_get_contents(STDIN);\n");
    var result = Runner(this._workspace.FullName).RunHelper(helper, ["arg"], "in"u8.ToArray());

    Assert.That((result.ExitCode, Encoding.UTF8.GetString(result.Stdout.Span)), Is.EqualTo((0, "17 arg in")));
  }

  /// <summary>Execute runs the first file of a checked program with its arguments.</summary>
  [Test]
  public void Execute_RunsTheProgram() {
    var runner = Runner(this._workspace!.FullName);
    var built = runner.Compile(Input("main.php", "<?php echo $argv[1] * 2;\n", "f", "() -> i64"));
    var result = runner.Execute(built, ["21"]);

    Assert.That((result.ExitCode, Encoding.UTF8.GetString(result.Stdout.Span)), Is.EqualTo((0, "42")));
  }

  /// <summary>Test design 2 and the PHPUnit scenario: the sample package has one passed and one failed test, and PLY2498 says so.</summary>
  [Test, RequiresToolchain(PhpRunner.ComposerToolchain), RequiresToolchain(PhpRunner.PhpUnit)]
  public void TheSamplePackage_HasOnePassedAndOneFailedTest() {
    var report = Runner(this._workspace!.FullName).RunTests(Path.Combine(Fixtures, "sample-package"));

    Assert.That((report.Total, report.Passed, report.Failed), Is.EqualTo((2, 1, 1)));
    Assert.That(report.Failures.Single().Name, Is.EqualTo("testWrong"));
    Assert.That(PhpRunner.Explain(report).Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Is.EqualTo(new[] { ("PLY2498", "phpunit: 1 of 2 tests failed") }));
  }

  /// <summary>Test design 2: with the failing test removed the suite passes.</summary>
  [Test, RequiresToolchain(PhpRunner.ComposerToolchain), RequiresToolchain(PhpRunner.PhpUnit)]
  public void ThePassingPackage_HasOnePassedTest() {
    var package = this.CopyOfSamplePackage();
    var test = Path.Combine(package, "tests", "CalcTest.php");
    File.WriteAllText(test, File.ReadAllText(test).Replace("self::assertSame(6, Calc::add(2, 3));", "self::assertSame(5, Calc::add(2, 3));", StringComparison.Ordinal));
    File.WriteAllText(test, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(test), @"\n  public function testWrong\(\): void \{[^}]*\}\n", ""));
    var report = Runner(this._workspace!.FullName).RunTests(package);

    Assert.That((report.Total, report.Passed, report.Failed), Is.EqualTo((1, 1, 0)));
    Assert.That(PhpRunner.Explain(report), Is.Empty);
  }

  /// <summary>Test design 19: a package without composer.lock, or with a package the cache does not hold, is PLY0030 and PLY2497.</summary>
  [Test]
  public void APackageComposerCannotInstall_IsPLY0030AndPLY2497() {
    var package = this.CopyOfSamplePackage();
    File.Delete(Path.Combine(package, "composer.lock"));
    var missing = Assert.Throws<LanguageRunnerException>(() => Runner(this._workspace!.FullName, artifacts: this._workspace.FullName).RunTests(package))!;
    Assert.That(Codes(missing.Diagnostics), Is.EqualTo(new[] { "PLY0030", "PLY2497" }));
    Assert.That(missing.Diagnostics[1].Message, Does.StartWith("composer: ").And.EndWith("has no composer.lock"));
  }

  [Test, RequiresToolchain(PhpRunner.ComposerToolchain)]
  public void APackageTheCacheDoesNotHold_IsPLY0030AndPLY2497() {
    var empty = Directory.CreateDirectory(Path.Combine(this._workspace!.FullName, "empty-cache")).FullName;
    var absent = Assert.Throws<LanguageRunnerException>(() => Runner(this._workspace.FullName, artifacts: empty).RunTests(Path.Combine(Fixtures, "sample-package")))!;
    Assert.That(Codes(absent.Diagnostics), Is.EqualTo(new[] { "PLY0030", "PLY2497" }));
  }

  private string CopyOfSamplePackage() {
    var source = Path.Combine(Fixtures, "sample-package");
    var target = Path.Combine(this._workspace!.FullName, "package");
    foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Where(file => !Path.GetRelativePath(source, file).StartsWith("vendor", StringComparison.Ordinal))) {
      var destination = Path.Combine(target, Path.GetRelativePath(source, file));
      _ = Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
      File.Copy(file, destination);
    }

    return target;
  }

  /// <summary>Resolves every toolchain as the inner resolver does, but one as absent.</summary>
  private sealed class MissingToolchain(IToolchainResolver inner, string missing) : IToolchainResolver {

    public ToolchainResolution Resolve(string toolchain) => toolchain == missing
      ? ToolchainResolution.Failed(new("PLY0021", Polypiler.Core.DiagnosticSeverity.Error, $"toolchain '{toolchain}' is not installed"))
      : inner.Resolve(toolchain);

  }

}
