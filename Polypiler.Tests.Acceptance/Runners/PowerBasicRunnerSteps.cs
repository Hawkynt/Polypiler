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
using Polypiler.Tests.Acceptance.Infra.Ci;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tests.Verification.Running.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Runners;

/// <summary>The steps of <c>tests/features/infra/infra-run-pb.feature</c>, on the fixtures of <c>tests/fixtures/powerbasic/runner</c>.</summary>
[Binding, Scope(Feature = "PowerBASIC toolchain runner")]
public sealed class PowerBasicRunnerSteps : IDisposable {

  private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("polypiler-pb-steps-");
  private readonly Dictionary<string, (string File, string Source, CallSignature Signature)> _units = new(StringComparer.Ordinal);
  private readonly Counting _runner = new(new CrossLanguageRunner(RunnerTesting.Host, RunnerTesting.Toolchains));
  private string _last = "";
  private CallSignature? _signature;
  private VectorFile? _vectors;
  private ComparisonReport? _report;
  private CompileResult? _compiled;
  private RunResult? _run;
  private string _expected = "";
  private IReadOnlyList<CallOutcome> _outcomes = [];
  private readonly List<string> _images = [];
  private IReadOnlyList<Diagnostic>? _failure;

  public void Dispose() => this._workspace.Delete(true);

  /// <summary>Counts the plans it runs and the emulator runs among them.</summary>
  private sealed class Counting(ICrossLanguageRunner inner) : ICrossLanguageRunner {

    public int Plans { get; private set; }

    public int Emulations { get; private set; }

    public Task<RunResult> RunAsync(RunPlan plan, CancellationToken cancellationToken = default) {
      ++this.Plans;
      if (plan.Execute.Toolchain == PowerBasicRunner.Emulator)
        ++this.Emulations;
      return inner.RunAsync(plan, cancellationToken);
    }

  }

  private PowerBasicRunner Runner => new(this._runner, this._workspace.FullName);

  /// <summary>The signature a canonical DECLARE line states, every parameter in.</summary>
  private static CallSignature Declared(string declare) {
    var declaration = PowerBasicSignature.Parse(declare);
    return new([.. declaration.Parameters.Select(parameter => new CallParameter(parameter.Name, parameter.Image, ParameterMode.In))], declaration.Result?.Image);
  }

  private static string Procedure(string declare, string body) {
    var header = declare["DECLARE ".Length..];
    var kind = header.Split(' ')[0];
    return $"{declare}\n{header}\n  {body}\nEND {kind}\n";
  }

  private void Unit(string file, string source, CallSignature signature) {
    var export = PowerBasicSignature.Parse(source.Split('\n').First(line => line.StartsWith("DECLARE", StringComparison.Ordinal))).Name;
    this._units[export] = (file, source, signature);
    this._last = export;
  }

  private RunnerInput Input(string export, CallSignature? signature = null) {
    var (file, source, declared) = this._units[export];
    return new(PowerBasicRunnerCaseTests.Files((file, source)), export, signature ?? declared, "powerbasic/pb35", TrustLevel.Trusted);
  }

  private IReadOnlyList<CallOutcome> Execute(string export, params string[] images) {
    var input = this.Input(export, this._signature);
    var built = this.Runner.Compile(input);
    Assert.That(built.Outcome, Is.EqualTo(RunOutcome.Completed), string.Join("\n", built.Diagnostics.Select(diagnostic => $"{diagnostic}: {diagnostic.Cause}")));
    return this.Runner.ExecuteFunction(built.Directory, export, input.Signature, [.. images.Select(Convert.FromHexString)]);
  }

  [Given("^the file ([A-Z0-9]+\\.BAS) declaring " + StepText.Quoted + " with the body " + StepText.Quoted + "$")]
  public void FileWithBody(string file, string declare, string body) => this.Unit(file, Procedure(declare, body), Declared(declare));

  [Given("^the signature with the parameters a: (\\w+) and b: (\\w+) and the result (\\w+)$")]
  public void Signature(string a, string b, string result)
    => this._signature = new([new("a", ImageType.Parse(a), ParameterMode.In), new("b", ImageType.Parse(b), ParameterMode.In)], ImageType.Parse(result));

