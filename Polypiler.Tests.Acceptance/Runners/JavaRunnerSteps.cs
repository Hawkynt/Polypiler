using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tests.Verification.Running.Support;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Runners;

/// <summary>
/// The steps of <c>tests/features/infra/infra-run-java.feature</c>: every unit is compiled by the pinned
/// <c>javac</c> and run on the pinned JDK through <see cref="JavaRunner"/>; a scenario whose
/// toolchains are missing is inconclusive, and fails with <c>POLYPILER_REQUIRE_TOOLCHAINS=1</c>.
/// </summary>
[Binding, Scope(Feature = "Java toolchain runner")]
public sealed partial class JavaRunnerSteps : IDisposable {

  private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("polypiler-java-steps-");
  private string _file = "";
  private string _source = "";
  private string _export = "";
  private CallSignature? _signature;
  private VectorFile? _vectors;
  private ComparisonReport? _report;
  private CompileResult? _compiled;
  private IReadOnlyList<CallOutcome>? _outcomes;
  private LanguageRunnerException? _failure;
  private TestReport? _tests;
  private string _project = "";

  public void Dispose() => this._workspace.Delete(true);

  private JavaRunner Runner(RunLimits? limits = null, params string[] toolchains) {
    var require = Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable);
    foreach (var toolchain in toolchains.Prepend(JavaRunner.Jdk))
      new RequiresToolchainAttribute(toolchain).Check(require);

