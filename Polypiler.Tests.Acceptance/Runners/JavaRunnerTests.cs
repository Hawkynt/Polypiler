using System;
using System.Collections.Generic;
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
/// The Java runner (#713) on the pinned JDK: the language-independent contract on its fixtures
/// (<c>tests/fixtures/runner-java</c>), the Adler-32 vectors at both language levels and against the
/// JDK's own Adler-32, every row of the derivation and trap tables, the edges of the images, compile
/// errors, limits, protocol errors and a JUnit 5 project. Every unit is compiled and executed for real.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("jvm")]
[RequiresToolchain("jdk")]
public sealed class JavaRunnerTests : LanguageRunnerConformance {

  /// <summary>The folder of the runner's fixtures.</summary>
  public static string Fixtures { get; } = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "runner-java");

  /// <summary>The file name of the console launcher in the folder <c>JUNIT_HOME</c> names.</summary>
  public const string JUnitJar = "junit-platform-console-standalone.jar";

  private DirectoryInfo? _directory;

  [SetUp]
  public void CreateWorkspace() => this._directory = Directory.CreateTempSubdirectory("polypiler-java-");

  [TearDown]
  public void DeleteWorkspace() => this._directory?.Delete(true);

  /// <summary>
  /// A runner over the repository lock, the JDK's <c>java</c> found beside its <c>javac</c>, the
  /// console launcher of <c>JUNIT_HOME</c>, keeping its builds in a folder.
  /// </summary>
  /// <param name="workspace">The folder.</param>
  /// <param name="limits">The limits of one run of the driver; the default ones when <see langword="null"/>.</param>
  /// <param name="release">The level of a profile without one, and of the tests.</param>
  internal static JavaRunner Runner(string workspace, RunLimits? limits = null, int release = 21) {
    var commands = new JvmCommands(RunnerTesting.Toolchains);
    var environment = commands.JdkHome is { } home ? new Dictionary<string, string>(StringComparer.Ordinal) { ["JAVA_HOME"] = home } : null;
    var jar = Environment.GetEnvironmentVariable("JUNIT_HOME") is { Length: > 0 } junit ? Path.Combine(junit, JUnitJar) : null;
    var options = JavaBuildOptions.Default with { Release = release, DriverLimits = limits ?? RunLimits.Default, JUnitJar = jar is not null && File.Exists(jar) ? jar : null };
    return new JavaRunner(new CrossLanguageRunner(RunnerTesting.Host, commands.Toolchains), workspace, options, environment);
  }

  /// <summary>The input of a unit of one file at a level.</summary>
  internal static RunnerInput Input(string file, string source, string export, CallSignature signature, int release = 21)
    => new(new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [file] = Encoding.UTF8.GetBytes(source) }, export, signature, $"java/{release}", TrustLevel.Trusted);

  private static RunnerInput Input(string file, VectorFile vectors, int release = 21) => Input(file, Source(file), vectors.Export!, vectors.Signature!, release);

  internal static string Source(string file) => File.ReadAllText(Path.Combine(Fixtures, file));

  private static VectorFile Vectors(string file) => VectorFile.Parse(Source(file), file);

  protected override (ILanguageRunner Runner, RunnerInput Input) Fixture(VectorFile vectors)
    => (Runner(this._directory!.FullName), Input(vectors.Export == "add" ? "Add.java" : "Div.java", vectors));

  protected override (ILanguageRunner Runner, RunnerInput Input, string RejectionCode) BrokenFixture(VectorFile vectors)
    => (Runner(this._directory!.FullName), Input("BrokenSyntax.java", vectors), JavaRunnerDiagnostics.Rejected.Code);

  protected override (ILanguageRunner Runner, RunnerInput Input) EndlessFixture(VectorFile vectors)
    => (Runner(this._directory!.FullName, RunnerTesting.Limits(wallTime: TimeSpan.FromSeconds(3))), Input("Spin.java", vectors));

  private static CallSignature Signature(string result, params string[] parameters)
    => new([.. parameters.Select((type, index) => new CallParameter("a" + index, ImageType.Parse(type), ParameterMode.In))], result.Length == 0 ? null : ImageType.Parse(result));

  // ---- vectors ----

  [TestCase(17)]
  [TestCase(21)]
  public void Adler32_ReproducesItsVectorsAtEachLevel(int release) {
    var vectors = Vectors("adler32.vectors.json");
    var report = Runner(this._directory!.FullName).RunVectors(Input("Adler32Fixture.java", vectors, release), vectors);
    Assert.That((report.Total, report.Passed), Is.EqualTo((3, 3)), string.Join("; ", report.Outcomes.Select(outcome => $"{outcome.Name}: {outcome.ReferenceHex} / {outcome.ActualHex}")));
    Assert.That(report.Outcomes.Select(outcome => outcome.ActualHex), Is.EqualTo(new[] { "01000000", "27014d02", "9803e611" }));
  }

  [Test]
  public void Adler32Vectors_AreWhatTheJdksAdler32Gives() {
    var vectors = Vectors("adler32.vectors.json");
    var input = Input("JdkAdler32.java", Source("JdkAdler32.java"), "JdkAdler32.adler32", vectors.Signature!);
    var report = Runner(this._directory!.FullName).RunVectors(input, VectorFile.Parse(Source("adler32.vectors.json").Replace("\"Adler32Fixture.adler32\"", "\"JdkAdler32.adler32\"", StringComparison.Ordinal), "jdk.vectors.json"));
    Assert.That(report.Verified, Is.True);
  }

  [Test]
  public void WrongExpectation_IsAMismatchWithItsValues() {
    var vectors = Vectors("mismatch.vectors.json");
    var report = Runner(this._directory!.FullName).RunVectors(Input("Adler32Fixture.java", vectors), vectors);
    var diagnostics = JavaRunner.Explain(report, vectors);
    Assert.Multiple(() => {
      Assert.That(report.Verified, Is.False);
      Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0051", "PLY2094" }));
      Assert.That(diagnostics[1].Message, Is.EqualTo("call adler32(\"Wikipedia\"): expected 300286873, actual 300286872"));
    });
  }

  [Test]
  public void Record_WritesTheJdksOutcomes() {
    var json = System.Text.Json.Nodes.JsonNode.Parse(Source("adler32.vectors.json"))!;
    foreach (var vector in json["vectors"]!.AsArray())
      vector!.AsObject().Remove("expected");

    var vectors = VectorFile.Parse(json.ToJsonString(), "record.vectors.json");
    var recorded = Runner(this._directory!.FullName).Record(Input("Adler32Fixture.java", vectors), vectors);
    Assert.Multiple(() => {
      Assert.That(recorded.Provenance.GeneratedBy, Is.EqualTo("jdk"));
      Assert.That(recorded.Vectors.Select(vector => Convert.ToHexStringLower(vector.Expected!)), Is.EqualTo(new[] { "01000000", "27014d02", "9803e611" }));
    });
  }

  // ---- calls ----

  private IReadOnlyList<CallOutcome> Call(string file, string source, string export, CallSignature signature, params string[] inputs) {
    var runner = Runner(this._directory!.FullName);
    var built = runner.Compile(Input(file, source, export, signature));
    Assert.That(built.Outcome, Is.EqualTo(RunOutcome.Completed), () => string.Join("\n", built.Diagnostics));
    return runner.ExecuteFunction(built.Directory, export, signature, [.. inputs.Select(Convert.FromHexString)]);
  }

  private static string Line(CallOutcome outcome) => outcome.Trap is { } trap ? $"!{trap} {outcome.NativeTrapName}" : Convert.ToHexStringLower(outcome.Image!);

  [Test]
  public void ExecuteFunction_CallsOnEveryTupleInOrder() {
    var outcomes = Call("M.java", "public final class M { public static int div(int a, int b) { return a / b; } }", "M.div", Signature("i32", "i32", "i32"),
      "f9ffffff02000000", "00000080ffffffff", "0100000000000000");
    Assert.That(outcomes.Select(Line), Is.EqualTo(new[] { "fdffffff", "00000080", "!divide-by-zero ArithmeticException" }));
  }

  [Test]
  public void FloatResults_KeepTheirBits() {
    var outcomes = Call("M.java", "public final class M { public static float add(float a, float b) { return a + b; } }", "M.add", Signature("f32", "f32", "f32"), "cdcccc3dcdcc4c3e");
    Assert.That(Line(outcomes.Single()), Is.EqualTo("9a99993e"));
  }

  [TestCase("Wide.i8", "i8", "80")]
  [TestCase("Wide.i8", "i8", "7f")]
  [TestCase("Wide.i8", "u8", "ff")]
  [TestCase("Wide.i16", "i16", "0080")]
  [TestCase("Wide.i16", "i16", "ff7f")]
  [TestCase("Wide.i16", "u16", "ffff")]
  [TestCase("Wide.i32", "i32", "00000080")]
  [TestCase("Wide.i32", "i32", "ffffff7f")]
  [TestCase("Wide.i32", "u32", "ffffffff")]
  [TestCase("Wide.i64", "i64", "0000000000000080")]
  [TestCase("Wide.i64", "i64", "ffffffffffffff7f")]
  [TestCase("Wide.i64", "u64", "ffffffffffffffff")]
  [TestCase("Wide.flag", "bool", "01")]
  [TestCase("Wide.flag", "bool", "00")]
  [TestCase("Wide.unit", "char16", "0000")]
  [TestCase("Wide.unit", "char16", "ffff")]
  [TestCase("Wide.f32", "f32", "00000080")]
  [TestCase("Wide.f32", "f32", "0100c07f")]
  [TestCase("Wide.f32", "f32", "0000807f")]
  [TestCase("Wide.f32", "f32", "000080ff")]
  [TestCase("Wide.f32", "f32", "01000000")]
  [TestCase("Wide.f64", "f64", "0000000000000080")]
  [TestCase("Wide.f64", "f64", "010000000000f87f")]
  [TestCase("Wide.f64", "f64", "000000000000f0ff")]
  [TestCase("Wide.bytes", "bytes", "00000000")]
  [TestCase("Wide.bytes", "bytes", "0300000001ff80")]
  [TestCase("Wide.shorts", "seq<i16>", "020000000080ff7f")]
  [TestCase("Wide.ints", "seq<i32>", "00000000")]
  [TestCase("Wide.ints", "seq<i32>", "0100000000000080")]
  [TestCase("Wide.ints", "seq<u32>", "01000000ffffffff")]
  [TestCase("Wide.longs", "seq<i64>", "01000000ffffffffffffffff")]
  [TestCase("Wide.flags", "seq<bool>", "020000000100")]
  [TestCase("Wide.chars", "seq<char16>", "020000004100ffff")]
  [TestCase("Wide.floats", "seq<f32>", "0100000000000080")]
  [TestCase("Wide.doubles", "seq<f64>", "01000000010000000000f87f")]
  [TestCase("Wide.text", "utf16", "00000000")]
  [TestCase("Wide.text", "utf16", "030000006e00e9003dd8")]
  [TestCase("Wide.point", "record{x:i32,y:i64,label:utf16}", "ffffffff0100000000000080010000004100")]
  [TestCase("Wide.colour", "enum<i32>", "02000000")]
  [TestCase("Wide.maybe", "opt<seq<i32>>", "010100000007000000")]
  public void EveryRowOfTheDerivationTable_TravelsUnchanged(string export, string type, string image) {
    var source = Source("Wide.java");
    var outcome = Call("Wide.java", source, export, Signature(type, type), image).Single();
    Assert.That(Line(outcome), Is.EqualTo(image));
  }

  [Test]
  public void NullResultWithoutOpt_IsAResultTypeTrap() {
    var outcome = Call("Wide.java", Source("Wide.java"), "Wide.maybe", Signature("seq<i32>", "seq<i32>"), "00000000").Single();
    var absent = Call("Wide.java", Source("Wide.java"), "Wide.maybe", Signature("opt<seq<i32>>", "opt<seq<i32>>"), "0100000000", "00").Select(Line);
    Assert.That((outcome.Trap!.Kind, outcome.NativeTrapName), Is.EqualTo((TrapKind.ResultType, "null")));
    Assert.That(absent, Is.EqualTo(new[] { "00", "!null NullPointerException" }), "an empty array gives no result; an absent argument is the method's own null");
  }

  [Test]
  public void InOutArray_IsWrittenAfterTheResult() {
    var inout = new CallSignature([new("a", ImageType.Seq(ImageType.I32), ParameterMode.InOut)], null);
    var plain = new CallSignature([new("a", ImageType.Seq(ImageType.I32), ParameterMode.In)], null);
    Assert.Multiple(() => {
      Assert.That(Line(this.Call("Wide.java", Source("Wide.java"), "Wide.twice", inout, "020000000100000002000000").Single()), Is.EqualTo("020000000200000004000000"));
      Assert.That(Line(this.Call("Wide.java", Source("Wide.java"), "Wide.twice", plain, "020000000100000002000000").Single()), Is.Empty);
    });
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(10_000)]
  public void TupleLists_OfEverySize_GiveOneOutcomeEach(int count) {
    var inputs = Enumerable.Range(0, count).Select(index => Convert.ToHexStringLower(BitConverter.GetBytes(index))).ToArray();
    var outcomes = this.Call("Wide.java", Source("Wide.java"), "Wide.i32", Signature("i32", "i32"), inputs);
    Assert.That(outcomes.Select(Line), Is.EqualTo(inputs));
  }

  [TestCase(0, "!divide-by-zero ArithmeticException")]
  [TestCase(1, "!overflow ArithmeticException")]
  [TestCase(2, "!bounds ArrayIndexOutOfBoundsException")]
  [TestCase(3, "!null NullPointerException")]
  [TestCase(4, "!invalid-argument NegativeArraySizeException")]
  [TestCase(5, "!invalid-argument NumberFormatException")]
  [TestCase(6, "!bounds StringIndexOutOfBoundsException")]
  [TestCase(7, "!other:IllegalStateException IllegalStateException")]
  public void EveryRowOfTheTrapTable_IsClassified(int row, string line)
    => Assert.That(Line(this.Call("Traps.java", Source("Traps.java"), "Traps.run", Signature("i32", "i32"), Convert.ToHexStringLower(BitConverter.GetBytes(row))).Single()), Is.EqualTo(line));

  [Test]
  public void ThrowingMethod_LeavesTheRunGoing() {
    var outcomes = this.Call("Throws.java", Source("Throws.java"), "Throws.half", Signature("i32", "i32"), "04000000", "03000000", "06000000");
    Assert.That(outcomes.Select(Line), Is.EqualTo(new[] { "02000000", "!other:IllegalStateException IllegalStateException", "03000000" }));
  }

  // ---- failures ----

  [Test]
  public void CompileErrors_CarryJavacsKeys() {
    var runner = Runner(this._directory!.FullName);
    var syntax = runner.Compile(Input("BrokenSyntax.java", Source("BrokenSyntax.java"), "BrokenSyntax.add", Signature("i32", "i32", "i32")));
    var types = runner.Compile(Input("BrokenTypes.java", Source("BrokenTypes.java"), "BrokenTypes.add", Signature("i32", "i32", "i32")));
    Assert.Multiple(() => {
      Assert.That(syntax.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0030", "PLY2091" }));
      Assert.That(syntax.Diagnostics[1].Message, Does.Contain("BrokenSyntax.java:4:17: compiler.err.expected: ';'"));
      Assert.That(types.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0030", "PLY2091" }));
      Assert.That(types.Diagnostics[1].Message, Does.Contain("BrokenTypes.java:4:13: compiler.err.prob.found.req"));
    });
  }

  [Test]
  public void FeatureAboveTheLevel_FailsAtCompileTime() {
    var runner = Runner(this._directory!.FullName);
    var at17 = runner.Compile(Input("PatternSwitch.java", Source("PatternSwitch.java"), "PatternSwitch.sign", Signature("i32", "i32"), 17));
    var at21 = runner.Compile(Input("PatternSwitch.java", Source("PatternSwitch.java"), "PatternSwitch.sign", Signature("i32", "i32"), 21));
    Assert.Multiple(() => {
      Assert.That(at17.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0030", "PLY2091" }));
      Assert.That(at17.Diagnostics[1].Message, Does.Contain("compiler.err.feature.not.supported.in.source.plural"));
      Assert.That(at21.Outcome, Is.EqualTo(RunOutcome.Completed), () => string.Join("\n", at21.Diagnostics));
    });
  }

  /// <summary>The time limit is reported wherever it falls: before the driver answers anything, and while the method runs (#2878).</summary>
  [TestCase(1)]
  [TestCase(3000)]
  public void EndlessMethod_HitsTheTimeLimit(int milliseconds) {
    var runner = Runner(this._directory!.FullName, RunnerTesting.Limits(wallTime: TimeSpan.FromMilliseconds(milliseconds)));
    var signature = Signature("");
    var built = runner.Compile(Input("Spin.java", Source("Spin.java"), "Spin.spin", signature));
    Assert.That(built.Outcome, Is.EqualTo(RunOutcome.Completed), () => string.Join("\n", built.Diagnostics));
    var error = Assert.Throws<LanguageRunnerException>(() => runner.ExecuteFunction(built.Directory, "Spin.spin", signature, [[]]))!;
    Assert.That(error.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain("PLY0031"));
  }

  [Test]
  public void AllocationLoop_HitsTheMemoryLimit() {
    const string source = "public final class Hog { public static int hog(int a) { java.util.List<long[]> all = new java.util.ArrayList<>(); for (;;) all.add(new long[1 << 20]); } }";
    var runner = Runner(this._directory!.FullName, RunnerTesting.Limits(memoryBytes: 256L << 20));
    var built = runner.Compile(Input("Hog.java", source, "Hog.hog", Signature("i32", "i32")));
    var error = Assert.Throws<LanguageRunnerException>(() => runner.ExecuteFunction(built.Directory, "Hog.hog", Signature("i32", "i32"), [new byte[4]]))!;
    Assert.That(error.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain("PLY0032").Or.Contain("PLY2092"));
  }

  [Test]
  public void OutputFlood_HitsTheOutputLimit() {
    const string source = "public final class Flood { public static int flood(int a) { for (;;) System.out.print(\"xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\"); } }";
    var runner = Runner(this._directory!.FullName, RunnerTesting.Limits(outputBytes: 1 << 16));
    var built = runner.Compile(Input("Flood.java", source, "Flood.flood", Signature("i32", "i32")));
    var error = Assert.Throws<LanguageRunnerException>(() => runner.ExecuteFunction(built.Directory, "Flood.flood", Signature("i32", "i32"), [new byte[4]]))!;
    Assert.That(error.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain("PLY0033"));
  }

  [Test]
  public void DriverThatDiesOutsideACall_IsACrash() {
    var runner = Runner(this._directory!.FullName);
    var built = runner.Compile(Input("Exits.java", Source("Exits.java"), "Exits.id", Signature("i32", "i32")));
    var error = Assert.Throws<LanguageRunnerException>(() => runner.ExecuteFunction(built.Directory, "Exits.id", Signature("i32", "i32"), [new byte[4]]))!;
    Assert.That(error.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY2092" }));
    Assert.That(error.Diagnostics[0].Message, Does.StartWith("the Java driver died with exit code 3"));
  }

  [Test]
  public void ProtocolErrors_AreReported() {
    var runner = Runner(this._directory!.FullName);
    var chatty = runner.Compile(Input("Chatty.java", Source("Chatty.java"), "Chatty.id", Signature("i32", "i32")));
    var stray = Assert.Throws<LanguageRunnerException>(() => runner.ExecuteFunction(chatty.Directory, "Chatty.id", Signature("i32", "i32"), [new byte[4]]))!;
    var unknown = runner.Compile(Input("Chatty.java", Source("Chatty.java"), "Chatty.nothing", Signature("i32", "i32")));
    var missingClass = runner.Compile(Input("Chatty.java", Source("Chatty.java"), "Other.id", Signature("i32", "i32")));
    var wide = runner.Compile(Input("Add.java", Source("Add.java"), "Add.add", Signature("i32", "i32", "i32")));
    var shortImage = Assert.Throws<LanguageRunnerException>(() => runner.ExecuteFunction(wide.Directory, "Add.add", Signature("i32", "i32"), [new byte[4]]))!;
    var contradicts = runner.Compile(Input("Add.java", Source("Add.java"), "Add.add", Signature("i64", "i32", "i32")));
    Assert.Multiple(() => {
      Assert.That(stray.Diagnostics.Single().Code, Is.EqualTo("PLY2095"));
      Assert.That(unknown.Diagnostics.Single().Code, Is.EqualTo("PLY2095"));
      Assert.That(missingClass.Diagnostics.Single().Code, Is.EqualTo("PLY2095"));
      Assert.That(shortImage.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY2095" }));
      Assert.That(contradicts.Diagnostics.Single().Code, Is.EqualTo("PLY2095"));
    });
  }

  [Test]
  public void AmbiguousExport_IsRefused() {
    var runner = Runner(this._directory!.FullName);
    var ambiguous = runner.Compile(Input("Overloads.java", Source("Overloads.java"), "Overloads.f", Signature("i32", "i32")));
    var distinct = runner.Compile(Input("Overloads.java", Source("Overloads.java"), "Overloads.g", Signature("i32", "i32", "i32")));
    Assert.Multiple(() => {
      Assert.That(ambiguous.Diagnostics.Single().Code, Is.EqualTo("PLY2096"));
      Assert.That(distinct.Outcome, Is.EqualTo(RunOutcome.Completed), () => string.Join("\n", distinct.Diagnostics));
    });
  }

  // ---- programs, helpers and tests ----

  [Test]
  public void Execute_RunsTheMainOfTheFirstFile() {
    const string source = "package demo;\n\npublic final class Main {\n  public static int add(int a, int b) { return a + b; }\n  public static void main(String[] args) { System.out.println(add(args.length, 40)); }\n}\n";
    var runner = Runner(this._directory!.FullName);
    var built = runner.Compile(Input("Main.java", source, "Main.add", Signature("i32", "i32", "i32")));
    var result = runner.Execute(built, ["x", "y"]);
    Assert.That(Encoding.UTF8.GetString(result.Stdout.Span), Is.EqualTo("42\n"));
  }

  [Test]
  public void PackagePrivateClass_IsReachedFromItsPackage() {
    var outcome = this.Call("Hidden.java", "package secret;\n\nfinal class Hidden {\n  static int twice(int a) { return 2 * a; }\n}\n", "Hidden.twice", Signature("i32", "i32"), "15000000").Single();
    Assert.That(Line(outcome), Is.EqualTo("2a000000"));
  }

  [Test]
  public void Helper_RunsASourceFile() {
    var helper = Path.Combine(this._directory!.FullName, "Echo.java");
    File.WriteAllText(helper, "public final class Echo { public static void main(String[] args) throws Exception { System.out.print(String.join(\",\", args) + \":\" + new String(System.in.readAllBytes())); } }");
    var result = Runner(this._directory.FullName).RunHelper(helper, ["a", "b"], Encoding.UTF8.GetBytes("in"));
    Assert.That(Encoding.UTF8.GetString(result.Stdout.Span), Is.EqualTo("a,b:in"));
  }

  [Test, RequiresToolchain("junit")]
  public void RunTests_CountsPassingAndFailingTests() {
    var report = Runner(this._directory!.FullName).RunTests(Path.Combine(Fixtures, "tests"));
    Assert.Multiple(() => {
      Assert.That((report.Total, report.Passed, report.Failed, report.Skipped), Is.EqualTo((3, 2, 1, 0)));
      Assert.That(report.Failures.Single().Name, Is.EqualTo("fails on purpose"));
      Assert.That(report.Failures.Single().Message, Does.Contain("two and three"));
    });
  }

  [Test, RequiresToolchain("junit")]
  public void RunTests_AtLevel17_CompilesTheSameProject()
    => Assert.That(Runner(this._directory!.FullName, release: 17).RunTests(Path.Combine(Fixtures, "tests")).Passed, Is.EqualTo(2));

}