  [When("^ExecuteFunction is called for the export " + StepText.Quoted + " with the input images " + StepText.Quoted + ", " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void ExecuteThree(string export, string first, string second, string third) => this._outcomes = this.Execute(export, first, second, third);

  [When("^ExecuteFunction is called for the export " + StepText.Quoted + " with the input images " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void ExecuteTwo(string export, string first, string second) => this._outcomes = this.Execute(export, first, second);

  [Then("^call (\\d+) has the output image " + StepText.Quoted + "$")]
  public void CallImage(int index, string image) => Assert.That(NodeRunnerCaseTests.Outcome(this._outcomes[index]), Is.EqualTo(image));

  [Then("^the driver printed exactly three lines$")]
  public void ThreeLines() => Assert.That(this._outcomes, Has.Count.EqualTo(3));

  [Then("^the driver prints the lines " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void TwoLines(string first, string second) => Assert.That(this._outcomes.Select(NodeRunnerCaseTests.Outcome), Is.EqualTo(new[] { first, second }));

  [Then("^the first outcome has the trap class ([a-z-]+) and the native name " + StepText.Quoted + "$")]
  public void FirstTrap(string trap, string native)
    => Assert.That((this._outcomes[0].Trap?.ToString(), this._outcomes[0].NativeTrapName), Is.EqualTo((trap, native)));

  [Given("^the file ([A-Z0-9]+\\.BAS) declaring " + StepText.Quoted + " with the signature (.+)$")]
  public void FixtureWithSignature(string file, string declare, string signature) {
    var source = File.ReadAllText(Path.Combine(PowerBasicRunnerCaseTests.Fixtures, file));
    Assert.That(source, Does.Contain(declare + "\n"));
    this.Unit(file, source, Arrow(signature));
  }

  [Given("^the file ([A-Z0-9]+\\.BAS) declaring " + StepText.Quoted + " with the body " + StepText.Quoted + " and the signature (.+)$")]
  public void FileWithBodyAndSignature(string file, string declare, string body, string signature) => this.Unit(file, Procedure(declare, body), Arrow(signature));

  /// <summary>A signature written <c>name: type -&gt; type</c>.</summary>
  private static CallSignature Arrow(string text) {
    var arrow = text.LastIndexOf("->", StringComparison.Ordinal);
    var parameter = text[..arrow].Trim();
    var colon = parameter.IndexOf(':', StringComparison.Ordinal);
    return new([new(parameter[..colon].Trim(), ImageType.Parse(parameter[(colon + 1)..].Trim()), ParameterMode.In)], ImageType.Parse(text[(arrow + 2)..].Trim()));
  }

  [When("^ExecuteFunction is called for " + StepText.Quoted + " with the input image " + StepText.Quoted + " and for " + StepText.Quoted + " with the input image " + StepText.Quoted + "$")]
  public void ExecuteEach(string first, string firstImage, string second, string secondImage) {
    this._images.Add(NodeRunnerCaseTests.Outcome(this.Execute(first, firstImage).Single()));
    this._images.Add(NodeRunnerCaseTests.Outcome(this.Execute(second, secondImage).Single()));
  }

  [Then("^the output images are " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void OutputImages(string first, string second) => Assert.That(this._images, Is.EqualTo(new[] { first, second }));

  [Given("^the pinned program (tests/[A-Z]+\\.BAS)$")]
  public void PinnedProgram(string path) {
    this._units["main"] = (Path.GetFileName(path), Encoding.Latin1.GetString(BasicUpstream.Read(path)), new([], null));
    this._last = "main";
  }

  [When("^it is compiled and executed with the profile (powerbasic/pb3[56])$")]
  public void CompileAndExecute(string profile) {
    var built = this.Runner.Compile(this.Input(this._last) with { Profile = profile });
    Assert.That(built.Outcome, Is.EqualTo(RunOutcome.Completed));
    this._run = this.Runner.Execute(built, []);
  }

  [Then("^the captured output equals (tests/[A-Z]+\\.expected) after CR LF normalisation and stripping trailing blanks$")]
  public void CapturedOutput(string path) {
    this._expected = Encoding.Latin1.GetString(this._run!.Stdout.Span);
    Assert.That(BasicUpstream.Differences(this._expected, Encoding.Latin1.GetString(BasicUpstream.Read(path))), Is.Empty);
  }

  [Then("^its fifth line is " + StepText.Quoted + "$")]
  public void FifthLine(string line) => Assert.That(BasicUpstream.Trimmed(this._expected)[4], Is.EqualTo(line));

  [Given("^ADD16\\.BAS and a vector file whose only vector has inputHex " + StepText.Quoted + " and expectedHex " + StepText.Quoted + "$")]
  public void MismatchVectors(string input, string expected) {
    this.Unit("ADD16.BAS", File.ReadAllText(Path.Combine(PowerBasicRunnerCaseTests.Fixtures, "ADD16.BAS")), Declared("DECLARE FUNCTION Add16%(BYVAL a AS INTEGER, BYVAL b AS INTEGER)"));
    this._vectors = VectorFile.Parse($$$"""
      {"schema":1, "fixture":"runner-powerbasic/steps", "provenance":{"kind":"published","source":"PB-Compiler docs/DIALECTS.md","detail":"by hand","generatedBy":"hand"},
       "export":"Add16", "signature":{"parameters":[{"name":"a","type":"i16"},{"name":"b","type":"i16"}],"result":"i16"},
       "vectors":[{"name":"wrong","input":{"hex":"{{{input}}}"},"expected":{"hex":"{{{expected}}}"}}]}
      """, "steps.vectors.json");
  }

  [When("^RunVectors executes it$")]
  public void RunVectors() => this._report = this.Runner.RunVectors(this.Input("Add16"), this._vectors!);

  [Then("^the report fails with (PLY\\d{4}) and (PLY\\d{4}) " + StepText.Quoted + "$")]
  public void ReportFails(string compared, string detail, string message) {
    var diagnostics = PowerBasicRunner.Explain(this._report!, this._vectors!);
    Assert.That(this._report!.Verified, Is.False);
    Assert.That((diagnostics[0].Code, diagnostics[1].Code, diagnostics[1].Message), Is.EqualTo((compared, detail, message)));
  }

  [Given("^the file ([A-Z0-9]+\\.BAS) containing " + StepText.Quoted + "$")]
  public void FileContaining(string file, string text) {
    this._units["broken"] = (file, text + "\n", new([], null));
    this._last = "broken";
  }

  [When("^it is compiled$")]
  public void Compile() => this._compiled = this.Runner.Compile(this.Input(this._last));

  [Then("^the result has the outcome BuildFailed with (PLY\\d{4}) and (PLY\\d{4}) naming ([A-Z0-9]+\\.BAS) line (\\d+)$")]
  public void BuildFailed(string build, string rejection, string file, int line) {
    Assert.That((this._compiled!.Outcome, this._compiled.Diagnostics.Select(diagnostic => diagnostic.Code)), Is.EqualTo((RunOutcome.BuildFailed, new[] { build, rejection })));
    Assert.That((this._compiled.Diagnostics[1].File, this._compiled.Diagnostics[1].Line), Is.EqualTo((file, line)));
  }

  [Then("^no executable is run$")]
  public void NothingRun() => Assert.That(this._runner.Emulations, Is.Zero);

  [Given("^the file ADD16\\.BAS and a signature with the parameters a: (\\w+) and b: (\\w+) and the result (\\w+)$")]
  public void AddWithSignature(string a, string b, string result) {
    this.Unit("ADD16.BAS", File.ReadAllText(Path.Combine(PowerBasicRunnerCaseTests.Fixtures, "ADD16.BAS")), Declared("DECLARE FUNCTION Add16%(BYVAL a AS INTEGER, BYVAL b AS INTEGER)"));
    this.Signature(a, b, result);
  }

  [When("^ExecuteFunction is called for the export " + StepText.Quoted + "$")]
  public void ExecuteUnbuilt(string export) {
    var directory = Path.Combine(this._workspace.FullName, "unbuilt");
    Directory.CreateDirectory(directory);
    var (file, source, _) = this._units[export];
    File.WriteAllText(Path.Combine(directory, file), source);
    var image = new byte[this._signature!.Inputs.Sum(parameter => parameter.Type.Width)];
    this._failure = Assert.Throws<LanguageRunnerException>(() => this.Runner.ExecuteFunction(directory, export, this._signature, [image]))!.Diagnostics;
  }

  [Then("^the operation fails with (PLY\\d{4}) naming the parameter " + StepText.Quoted + "$")]
  public void FailsNaming(string code, string parameter) {
    Assert.That(this._failure!.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { code }));
    Assert.That(this._failure![0].Message, Does.Contain($"parameter '{parameter}'"));
  }

  [Then("^no program is compiled$")]
  public void NothingCompiled() => Assert.That(this._runner.Plans, Is.Zero);

}