    return JavaRunnerTests.Runner(this._workspace.FullName, limits);
  }

  private RunnerInput Input(int release) => JavaRunnerTests.Input(this._file, this._source, this._export, this._signature!, release);

  [Given(@"^the fixture ""([\w.]+)"" with the export ""([\w.]+)"" taking byte\[\] and returning int$")]
  public void Fixture(string file, string export) {
    (this._file, this._source, this._export) = (file, JavaRunnerTests.Source(file), export);
    this._signature = new([new("data", ImageType.Bytes, ParameterMode.In)], ImageType.I32);
    Assert.That(this._source, Does.Contain("public static int " + export[(export.IndexOf('.') + 1)..] + "(byte[] data)"));
  }

  [Given(@"^the vector file ""([\w.]+)"" with the inputs """", ""abc"" and ""Wikipedia"" as `bytes` images$")]
  public void VectorFileOf(string file) {
    this._vectors = VectorFile.Parse(JavaRunnerTests.Source(file), file);
    var images = new[] { "", "abc", "Wikipedia" }.Select(text => ImageCodec.Encode(ImageType.Bytes, new ImageValue.Bytes(Encoding.ASCII.GetBytes(text))));
    Assert.That(this._vectors.Vectors.Select(vector => vector.Input), Is.EqualTo(images));
  }

  [When(@"^RunVectors compiles it with javac at level (\d+) and executes it on the JVM$")]
  public void RunVectorsAt(int release) => this._report = this.Runner().RunVectors(this.Input(release), this._vectors!);

  [Then(@"^the comparison report lists (\d+) vectors, (\d+) equal, (\d+) mismatches$")]
  public void ReportCounts(int total, int equal, int mismatches)
    => Assert.That((this._report!.Total, this._report.Passed, this._report.Outcomes.Count(outcome => !outcome.Passed)), Is.EqualTo((total, equal, mismatches)));

  [Then(@"^the actual output images are ([0-9a-f]+), ([0-9a-f]+) and ([0-9a-f]+)$")]
  public void ActualImages(string first, string second, string third)
    => Assert.That(this._report!.Outcomes.Select(outcome => outcome.ActualHex), Is.EqualTo(new[] { first, second, third }));

  [Given("^the compiled class of " + StepText.Quoted + "$")]
  public void CompiledClass(string source) => (this._file, this._source) = ("M.java", StepText.Unescape(source));

  [When(@"^ExecuteFunction runs ""([\w.]+)"" on the (?:tuples|tuple) (.+)$")]
  public void ExecuteFunction(string export, string tuples) {
    var parsed = Tuple().Matches(tuples).Select(match => match.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();
    this._export = export;
    if (this._source.Length == 0)
      this._source = JavaRunnerTests.Source(this._file);

    this._signature = JavaSignatures.Derive([this._source], export, parsed[0].Length).Signature;
    var limits = this._file == "Spin.java" ? RunnerTesting.Limits(wallTime: TimeSpan.FromSeconds(3)) : null;
    var runner = this.Runner(limits);
    this._compiled = runner.Compile(this.Input(21));
    Assert.That(this._compiled.Outcome, Is.EqualTo(RunOutcome.Completed), () => string.Join("\n", this._compiled.Diagnostics));
    var images = parsed.Select(values => values.Zip(this._signature.Parameters).SelectMany(pair => Image(pair.First, pair.Second.Type)).ToArray()).ToArray();
    try {
      this._outcomes = runner.ExecuteFunction(this._compiled.Directory, export, this._signature, images);
    } catch (LanguageRunnerException exception) {
      this._failure = exception;
    }
  }

  /// <summary>The image of a value written as Java writes a literal: <c>-7</c>, <c>0.1f</c>.</summary>
  private static byte[] Image(string value, ImageType type) => type.Kind == ImageKind.Float
    ? BitConverter.GetBytes(float.Parse(value.TrimEnd('f'), CultureInfo.InvariantCulture))
    : BitConverter.GetBytes(int.Parse(value, CultureInfo.InvariantCulture));

  private static string Line(CallOutcome outcome) => outcome.Trap is { } trap ? $"!{trap} {outcome.NativeTrapName}" : Convert.ToHexStringLower(outcome.Image!);

  [Then(@"^it returns (\d+) outcomes in call order$")]
  public void OutcomeCount(int count) => Assert.That(this._outcomes, Has.Count.EqualTo(count));

  [Then(@"^the outcomes are ([0-9a-f]+), ([0-9a-f]+) and the trap line " + StepText.Quoted + "$")]
  public void Outcomes(string first, string second, string trap) => Assert.That(this._outcomes!.Select(Line), Is.EqualTo(new[] { first, second, trap }));

  [Then(@"^the image is ([0-9a-f]+)$")]
  public void OneImage(string image) => Assert.That(Line(this._outcomes!.Single()), Is.EqualTo(image));

  [Given(@"^the fixture and the vector file ""([\w.]+)"" expecting ([0-9a-f]+) for ""Wikipedia""$")]
  public void MismatchFile(string file, string expected) {
    this.Fixture("Adler32Fixture.java", "Adler32Fixture.adler32");
    this._vectors = VectorFile.Parse(JavaRunnerTests.Source(file), file);
    Assert.That(Convert.ToHexStringLower(this._vectors.Vectors.Single().Expected!), Is.EqualTo(expected));
  }

  [When(@"^RunVectors runs at level (\d+)$")]
  public void RunVectors(int release) => this._report = this.Runner().RunVectors(this.Input(release), this._vectors!);

  [Then(@"^it fails with (PLY\d{4}) and the case detail (PLY\d{4}) naming expected (\d+) and actual (\d+)$")]
  public void Mismatch(string comparison, string detail, string expected, string actual) {
    var diagnostics = JavaRunner.Explain(this._report!, this._vectors!);
    Assert.Multiple(() => {
      Assert.That(this._report!.Verified, Is.False);
      Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { comparison, detail }));
      Assert.That(diagnostics[1].Message, Does.EndWith($"expected {expected}, actual {actual}"));
    });
  }

  [Given(@"^the fixture ""([\w.]+)"" using a type pattern in a switch$")]
  public void PatternFixture(string file) {
    (this._file, this._source, this._export) = (file, JavaRunnerTests.Source(file), "PatternSwitch.sign");
    this._signature = JavaSignatures.Derive([this._source], this._export, 1).Signature;
    Assert.That(this._source, Does.Contain("case Integer i when"));
  }

  [When(@"^Compile runs at level (\d+)$")]
  public void CompileAt(int release) => this._compiled = this.Runner().Compile(this.Input(release));

  [Then(@"^it fails with (PLY\d{4}) and (PLY\d{4}) carrying " + StepText.Quoted + "$")]
  public void CompileFails(string build, string rejection, string key) {
    Assert.That(this._compiled!.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { build, rejection }));
    Assert.That(this._compiled.Diagnostics[1].Message, Does.Contain(key));
  }

  [Then(@"^Compile at level (\d+) succeeds$")]
  public void CompileSucceeds(int release) {
    var compiled = this.Runner().Compile(this.Input(release));
    Assert.That(compiled.Outcome, Is.EqualTo(RunOutcome.Completed), () => string.Join("\n", compiled.Diagnostics));
  }

  [Given(@"^the fixture ""([\w.]+)"" with the static method ""(\w+)\(\)"" whose body is " + StepText.Quoted + "$")]
  public void EndlessFixture(string file, string method, string body) {
    (this._file, this._source) = (file, JavaRunnerTests.Source(file));
    static string Compact(string text) => new([.. text.Where(character => !char.IsWhiteSpace(character))]);
    Assert.That(Compact(this._source), Does.Contain(Compact($"static void {method}() {{ {body} }}")));
  }

  [Then(@"^it fails with the time-limit diagnostic (PLY\d{4}) of the sandbox$")]
  public void TimedOut(string code) => Assert.That(this._failure!.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code));

  [Then("^no result is marked verified$")]
  public void NothingVerified() => Assert.That(this._outcomes, Is.Null);

  [Given(@"^the project ""(\w+)"" with two passing and one failing JUnit 5 test$")]
  public void Project(string folder) {
    this._project = Path.Combine(JavaRunnerTests.Fixtures, folder);
    Assert.That(File.ReadAllText(Path.Combine(this._project, "src", "test", "java", "demo", "CalcTest.java")), Does.Contain("@Test").And.Contain("fails on purpose"));
  }

  [When(@"^RunTests runs at level (\d+)$")]
  public void RunTests(int release) {
    _ = this.Runner(null, JavaRunner.JUnit);
    this._tests = JavaRunnerTests.Runner(this._workspace.FullName, release: release).RunTests(this._project);
  }

  [Then(@"^the test report lists (\d+) passed and (\d+) failed test with the failing test's display name$")]
  public void TestCounts(int passed, int failed) {
    Assert.That((this._tests!.Passed, this._tests.Failed), Is.EqualTo((passed, failed)));
    Assert.That(this._tests.Failures.Single().Name, Is.EqualTo("fails on purpose"));
  }

  [GeneratedRegex(@"\(([^)]*)\)", RegexOptions.CultureInvariant)]
  private static partial Regex Tuple();

}
