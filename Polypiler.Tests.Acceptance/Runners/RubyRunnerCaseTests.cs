using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Verification.Running.Support;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.Runners;

/// <summary>
/// The Ruby runner against the locked <c>ruby</c> (#733), along the test design of the work order: the
/// fixtures of <c>tests/fixtures/runner-ruby</c> are checked and run as written and reproduce the images
/// their vector files state by hand; every image type the runner carries round-trips at its limits,
/// results are checked by class, and every failure is reported with its code.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("pyperl")]
[RequiresToolchain(RubyRunner.Toolchain)]
public sealed class RubyRunnerCaseTests {

  internal static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "runner-ruby");

  private DirectoryInfo? _workspace;

  [SetUp]
  public void CreateWorkspace() => this._workspace = Directory.CreateTempSubdirectory("polypiler-ruby-");

  [TearDown]
  public void DeleteWorkspace() => this._workspace?.Delete(true);

  /// <summary>The sandbox of this host, vouched for as isolating: the fixtures are this repository's own.</summary>
  private sealed class FixtureSandbox(ISandbox inner) : ISandbox {

    public IsolationLevel Isolation => IsolationLevel.Isolated;

    public IReadOnlyList<string> CommandLine(SandboxCommand command) => inner.CommandLine(command);

    public IProcessTreeMonitor Watch(Process process, RunLimits limits) => inner.Watch(process, limits);

  }

  internal static RubyRunner Runner(string workspace, RunLimits? driverLimits = null, IToolchainResolver? toolchains = null)
    => new(new CrossLanguageRunner(new FixtureSandbox(RunnerTesting.Host), toolchains ?? RunnerTesting.Toolchains), workspace, null, driverLimits);

  internal static RunnerInput Input(string name, string source, string export, string signature)
    => new(new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [name] = Encoding.UTF8.GetBytes(source) }, export, NodeRunnerCaseTests.Signature(signature), "ruby/3.4", TrustLevel.Trusted);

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

  private const string Identity = "def id(x) = x\n";

  /// <summary>Test design 1 and 16: the vector file of <c>add.rb</c> passes, and a recording of it is byte-stable and passes again.</summary>
  [Test]
  public void TheAddFixture_ReproducesItsVectors_AndRecordsThemStably() {
    var vectors = VectorFile.Load(Path.Combine(Fixtures, "add.vectors.json"));
    var input = FixtureInput("add.rb", vectors.Export!, "(a: i32 in, b: i32 in) -> i32");
    var runner = Runner(this._workspace!.FullName);
    var report = runner.RunVectors(input, vectors);

    Assert.That((report.Total, report.Passed), Is.EqualTo((2, 2)));
    Assert.That(report.Outcomes[0].ActualHex, Is.EqualTo("05000000"));

    var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "add.vectors.json")))!;
    foreach (var vector in json["vectors"]!.AsArray())
      _ = vector!.AsObject().Remove("expected");
    var blank = VectorFile.Parse(json.ToJsonString(), "add.vectors.json");
    var first = runner.Record(input, blank);
    var second = runner.Record(input, blank);
    Assert.That(first.Provenance.GeneratedBy, Is.EqualTo("ruby"));
    Assert.That(second.Vectors.Select(vector => Convert.ToHexStringLower(vector.Expected!)), Is.EqualTo(first.Vectors.Select(vector => Convert.ToHexStringLower(vector.Expected!))));
    Assert.That(runner.RunVectors(input, first).Verified, Is.True);
  }

  /// <summary>Test design 2: one line per input image in order; the trap does not stop the calls after it.</summary>
  [Test]
  public void ExecuteFunction_PrintsOneLinePerImageInOrder_AndATrapDoesNotStopTheRest()
    => Assert.That(this.Calls(FixtureInput("div.rb", "T.div", "(a: i32 in, b: i32 in) -> i32"), "0700000002000000", "0100000000000000", "f9ffffff02000000"),
      Is.EqualTo(new[] { "03000000", "!divide-by-zero ZeroDivisionError", "fcffffff" }));

  /// <summary>Test design 3: the minitest package gives two passed tests and the one that fails by name.</summary>
  [Test, RequiresToolchain(RubyRunner.Minitest)]
  public void TheMinitestPackage_HasTwoPassedAndOneFailedTest() {
    var report = Runner(this._workspace!.FullName).RunTests(Path.Combine(Fixtures, "pkg"));

    Assert.That((report.Total, report.Passed, report.Failed), Is.EqualTo((3, 2, 1)));
    Assert.That(report.Failures.Single().Name, Is.EqualTo("TestAdd#test_wrong"));
    Assert.That(report.Failures.Single().Message, Does.Contain("Expected: 6"));
  }

  /// <summary>Test design 4 to 7: every image type the runner carries, at its limits, comes back unchanged.</summary>
  [TestCase("i8", "80")]
  [TestCase("i8", "ff")]
  [TestCase("i8", "00")]
  [TestCase("i8", "7f")]
  [TestCase("u8", "00")]
  [TestCase("u8", "ff")]
  [TestCase("i16", "0080")]
  [TestCase("i16", "ffff")]
  [TestCase("i16", "ff7f")]
  [TestCase("u16", "ffff")]
  [TestCase("i32", "00000080")]
  [TestCase("i32", "ffffffff")]
  [TestCase("i32", "ffffff7f")]
  [TestCase("u32", "ffffffff")]
  [TestCase("i64", "0000000000000080")]
  [TestCase("i64", "ffffffffffffffff")]
  [TestCase("i64", "ffffffffffffff7f")]
  [TestCase("u64", "0000000000000000")]
  [TestCase("u64", "ffffffffffffffff")]
  [TestCase("bigint", "00000000")]
  [TestCase("bigint", "010000007f")]
  [TestCase("bigint", "020000008000")]
  [TestCase("bigint", "0100000080")]
  [TestCase("bigint", "020000007fff")]
  [TestCase("bigint", "09000000000000000000000001")]
  [TestCase("bigint", "0d000000000000000000000000000000f0")]
  [TestCase("bool", "00")]
  [TestCase("bool", "01")]
  [TestCase("f64", "010000000000f87f")]
  [TestCase("f64", "0000000000000080")]
  [TestCase("f64", "000000000000f07f")]
  [TestCase("f64", "000000000000f0ff")]
  [TestCase("f64", "0100000000000000")]
  [TestCase("f32", "0000803f")]
  [TestCase("char16", "ffff")]
  [TestCase("bytes", "00000000")]
  [TestCase("bytes", "03000000ff0001")]
  [TestCase("utf8", "0700000067c3bc72c39f65")]
  [TestCase("seq<u8>", "00000000")]
  [TestCase("seq<u8>", "0100000007")]
  [TestCase("seq<bigint>", "02000000000000000100000001")]
  [TestCase("seq<f64>", "02000000000000000000f03f0000000000000080")]
  [TestCase("opt<i32>", "00")]
  [TestCase("opt<i32>", "0105000000")]
  [TestCase("record{q: i32, r: i32}", "0300000001000000")]
  [TestCase("tuple<i32, utf8>", "070000000100000061")]
  [TestCase("enum<u8>", "07")]
  public void EachImageType_RoundTrips(string type, string image)
    => Assert.That(this.Calls(Input("id.rb", Identity, "id", $"(x: {type} in) -> {type}"), image), Is.EqualTo(new[] { image }));

  /// <summary>Test design 6: the count bytes of a bigint result are the shortest two's complement.</summary>
  [TestCase("0", "00000000")]
  [TestCase("127", "010000007f")]
  [TestCase("128", "020000008000")]
  [TestCase("-128", "0100000080")]
  [TestCase("-129", "020000007fff")]
  [TestCase("2**64", "09000000000000000000000001")]
  [TestCase("-(2**100)", "0d000000000000000000000000000000f0")]
  public void ABigintResult_IsItsShortestImage(string expression, string image)
    => Assert.That(this.Calls(Input("big.rb", $"def big = {expression}\n", "big", "() -> bigint"), ""), Is.EqualTo(new[] { image }));

  /// <summary>Test design 8: an Array of 65 536 elements and 10 000 calls keep their order.</summary>
  [Test]
  public void LargeCollectionsAndManyCalls_KeepTheirOrder() {
    var elements = "00000100" + string.Concat(Enumerable.Range(0, 65536).Select(index => (index & 0xff).ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));
    Assert.That(this.Calls(Input("id.rb", Identity, "id", "(x: seq<u8> in) -> seq<u8>"), elements), Is.EqualTo(new[] { elements }));

    var images = Enumerable.Range(0, 10_000).Select(index => Convert.ToHexStringLower(BitConverter.GetBytes(index))).ToArray();
    Assert.That(this.Calls(Input("id.rb", Identity, "id", "(x: i32 in) -> i32"), images), Is.EqualTo(images));
    Assert.That(this.Calls(Input("id.rb", Identity, "id", "(x: i32 in) -> i32")), Is.Empty);
  }

  /// <summary>An Array argument declared <c>inout</c> is observed after the call.</summary>
  [Test]
  public void AnInoutArray_IsObservedAfterTheCall()
    => Assert.That(this.Calls(Input("inc.rb", "def inc(a) = a.map! { |x| (x + 1) & 0xff }\n", "inc", "(a: seq<u8> inout) -> void"), "02000000ff00"), Is.EqualTo(new[] { "020000000001" }));

  /// <summary>Test design 9: a syntax error and a warning each fail the check.</summary>
  [TestCase("broken.rb", null, "syntax")]
  [TestCase("unused.rb", "def f\n  x = 1\n  2\nend\n", "assigned but unused variable")]
  public void ASyntaxErrorOrAWarning_IsPLY0030AndPLY2591(string file, string? source, string text) {
    var input = source is null ? FixtureInput(file, "f", "() -> i32") : Input(file, source, "f", "() -> i32");
    var built = Runner(this._workspace!.FullName).Compile(input);

    Assert.That((built.Outcome, Codes(built.Diagnostics)), Is.EqualTo((RunOutcome.BuildFailed, new[] { "PLY0030", "PLY2591" })));
    Assert.That(built.Diagnostics[1].Message, Does.StartWith($"ruby rejected '{file}': ").And.Contain(text));
  }

  /// <summary>Test design 10: a result of another class or width is <c>result-type</c>, not coerced.</summary>
  [TestCase("def f = 3 / 2.0\n", "() -> i32", "!result-type Float")]
  [TestCase("def f = 2**32\n", "() -> u32", "!result-type Integer")]
  [TestCase("def f = 'é'\n", "() -> bytes", "!result-type String")]
  [TestCase("def f = 1\n", "() -> bool", "!result-type Integer")]
  [TestCase("def f = [1, 2]\n", "() -> tuple<i32, i32, i32>", "!result-type Array")]
  [TestCase("def f = 0.1\n", "() -> f32", "!result-type Float")]
  public void AResultOfAnotherClassOrWidth_IsAResultTypeTrap(string source, string signature, string line)
    => Assert.That(this.Calls(Input("f.rb", source, "f", signature), ""), Is.EqualTo(new[] { line }));

  /// <summary>Test design 11: a value where a trap was expected, and another trap class, are mismatches.</summary>
  [Test]
  public void AMissingOrWrongTrap_IsPLY0051AndPLY2594() {
    var vectors = VectorFile.Parse("""
      {"schema":1,"fixture":"runner-ruby/traps","provenance":{"kind":"published","source":"Ruby core reference","detail":"by hand","generatedBy":"hand"},
       "export":"f","signature":{"parameters":[{"name":"a","type":"i32"}],"result":"i32"},
       "vectors":[{"name":"value","input":{"hex":"05000000"},"expectedTrap":"divide-by-zero"},
                  {"name":"class","input":{"hex":"00000000"},"expectedTrap":"divide-by-zero"}]}
      """, "traps.vectors.json");
    var input = Input("f.rb", "def f(a) = a.zero? ? raise(ArgumentError) : a\n", "f", "(a: i32 in) -> i32");
    var report = Runner(this._workspace!.FullName).RunVectors(input, vectors);
    var diagnostics = RubyRunner.Explain(report, vectors);

    Assert.That(Codes(diagnostics), Is.EqualTo(new[] { "PLY0051", "PLY2594", "PLY0051", "PLY2594" }));
    Assert.That(diagnostics[1].Message, Is.EqualTo("call 0: expected !divide-by-zero, actual 5"));
    Assert.That(diagnostics[3].Message, Is.EqualTo("call 1: expected !divide-by-zero, actual !invalid-argument"));
  }

  /// <summary>Each row of the trap table, raised by the method, is its class with the exception's name.</summary>
  [TestCase("ZeroDivisionError", "divide-by-zero")]
  [TestCase("IndexError", "bounds")]
  [TestCase("KeyError", "bounds")]
  [TestCase("StopIteration", "bounds")]
  [TestCase("RangeError", "overflow")]
  [TestCase("FloatDomainError", "overflow")]
  [TestCase("ArgumentError", "invalid-argument")]
  [TestCase("TypeError", "invalid-argument")]
  [TestCase("NotImplementedError", "unreachable")]
  [TestCase("FrozenError", "other:FrozenError")]
  public void EachRowOfTheTrapTable_IsRaisedAndClassified(string exception, string trap)
    => Assert.That(this.Calls(Input("t.rb", $"def f = raise({exception})\n", "f", "() -> i32"), ""), Is.EqualTo(new[] { $"!{trap} {exception}" }));

  /// <summary>NoMethodError on nil is no row of the table.</summary>
  [Test]
  public void NoMethodErrorOnNil_IsOther()
    => Assert.That(this.Calls(Input("t.rb", "def f = nil.length\n", "f", "() -> i32"), ""), Is.EqualTo(new[] { "!other:NoMethodError NoMethodError" }));

  /// <summary>Test design 12: a process that ends outside a call is PLY2592 with its exit code.</summary>
  [Test]
  public void AnExitOutsideACall_IsPLY2592WithItsCode() {
    var error = this.Failure(Input("t.rb", "def f = exit!(3)\n", "f", "() -> i32"), null, "");

    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { "PLY2592" }));
    Assert.That(error.Diagnostics[0].Message, Does.StartWith("ruby driver exited with code 3"));
  }

  /// <summary>Test design 13: the limits end the driver, and no outcome is returned.</summary>
  [Test]
  public void AMethodThatNeverReturns_HitsTheTimeLimit()
    => Assert.That(Codes(this.Failure(FixtureInput("spin.rb", "T.spin", "(n: i32 in) -> i32"), RunnerTesting.Limits(wallTime: TimeSpan.FromSeconds(5)), "01000000").Diagnostics), Does.Contain("PLY0031"));

  [Test]
  public void AMethodThatTakesTooMuchMemory_HitsTheMemoryLimit()
    => Assert.That(Codes(this.Failure(Input("t.rb", "def f = ('x' * (2 << 30)).length\n", "f", "() -> i64"), RunnerTesting.Limits(memoryBytes: 256L << 20), "").Diagnostics),
      Has.Some.Matches<string>(code => code is "PLY0032" or "PLY2592"));

  [Test]
  public void AMethodThatWritesWithoutEnd_HitsTheOutputLimit()
    => Assert.That(Codes(this.Failure(Input("t.rb", "def f = loop { STDOUT.write('x' * 65536) }\n", "f", "() -> i32"), RunnerTesting.Limits(outputBytes: 1 << 20), "").Diagnostics), Does.Contain("PLY0033"));

  /// <summary>Test design 14: without ruby the run is refused with the probe's diagnostic.</summary>
  [Test]
  public void AMissingRuby_IsPLY0021() {
    var toolchains = new MissingToolchain(RunnerTesting.Toolchains, RubyRunner.Toolchain);
    var built = Runner(this._workspace!.FullName, null, toolchains).Compile(FixtureInput("add.rb", "T.add", "(a: i32 in, b: i32 in) -> i32"));

    Assert.That(built.Outcome, Is.EqualTo(RunOutcome.Refused));
    Assert.That(Codes(built.Diagnostics), Is.EqualTo(new[] { "PLY0021" }));
  }

  /// <summary>Test design 15: a short image, output from the method and an unknown export are PLY2595.</summary>
  [TestCase("def f(a) = a\n", "f", "(a: i32 in) -> i32", "0500", "is truncated")]
  [TestCase("def f(a) = puts(a)\n", "f", "(a: i32 in) -> void", "05000000", "wrote to standard output")]
  [TestCase("def f(a) = a\n", "g", "(a: i32 in) -> i32", "05000000", "is not a defined method")]
  [TestCase("module M; end\n", "M.g", "(a: i32 in) -> i32", "05000000", "is not a defined method")]
  [TestCase("def f(a) = a\n", "N.f", "(a: i32 in) -> i32", "05000000", "is not a defined method")]
  public void AMalformedCall_IsPLY2595(string source, string export, string signature, string image, string text) {
    var error = this.Failure(Input("f.rb", source, export, signature), null, image);

    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { "PLY2595" }));
    Assert.That(error.Diagnostics[0].Message, Does.Contain(text));
  }

  /// <summary>Resolves every toolchain as the inner resolver does, but one as absent.</summary>
  private sealed class MissingToolchain(IToolchainResolver inner, string missing) : IToolchainResolver {

    public ToolchainResolution Resolve(string toolchain) => toolchain == missing
      ? ToolchainResolution.Failed(new("PLY0021", Polypiler.Core.DiagnosticSeverity.Error, $"toolchain '{toolchain}' is not installed"))
      : inner.Resolve(toolchain);

  }

}
