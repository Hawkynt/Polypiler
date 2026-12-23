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
using Polypiler.Tests.Acceptance.Infra.Ci;
using Polypiler.Tests.Verification.Running.Support;

namespace Polypiler.Tests.Acceptance.Runners;

/// <summary>
/// The PowerBASIC runner against the pinned PB-Compiler and DOSBox-X (#248): the fixtures of
/// <c>tests/fixtures/powerbasic/runner</c> are compiled by <c>pbc</c>, run in the emulator and reproduce
/// the images their vector files state by hand; every row of the type table round-trips, PB-Compiler's
/// golden programs reproduce their golden output, and every failure is reported with its code.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("basic")]
[RequiresToolchain(PowerBasicRunner.Compiler), RequiresToolchain(PowerBasicRunner.Emulator)]
public sealed class PowerBasicRunnerCaseTests {

  internal static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "powerbasic", "runner");

  private DirectoryInfo? _workspace;

  [SetUp]
  public void CreateWorkspace() => this._workspace = Directory.CreateTempSubdirectory("polypiler-pb-");

  [TearDown]
  public void DeleteWorkspace() => this._workspace?.Delete(true);

  /// <summary>The sandbox of this host, vouched for as isolating: the fixtures are this repository's own.</summary>
  private sealed class FixtureSandbox(ISandbox inner) : ISandbox {

    public IsolationLevel Isolation => IsolationLevel.Isolated;

    public IReadOnlyList<string> CommandLine(SandboxCommand command) => inner.CommandLine(command);

    public IProcessTreeMonitor Watch(Process process, RunLimits limits) => inner.Watch(process, limits);

  }

  internal static PowerBasicRunner Runner(string workspace, RunLimits? driverLimits = null, IToolchainResolver? toolchains = null)
    => new(new CrossLanguageRunner(new FixtureSandbox(RunnerTesting.Host), toolchains ?? RunnerTesting.Toolchains), workspace, null, driverLimits);

  internal static Dictionary<string, ReadOnlyMemory<byte>> Files(params (string Name, string Text)[] files)
    => files.ToDictionary(file => file.Name, file => (ReadOnlyMemory<byte>)Encoding.Latin1.GetBytes(file.Text), StringComparer.Ordinal);

  internal static RunnerInput FixtureInput(string file, string export, CallSignature signature, string profile = "powerbasic/pb35")
    => new(Files((file, File.ReadAllText(Path.Combine(Fixtures, file), Encoding.Latin1))), export, signature, profile, TrustLevel.Trusted);

  private static RunnerInput FixtureInput(string file, string export, string signature, string profile = "powerbasic/pb35")
    => FixtureInput(file, export, NodeRunnerCaseTests.Signature(signature), profile);

  private CompileResult Build(RunnerInput input, RunLimits? limits = null) {
    var built = Runner(this._workspace!.FullName, limits).Compile(input);
    Assert.That(built.Outcome, Is.EqualTo(RunOutcome.Completed), string.Join("\n", built.Diagnostics.Select(diagnostic => $"{diagnostic}: {diagnostic.Cause}")));
    return built;
  }

  private IReadOnlyList<string> Calls(RunnerInput input, params string[] images) => this.Calls(input, images.Select(Convert.FromHexString).ToArray());

  private IReadOnlyList<string> Calls(RunnerInput input, IReadOnlyList<byte[]> images) {
    var built = this.Build(input);
    return [.. Runner(this._workspace!.FullName).ExecuteFunction(built.Directory, input.Export, input.Signature, images).Select(NodeRunnerCaseTests.Outcome)];
  }

  private LanguageRunnerException Failure(RunnerInput input, RunLimits? limits, params string[] images) {
    var built = this.Build(input, limits);
    return Assert.Throws<LanguageRunnerException>(() => Runner(this._workspace!.FullName, limits).ExecuteFunction(built.Directory, input.Export, input.Signature, [.. images.Select(Convert.FromHexString)]))!;
  }

  private static string[] Codes(IEnumerable<Polypiler.Core.Diagnostic> diagnostics) => [.. diagnostics.Select(diagnostic => diagnostic.Code)];

  private const string Int16Pair = "(a: i16 in, b: i16 in) -> i16";

  /// <summary>Test design 1 and 10: one call per image, in order; 32767 + 1 wraps without overflow checks.</summary>
  [Test]
  public void ExecuteFunction_ReturnsOneOutcomePerImageInOrder()
    => Assert.That(this.Calls(FixtureInput("ADD16.BAS", "Add16", Int16Pair), "02000300", "ff7f0100", "f9ff0700"), Is.EqualTo(new[] { "0500", "0080", "0000" }));

  [TestCase("ADD16.BAS", "ADD16.vectors.json")]
  [TestCase("DIV16.BAS", "DIV16.vectors.json")]
  [TestCase("ADLER.BAS", "ADLER.vectors.json")]
  [TestCase("EXT3.BAS", "EXT3.vectors.json")]
  public void AFixture_ReproducesItsVectors(string file, string vectorFile) {
    var vectors = VectorFile.Load(Path.Combine(Fixtures, vectorFile));
    var report = Runner(this._workspace!.FullName).RunVectors(FixtureInput(file, vectors.Export!, vectors.Signature!), vectors);

    Assert.That((report.Total, report.Passed), Is.EqualTo((vectors.Vectors.Count, vectors.Vectors.Count)));
  }

  /// <summary>Test design 2 and the measurement of the golden programs: PB-Compiler's own programs reproduce their golden output.</summary>
  [TestCase("ARITH")]
  [TestCase("UNSIGN")]
  public void AGoldenProgram_ReproducesItsGoldenOutput(string name) {
    var input = new RunnerInput(Files(($"{name}.BAS", Encoding.Latin1.GetString(BasicUpstream.Read($"tests/{name}.BAS")))), "main", new([], null), "powerbasic/pb35", TrustLevel.Trusted);
    var runner = Runner(this._workspace!.FullName);
    var run = runner.Execute(this.Build(input), []);
    var output = Encoding.Latin1.GetString(run.Stdout.Span);

    Assert.That((run.Outcome, run.ExitCode), Is.EqualTo((RunOutcome.Completed, 0)));
    Assert.That(BasicUpstream.Differences(output, Encoding.Latin1.GetString(BasicUpstream.Read($"tests/{name}.expected"))), Is.Empty);
    if (name == "ARITH")
      Assert.That(BasicUpstream.Lines(output)[4], Is.EqualTo(" 1 "));
  }

  /// <summary>Test design 3 and 20: a test program with PB-Compiler's <c>tests/TESTLIB.BI</c>, passing, failing, and ending before its <c>[RESULT]</c>.</summary>
  [Test]
  public void RunTests_ReadsTheTestLibraryLog() {
    var report = this.Tests("CALL Test_BeginSuite(\"ONE\")\nCALL Test_Case(\"sum\")\nCALL Assert_IsTrue(1 + 1 = 2, \"one and one\")\nCALL Test_EndSuite(\"ONE\")\n");
    Assert.That((report.Total, report.Passed, report.Failed), Is.EqualTo((1, 1, 0)));

    var failing = this.Tests("CALL Test_BeginSuite(\"ONE\")\nCALL Test_Case(\"sum\")\nCALL Assert_IsTrue(1 + 1 = 3, \"one and one\")\nCALL Test_EndSuite(\"ONE\")\n");
    Assert.That((failing.Total, failing.Failed, failing.Failures.Single().Name, failing.Failures.Single().Message), Is.EqualTo((1, 1, "sum", "one and one")));

    var crash = Assert.Throws<LanguageRunnerException>(() => this.Tests("CALL Test_BeginSuite(\"ONE\")\nCALL Test_Case(\"sum\")\nCALL Assert_IsTrue(1 + 1 = 2, \"one and one\")\nSYSTEM\n"))!;
    Assert.That(Codes(crash.Diagnostics), Is.EqualTo(new[] { "PLY1292" }));
  }

  private TestReport Tests(string main) {
    var project = Path.Combine(this._workspace!.FullName, "project-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(project);
    File.WriteAllBytes(Path.Combine(project, "TESTLIB.BI"), BasicUpstream.Read("tests/TESTLIB.BI"));
    File.WriteAllText(Path.Combine(project, PowerBasicRunner.TestProgram), "$INCLUDE \"TESTLIB.BI\"\n" + main, Encoding.Latin1);
    return Runner(this._workspace.FullName).RunTests(project);
  }

  /// <summary>Test design 4: recording fills the expectations, attributed to PB-Compiler.</summary>
  [Test]
  public void Record_FillsTheExpectationsFromTheRun() {
    var vectors = VectorFile.Load(Path.Combine(Fixtures, "ADD16.vectors.json"));
    var bare = VectorFile.Parse(File.ReadAllText(Path.Combine(Fixtures, "ADD16.vectors.json")).Replace(", \"expected\": { \"hex\": \"0500\" }", "", StringComparison.Ordinal).Replace(", \"expected\": { \"hex\": \"0000\" }", "", StringComparison.Ordinal), "bare.vectors.json");
    var recorded = Runner(this._workspace!.FullName).Record(FixtureInput("ADD16.BAS", "Add16", vectors.Signature!), bare);

    Assert.That((recorded.Provenance.GeneratedBy, recorded.Vectors.Select(vector => Convert.ToHexStringLower(vector.Expected!))), Is.EqualTo(("pb-compiler", new[] { "0500", "0000" })));
  }

  /// <summary>Test design 5, 9, 12 and 13: each row of the type table through its identity function.</summary>
  [TestCase("IdByte", "(v: u8 in) -> u8", "a5")]
  [TestCase("IdWord", "(v: u16 in) -> u16", "ffff")]
  [TestCase("IdInt", "(v: i16 in) -> i16", "0080")]
  [TestCase("IdDword", "(v: u32 in) -> u32", "ffffffff")]
  [TestCase("IdLong", "(v: i32 in) -> i32", "00000080")]
  [TestCase("IdQuad", "(v: i64 in) -> i64", "ffffffffffffff7f")]
  [TestCase("IdSingle", "(v: f32 in) -> f32", "0000c03f")]
  [TestCase("IdDouble", "(v: f64 in) -> f64", "0000000000000080")]
  [TestCase("IdExt", "(v: record{significand:u64,signexp:u16} in) -> record{significand:u64,signexp:u16}", "abaaaaaaaaaaaaaafd3f")]
  [TestCase("IdStr", "(s: bytes in) -> bytes", "0300000000ff41")]
  [TestCase("IdStr", "(s: bytes in) -> bytes", "00000000")]
  [TestCase("IdArr", "(v: seq<i16> inout) -> void", "0300000001000080ffff")]
  [TestCase("IdArr", "(v: seq<i16> inout) -> void", "00000000")]
  public void ATypeRow_RoundTripsThroughItsIdentity(string export, string signature, string image)
    => Assert.That(this.Calls(FixtureInput("IDENT.BAS", export, signature), image), Is.EqualTo(new[] { image }));

  /// <summary>Test design 6: both profiles run, and each names its dialect to <c>pbc</c>.</summary>
  [TestCase("powerbasic/pb35", "pb35")]
  [TestCase("powerbasic/pb36", "pb36")]
  public void AProfile_RunsWithItsDialect(string profile, string dialect) {
    var input = FixtureInput("ADD16.BAS", "Add16", Int16Pair, profile);
    var built = this.Build(input);

    Assert.That(built.Build.Diagnostics, Is.Empty);
    Assert.That(File.ReadAllText(Path.Combine(built.Directory, PowerBasicRunner.ProfileFile)), Is.EqualTo(profile));
    Assert.That(PowerBasicRunner.Dialect(profile), Is.EqualTo(dialect));
    Assert.That(Runner(this._workspace!.FullName).ExecuteFunction(built.Directory, "Add16", input.Signature, [Convert.FromHexString("02000300")]).Single().Image, Is.EqualTo(new byte[] { 5, 0 }));
  }

  /// <summary>Test design 7 and 8: a by-reference argument is part of the output only when it is inout; a SUB returns nothing but its inout array.</summary>
  [Test]
  public void ParameterModes_DecideWhatTheOutputHolds() {
    Assert.That(this.Calls(FixtureInput("TWICE.BAS", "Twice", "(x: i16 in) -> i16"), "0300"), Is.EqualTo(new[] { "0100" }));
    Assert.That(this.Calls(FixtureInput("TWICE.BAS", "Twice", "(x: i16 inout) -> i16"), "0300"), Is.EqualTo(new[] { "01000600" }));
    Assert.That(this.Calls(FixtureInput("DBL.BAS", "Dbl", "(v: seq<i16> inout) -> void"), "0200000001000200"), Is.EqualTo(new[] { "0200000002000400" }));
  }

  /// <summary>Test design 10: no image, one image and 2000 images, in input order.</summary>
  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2000)]
  public void ManyImages_GiveAsManyOutcomesInOrder(int count) {
    var images = Enumerable.Range(0, count).Select(index => new[] { (byte)index, (byte)(index >> 8), (byte)1, (byte)0 }).ToArray();
    var expected = Enumerable.Range(0, count).Select(index => Convert.ToHexStringLower(BitConverter.GetBytes((short)(index + 1)))).ToArray();

    Assert.That(this.Calls(FixtureInput("ADD16.BAS", "Add16", Int16Pair), images), Is.EqualTo(expected));
  }

  /// <summary>Test design 11: names that are DOS names keep them; a longer one runs under its alias, and messages name it by its own name.</summary>
  [Test]
  public void ALongFileName_RunsUnderItsAliasAndIsNamedByItsOwnName() {
    var add = File.ReadAllText(Path.Combine(Fixtures, "ADD16.BAS"));
    foreach (var name in new[] { "A.BAS", "ABCDEFGH.BAS", "ABCDEFGHI.BAS" })
      Assert.That(this.Calls(new RunnerInput(Files((name, add)), "Add16", NodeRunnerCaseTests.Signature(Int16Pair), "powerbasic/pb35", TrustLevel.Trusted), "02000300"), Is.EqualTo(new[] { "0500" }), name);

    var broken = Runner(this._workspace!.FullName).Compile(new(Files(("ABCDEFGHI.BAS", "PRINT 1 +\n")), "x", new([], null), "powerbasic/pb35", TrustLevel.Trusted));
    Assert.That(broken.Diagnostics.Single(diagnostic => diagnostic.Code == "PLY1291").File, Is.EqualTo("ABCDEFGHI.BAS"));
  }

  /// <summary>Test design 14: every row of the trap table, and the calls after a trap still run.</summary>
  [Test]
  public void ARunTimeError_IsATrapAndTheNextCallsRun() {
    Assert.That(this.Calls(FixtureInput("DIV16.BAS", "Div16", Int16Pair), "01000000", "07000200"), Is.EqualTo(new[] { "!divide-by-zero 11", "0300" }));
    Assert.That(this.Calls(FixtureInput("RAISE.BAS", "Raise", "(n: i16 in) -> i16"), "0500", "0600", "0900", "0700", "ff00"),
      Is.EqualTo(new[] { "!invalid-argument 5", "!overflow 6", "!bounds 9", "!other:7 7", "!unreachable 255" }));
  }

  /// <summary>Test design 15: <c>pbc</c> rejects the source; the build fails with its message and nothing runs.</summary>
  [Test]
  public void ASourcePbcRejects_IsABuildFailureWithItsMessage() {
    var built = Runner(this._workspace!.FullName).Compile(FixtureInput("BROKEN.BAS", "x", "() -> void"));
    var rejection = built.Diagnostics.Single(diagnostic => diagnostic.Code == "PLY1291");

    Assert.That((built.Outcome, Codes(built.Diagnostics)), Is.EqualTo((RunOutcome.BuildFailed, new[] { "PLY0030", "PLY1291" })));
    Assert.That((rejection.File, rejection.Line), Is.EqualTo(("BROKEN.BAS", 1)));
    Assert.That(Directory.Exists(built.Directory), Is.False);
  }

  /// <summary>Test design 16: a call that never returns ends at the time limit.</summary>
  [Test]
  public void ACallThatNeverReturns_HitsTheTimeLimit()
    => Assert.That(Codes(this.Failure(FixtureInput("HANG.BAS", "Hang", "(a: i16 in) -> i16"), RunnerTesting.Limits(wallTime: TimeSpan.FromSeconds(5)), "0100").Diagnostics), Does.Contain("PLY0031"));

  /// <summary>Test design 17: a program that ends before the last input line is a crash, with no outcomes.</summary>
  [Test]
  public void AProgramThatEndsEarly_IsPLY1292()
    => Assert.That(Codes(this.Failure(FixtureInput("HALT.BAS", "Halt", "(n: i16 in) -> i16"), null, "0100", "0200", "0300").Diagnostics), Is.EqualTo(new[] { "PLY1292" }));

  /// <summary>Test design 18: without the emulator the run is refused with the probe's diagnostic.</summary>
  [Test]
  public void AMissingEmulator_IsPLY0021() {
    var toolchains = new MissingToolchain(RunnerTesting.Toolchains, PowerBasicRunner.Emulator);
    var input = FixtureInput("ADD16.BAS", "Add16", Int16Pair);
    var built = this.Build(input);
    var error = Assert.Throws<LanguageRunnerException>(() => Runner(this._workspace!.FullName, null, toolchains).ExecuteFunction(built.Directory, "Add16", input.Signature, [Convert.FromHexString("02000300")]))!;

    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { "PLY0021" }));
  }

  /// <summary>Resolves every toolchain as the inner resolver does, but one as absent.</summary>
  private sealed class MissingToolchain(IToolchainResolver inner, string missing) : IToolchainResolver {

    public ToolchainResolution Resolve(string toolchain) => toolchain == missing
      ? ToolchainResolution.Failed(new("PLY0021", Polypiler.Core.DiagnosticSeverity.Error, $"toolchain '{toolchain}' is not installed"))
      : inner.Resolve(toolchain);

  }

  /// <summary>Test design 19: a DECLARE line without types, a signature that disagrees, an opt or out parameter, and an image one byte short.</summary>
  [TestCase("LOOSE.BAS", "Loose", Int16Pair, "02000300", "PLY1295", "no canonical")]
  [TestCase("ADD16.BAS", "Add16", "(a: i32 in, b: i16 in) -> i16", "020000000300", "PLY1295", "parameter 'a'")]
  [TestCase("ADD16.BAS", "Add16", "(a: opt<i16> in, b: i16 in) -> i16", "0102000300", "PLY1295", "no absent value")]
  [TestCase("TWICE.BAS", "Twice", "(x: i16 out) -> i16", "", "PLY1295", "write-only")]
  public void ASignatureThatDoesNotFit_IsRefusedBeforeAnythingIsCompiled(string file, string export, string signature, string image, string code, string reason) {
    var input = FixtureInput(file, export, signature);
    var built = this.Build(input);
    var error = Assert.Throws<LanguageRunnerException>(() => Runner(this._workspace!.FullName).ExecuteFunction(built.Directory, export, input.Signature, [Convert.FromHexString(image)]))!;

    Assert.That(Codes(error.Diagnostics), Is.EqualTo(new[] { code }));
    Assert.That(error.Diagnostics[0].Message, Does.Contain(reason));
  }

  [Test]
  public void AnImageOneByteShort_IsPLY0064() {
    var input = FixtureInput("ADD16.BAS", "Add16", Int16Pair);
    var built = this.Build(input);
    var error = Assert.Throws<ImageException>(() => Runner(this._workspace!.FullName).ExecuteFunction(built.Directory, "Add16", input.Signature, [Convert.FromHexString("020003")]))!;

    Assert.That(error.ToDiagnostic().Code, Is.EqualTo("PLY0064"));
  }

  /// <summary>
  /// A signalling NaN comes back quiet from <c>SINGLE</c> and <c>DOUBLE</c>: the identity function loads and
  /// stores it through the x87, which sets the quiet bit, while the driver moves bytes with <c>POKE</c> and
  /// <c>PEEK</c> only. The runner reports what the program did.
  /// </summary>
  [TestCase("IdSingle", "f32", "0100807f", "0100c07f")]
  [TestCase("IdDouble", "f64", "010000000000f07f", "010000000000f87f")]
  public void ASignallingNan_ComesBackQuietFromTheX87(string export, string type, string image, string quiet)
    => Assert.That(this.Calls(FixtureInput("IDENT.BAS", export, $"(v: {type} in) -> {type}"), image), Is.EqualTo(new[] { quiet }));

  /// <summary>
  /// The measurement of the value-image round trip: 1000 random images per row of the type table, seed 1290,
  /// through the identity functions; signalling NaNs are left out of the float rows, which
  /// <see cref="ASignallingNan_ComesBackQuietFromTheX87"/> covers.
  /// </summary>
  [TestCase("IdByte", "u8")]
  [TestCase("IdWord", "u16")]
  [TestCase("IdInt", "i16")]
  [TestCase("IdDword", "u32")]
  [TestCase("IdLong", "i32")]
  [TestCase("IdQuad", "i64")]
  [TestCase("IdSingle", "f32")]
  [TestCase("IdDouble", "f64")]
  [TestCase("IdExt", "record{significand:u64,signexp:u16}")]
  [TestCase("IdStr", "bytes")]
  [TestCase("IdArr", "seq<i16>")]
  public void RandomImages_RoundTripThroughEveryTypeRow(string export, string type) {
    var random = new Random(1290);
    var signature = NodeRunnerCaseTests.Signature(export == "IdArr" ? $"(v: {type} inout) -> void" : $"(v: {type} in) -> {type}");
    var images = Enumerable.Range(0, 1000).Select(_ => RoundTripImage.Next(random, ImageType.Parse(type))).ToArray();

    Assert.That(this.Calls(FixtureInput("IDENT.BAS", export, signature), images), Is.EqualTo(images.Select(Convert.ToHexStringLower).ToArray()));
  }

  /// <summary>Random canonical images of a type: random bits of each fixed-width value but a signalling NaN, a random length up to 16 for a string or an array.</summary>
  private static class RoundTripImage {

    public static byte[] Next(Random random, ImageType type) {
      var output = new List<byte>();
      Write(random, type, output);
      return [.. output];
    }

    private static void Write(Random random, ImageType type, List<byte> output) {
      switch (type.Kind) {
        case ImageKind.Bytes:
        case ImageKind.Sequence: {
          var count = random.Next(17);
          output.AddRange(BitConverter.GetBytes(count));
          for (var index = 0; index < count; ++index)
            if (type.Kind == ImageKind.Bytes)
              output.Add((byte)random.Next(256));
            else
              Write(random, type.Element!, output);
          break;
        }
        case ImageKind.Record:
          foreach (var field in type.Fields)
            Write(random, field.Type, output);
          break;
        default: {
          var bytes = new byte[type.Width];
          do
            random.NextBytes(bytes);
          while (type.Kind == ImageKind.Float && Signalling(bytes));
          output.AddRange(bytes);
          break;
        }
      }
    }

    /// <summary>Whether the bits of an f32 or f64 are a signalling NaN: every exponent bit set, the quiet bit clear, and some other fraction bit set.</summary>
    private static bool Signalling(byte[] bits) {
      var value = bits.Length == 4 ? BitConverter.ToUInt32(bits) : BitConverter.ToUInt64(bits);
      var (exponent, quiet, fraction) = bits.Length == 4 ? (0x7F800000UL, 0x00400000UL, 0x007FFFFFUL) : (0x7FF0000000000000UL, 0x0008000000000000UL, 0x000FFFFFFFFFFFFFUL);
      return (value & exponent) == exponent && (value & quiet) == 0 && (value & fraction) != 0;
    }

  }

}
