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
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Runners;

/// <summary>
/// The steps of <c>tests/features/infra/infra-run-cpp.feature</c>: every fixture of
/// <c>tests/fixtures/cpp/runner</c> is built by the pinned <c>gcc</c> and <c>clang</c> and run
/// through <see cref="CppRunner"/>; a scenario whose toolchains are missing is inconclusive, and fails
/// with <c>POLYPILER_REQUIRE_TOOLCHAINS=1</c>.
/// </summary>
[Binding, Scope(Feature = "Toolchain runner for C++")]
public sealed class CppRunnerSteps : IDisposable {

  private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("polypiler-cpp-steps-");
  private CppRunner? _runner;
  private string _file = "";
  private CallSignature? _signature;
  private VectorFile? _vectors;
  private ComparisonReport? _report;
  private CompileResult? _compiled;
  private IReadOnlyList<CallOutcome>? _outcomes;
  private readonly List<CallSignature> _derived = [];
  private readonly List<CallOutcome> _widened = [];
  private LanguageRunnerException? _failure;
  private CompileResult? _refusal;

  public void Dispose() => this._workspace.Delete(true);

  private CppRunner Runner {
    get {
      if (this._runner is null) {
        var require = Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable);
        new RequiresToolchainAttribute(CppRunner.Gcc).Check(require);
        new RequiresToolchainAttribute(CppRunner.Clang).Check(require);
        this._runner = CppRunnerTests.Runner(this._workspace.FullName);
      }

      return this._runner;
    }
  }

  private static byte[][] Images(params string[] hex) => [.. hex.Select(Convert.FromHexString)];

  private static string Line(CallOutcome outcome) => outcome.Trap is { } trap ? $"!{trap} {outcome.NativeTrapName}" : Convert.ToHexStringLower(outcome.Image!);

  [Given(@"^the fixture ""([\w.]+)"" whose source declares ""(.+)""$")]
  public void Fixture(string file, string declaration) {
    this._file = file;
    Assert.That(CppRunnerTests.Source(file).Replace("\n", " ", StringComparison.Ordinal), Does.Contain(declaration[..declaration.IndexOf('(')]));
  }

  [Given(@"^the signature ""(.+)""$")]
  public void TheSignature(string signature) => this._signature = CppRunnerTests.Signature(signature);

  [When(@"^ExecuteFunction is called for the export ""([\w:]+)"" with the input images ""([0-9a-f]+)"", ""([0-9a-f]+)"" and ""([0-9a-f]+)"" in standard (cpp\d\d)$")]
  public void ExecuteFunctionOnThree(string export, string first, string second, string last, string standard) => this.ExecuteFunction(export, standard, first, second, last);

  [When(@"^ExecuteFunction is called for the export ""([\w:]+)"" with the input images ""([0-9a-f]+)"" and ""([0-9a-f]+)"" in standard (cpp\d\d)$")]
  public void ExecuteFunctionOnTwo(string export, string first, string last, string standard) => this.ExecuteFunction(export, standard, first, last);

  private void ExecuteFunction(string export, string standard, params string[] images) {
    this._compiled = CppRunnerTests.Built(this.Runner, CppRunnerTests.Input(this._file, export, this._signature!, "cpp/" + standard));
    this._outcomes = this.Runner.ExecuteFunction(this._compiled.Directory, export, this._signature!, Images(images));
  }

  [Then(@"^the outcomes are the images ""([0-9a-f]+)"" and ""([0-9a-f]+)"" and the trap ""([\w-]+)"" with the native name ""(\w+)""$")]
  public void ImagesAndTrap(string first, string second, string trap, string native)
    => Assert.That(this._outcomes!.Select(Line), Is.EqualTo(new[] { first, second, $"!{trap} {native}" }));

  [Then(@"^the outcomes are the image ""([0-9a-f]+)"" and the trap ""([\w-]+)"" with the native name ""(\w+)""$")]
  public void ImageAndTrap(string image, string trap, string native)
    => Assert.That(this._outcomes!.Select(Line), Is.EqualTo(new[] { image, $"!{trap} {native}" }));

  [Then(@"^the first two outcomes are identical on gcc and clang in both configurations$")]
  public void IdenticalEverywhere() {
    Assert.That(this.Runner.LastLines, Has.Count.EqualTo(4));
    Assert.That(this.Runner.LastLines.Values.Select(lines => string.Join(",", lines.Take(2))).Distinct().Count(), Is.EqualTo(1));
  }

  [Then(@"^the driver was started once per compiler and configuration, because the trapping call is the last$")]
  public void OneStartPerBuild() => Assert.That(this.Runner.DriverStarts, Is.EqualTo(this.Runner.LastLines.Count));

  [Given(@"^the vector file ""([\w.]+)"" with the signature ""(.+)"" and the input images ""([0-9a-f]+)"", ""([0-9a-f]+)"" and ""([0-9a-f]+)"" expecting ""([0-9a-f]+)"", ""([0-9a-f]+)"" and ""([0-9a-f]+)""$")]
  public void TheVectorFile(string file, string signature, string first, string second, string third, string one, string two, string three) {
    this._vectors = VectorFile.Load(Path.Combine(CppRunnerTests.Fixtures, file));
    Assert.That(this._vectors.Signature!.ToString(), Is.EqualTo(signature));
    Assert.That(this._vectors.Vectors.Select(vector => Convert.ToHexStringLower(vector.Input)), Is.EqualTo(new[] { first, second, third }));
    Assert.That(this._vectors.Vectors.Select(vector => Convert.ToHexStringLower(vector.Expected!)), Is.EqualTo(new[] { one, two, three }));
  }

  [When(@"^RunVectors is called$")]
  public void RunVectors() => this._report = this.Runner.RunVectors(CppRunnerTests.Input(this._file, this._vectors!.Export!, this._vectors.Signature!), this._vectors);

  [Then(@"^the report lists (\d+) vectors, (\d+) passed and (\d+) mismatches$")]
  public void ReportCounts(int total, int passed, int mismatches)
    => Assert.That((this._report!.Total, this._report.Passed, this._report.Outcomes.Count(outcome => !outcome.Passed)), Is.EqualTo((total, passed, mismatches)));

  [Then(@"^the driver prints exactly the lines ""([0-9a-f]+)"" and ""(.+)""$")]
  public void DriverLines(string first, string second) => Assert.That(this.Runner.LastLines["driver-gcc-sanitize"], Is.EqualTo(new[] { first, second }));

  [Then(@"^the second outcome has the trap class ""([\w-]+)"" and the native name ""(.+)""$")]
  public void SecondOutcome(string trap, string native)
    => Assert.That((this._outcomes![1].Trap!.ToString(), this._outcomes[1].NativeTrapName), Is.EqualTo((trap, native)));

  [When(@"^Derive is called and ExecuteFunction is run with the input image ""([0-9a-f]+)"", once with CharSigned true and once with CharSigned false$")]
  public void DeriveBoth(string image) {
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [this._file] = Encoding.UTF8.GetBytes(CppRunnerTests.Source(this._file)) };
    foreach (var profile in new[] { "cpp/cpp20/signed-char", "cpp/cpp20/unsigned-char" }) {
      var signature = this.Runner.Derive(files, "widen", profile);
      var compiled = CppRunnerTests.Built(this.Runner, CppRunnerTests.Input(this._file, "widen", signature, profile));
      this._derived.Add(signature);
      this._widened.Add(this.Runner.ExecuteFunction(compiled.Directory, "widen", signature, Images(image))[0]);
    }
  }

  [Then(@"^the derived signatures are ""(.+)"" and ""(.+)""$")]
  public void DerivedSignatures(string signed, string unsigned)
    => Assert.That(this._derived.Select(signature => signature.ToString()), Is.EqualTo(new[] { signed, unsigned }));

  [Then(@"^the outcomes are the images ""([0-9a-f]+)"" and ""([0-9a-f]+)""$")]
  public void WidenedImages(string signed, string unsigned) => Assert.That(this._widened.Select(Line), Is.EqualTo(new[] { signed, unsigned }));

  [When(@"^it is compiled in standard (cpp\d\d)$")]
  public void CompileIt(string standard)
    => this._compiled = this.Runner.Compile(CppRunnerTests.Input(this._file, "conformance::add", CppRunnerTests.Signature("(a: u32 in, b: u32 in) -> u32"), "cpp/" + standard));

  [Then(@"^the outcome is BuildFailed with the diagnostics PLY0030 and PLY1491 for gcc and for clang$")]
  public void BuildFailedForBoth() {
    Assert.That(this._compiled!.Outcome, Is.EqualTo(RunOutcome.BuildFailed));
    Assert.That(this._compiled.Diagnostics.Count(diagnostic => diagnostic.Code == "PLY0030"), Is.EqualTo(2));
    Assert.That(this._compiled.Diagnostics.Where(diagnostic => diagnostic.Code == CppRunnerDiagnostics.Rejected.Code).Select(diagnostic => diagnostic.Message[..diagnostic.Message.IndexOf(' ')]),
      Is.EqualTo(new[] { CppRunner.Gcc, CppRunner.Clang }));
  }

  [Then(@"^no executable is produced$")]
  public void NoExecutable()
    => Assert.That(Directory.Exists(this._compiled!.Directory) && Directory.EnumerateFileSystemEntries(this._compiled.Directory).Any(), Is.False);

  [When(@"^ExecuteFunction is called for the export ""([\w:]+)"" with the signature ""(.+)"" and the input image ""([0-9a-f]+)""$")]
  public void ExecuteMalformed(string export, string signature, string image) {
    // The runner is resolved first, so a missing toolchain ends the scenario as inconclusive, not as the expected refusal.
    var runner = this.Runner;
    this._failure = Assert.Throws<LanguageRunnerException>(() => runner.ExecuteFunction(this._workspace.FullName, export, CppRunnerTests.Signature(signature), Images(image)));
  }

  [Then(@"^the operation fails with diagnostic (PLY\d{4})$")]
  public void FailsWith(string code) => Assert.That(this._failure!.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { code }));

  [Then(@"^calling it with the signature ""(.+)"" fails with diagnostic (PLY\d{4})$")]
  public void RefusedWith(string signature, string code) {
    this._refusal = this.Runner.Compile(CppRunnerTests.Input(this._file, "rotl32", CppRunnerTests.Signature(signature)));
    Assert.That(this._refusal.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { code }));
  }

  [Then(@"^no compiler is started in either case$")]
  public void NoCompiler() {
    Assert.That(this.Runner.DriverStarts, Is.Zero);
    Assert.That(this._refusal!.Diagnostics.Select(diagnostic => diagnostic.Code), Has.None.EqualTo("PLY0030"), "no build step ran");
    Assert.That(this._refusal.Directory, Is.Empty);
  }

}
