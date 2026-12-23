using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Permutation.Model;
using Polypiler.Permutation.Multiply;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tooling.Corpus;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Permutation;

/// <summary>
/// The steps of <c>tests/features/permutation/perm-mulfix.feature</c>. The forms, the landing analysis and
/// the proof run in process; BitPerm's own <c>mul.findRoutings</c> runs through
/// <c>tooling/bitperm/mul-claims.mjs</c> in a real <c>node</c>, on the pinned page that the real
/// <c>polypiler-tooling corpus import</c> puts into the scenario's workspace.
/// </summary>
[Binding, Scope(Feature = "Multiply routing is decided by exact arithmetic")]
public sealed partial class PermMulFixSteps(ScenarioWorkspace workspace, CommandLog log) {

  private const string Repository = "Hawkynt/Hawkynt.github.io";
  private const string Pin = "b3a8a8e92cbca83475986391c3cac56f0b185d29";

  private MultiplyForm? _form;
  private BitMapping? _claim;
  private LandingMap? _landing;
  private MultiplyVerdict? _verdict;
  private string? _diagnostic;
  private List<(string Name, MultiplyForm Form, BitMapping Claim)> _claims = [];
  private List<(string Name, MultiplyVerdict Verdict)> _verdicts = [];
  private string _derived = "";

  private static string RepositoryFile(string path) => Path.Combine(PrototypeFixture.RepositoryRoot, path.Replace('/', Path.DirectorySeparatorChar));

  private static BigInteger Hex(string text) => BigInteger.Parse("0" + text.Trim()[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  private static BigInteger All(int width) => (BigInteger.One << width) - 1;

  /// <summary>A form <c>(x &amp; m) * k</c> at a width.</summary>
  [Given("^the form " + StepText.Quoted + " at ([0-9]+) bit$")]
  public void Form(string form, int width) {
    var match = FormText().Match(form);
    Assert.That(match.Success, Is.True, form);
    this._form = new MultiplyForm(width, Hex(match.Groups["mask"].Value), 0, Hex(match.Groups["multiplier"].Value), 0, All(width));
  }

  /// <summary>A form and a claim, in the mapping notation or as <c>outD=inS, outD=0</c>.</summary>
  [Given("^the form " + StepText.Quoted + " at ([0-9]+) bit and the claim " + StepText.Quoted + "$")]
  public void FormAndClaim(string form, int width, string claim) {
    this.Form(form, width);
    if (claim.Contains(':', StringComparison.Ordinal)) {
      this._claim = BitMapping.Parse(claim);
      return;
    }

    var outputs = Enumerable.Repeat(BitSource.DontCare, width).ToArray();
    foreach (Match entry in ClaimEntry().Matches(claim))
      outputs[int.Parse(entry.Groups["out"].Value, CultureInfo.InvariantCulture)] = entry.Groups["in"].Success
        ? BitSource.From(int.Parse(entry.Groups["in"].Value, CultureInfo.InvariantCulture))
        : BitSource.Zero;
    this._claim = BitMapping.Create(width, outputs);
  }

  [When("^the landing is analyzed$")]
  public void Analyze() => this._landing = MultiplyLanding.Analyze(this._form!);

  [Then("^PossibleMask is (0x[0-9A-F]+) and CollisionMask is (0x[0-9A-F]+)$")]
  public void Possible(string possible, string collision) => Assert.That((this._landing!.PossibleMask, this._landing.CollisionMask), Is.EqualTo((Hex(possible), Hex(collision))));

  [Then("^CarryReachMask is (0x[0-9A-F]+) and CleanMask is (0x[0-9A-F]+)$")]
  public void Reach(string reach, string clean) => Assert.That((this._landing!.CarryReachMask, this._landing.CleanMask), Is.EqualTo((Hex(reach), Hex(clean))));

  [Then("^the exact evaluation of the form on (0x[0-9A-F]+) is (0x[0-9A-F]+)$")]
  public void Evaluation(string input, string output) => Assert.That(this._form!.Evaluate(Hex(input)), Is.EqualTo(Hex(output)));

  [When("^the routing proof runs$")]
  public void ProveClaim() => this._verdict = MultiplyRoutingProof.Prove(this._form!, this._claim!, MultiplyProofBudget.Default);

  [Then("^the verdict is Refuted at input (0x[0-9A-F]+) with actual value (0x[0-9A-F]+)$")]
  public void Refuted(string input, string actual) {
    Assert.That(this._verdict, Is.TypeOf<MultiplyVerdict.Refuted>(), this._verdict?.ToString());
    var refuted = (MultiplyVerdict.Refuted)this._verdict!;
    Assert.That((refuted.Input, refuted.Actual), Is.EqualTo((Hex(input), Hex(actual))));
  }

  [Then("^the verdict is Proved with proof class " + StepText.Quoted + "$")]
  public void Proved(string proofClass) => Assert.That(this._verdict, Is.EqualTo(new MultiplyVerdict.Proved(proofClass, 0)));

  [Then("^the exact evaluations of (0x[0-9A-F]+), (0x[0-9A-F]+), (0x[0-9A-F]+) and (0x[0-9A-F]+) are (0x[0-9A-F]+), (0x[0-9A-F]+), (0x[0-9A-F]+) and (0x[0-9A-F]+)$")]
  public void Evaluations(string a, string b, string c, string d, string ra, string rb, string rc, string rd)
    => Assert.That(new[] { a, b, c, d }.Select(input => this._form!.Evaluate(Hex(input))), Is.EqualTo(new[] { ra, rb, rc, rd }.Select(Hex)));

  [When("^a network using it is offered for verification$")]
  public void Offer() {
    var diagnostic = MultiplyRoutingProof.Diagnose(MultiplyRoutingProof.Prove(this._form!, this._claim!, MultiplyProofBudget.Default));
    this._diagnostic = diagnostic is null ? null : $"{diagnostic.Code}: {diagnostic.Message}";
  }

  [Then("^the diagnostic is " + StepText.Quoted + "$")]
  public void DiagnosticIs(string expected) => Assert.That(this._diagnostic, Is.EqualTo(expected));

  /// <summary>The claims of a <c>bitperm-claims.json</c> as forms - pre-mask all ones - and mappings.</summary>
  [Given("^the claims in " + StepText.Quoted + "$")]
  public void Claims(string path) {
    using var document = JsonDocument.Parse(File.ReadAllText(RepositoryFile(path)));
    foreach (var claim in document.RootElement.GetProperty("claims").EnumerateArray()) {
      var width = claim.GetProperty("width").GetInt32();
      var shift = claim.GetProperty("shift").GetInt32();
      var multiplier = Hex(claim.GetProperty("multiplier").GetString()!);
      var routed = Hex(claim.GetProperty("routed").GetString()!);
      var sources = claim.GetProperty("sources").EnumerateArray().Select(source => source.GetInt32()).ToArray();
      var type = claim.GetProperty("type").GetString();
      var form = type == "mul_r" ? new MultiplyForm(width, All(width), shift, multiplier, 0, routed) : new MultiplyForm(width, All(width), 0, multiplier, shift, routed);
      var outputs = Enumerable.Range(0, width).Select(output => (routed >> output).IsEven ? BitSource.DontCare : BitSource.From(sources[output])).ToArray();
      this._claims.Add(($"{claim.GetProperty("map").GetString()} {type} {shift}", form, BitMapping.Create(width, outputs)));
    }
  }

  [When("^each is put through the routing proof$")]
  public void ProveAll() => this._verdicts = [.. this._claims.Select(claim => (claim.Name, MultiplyRoutingProof.Prove(claim.Form, claim.Claim, MultiplyProofBudget.Default)))];

  [Then("^each verdict is Proved$")]
  public void AllProved() => Assert.That(this._verdicts.Where(verdict => verdict.Verdict is not MultiplyVerdict.Proved).Select(verdict => $"{verdict.Name}: {verdict.Verdict}"), Is.Empty);

  [Then("^the number of claims checked equals the number in the fixture$")]
  public void Counted() => Assert.That((this._verdicts.Count, this._claims.Count > 0), Is.EqualTo((this._claims.Count, true)));

  /// <summary>Imports the pinned page into the workspace with the repository's manifest and lock.</summary>
  [Given("^the pinned BitPerm page imported from the corpus$")]
  public void ImportPage() {
    workspace.Copy(RepositoryFile(CorpusManifest.RepositoryPath), CorpusManifest.RepositoryPath);
    workspace.Copy(RepositoryFile(CorpusLock.RepositoryPath), CorpusLock.RepositoryPath);
    var import = Toolchain.Tooling(workspace.Path, "corpus", "import", "--fixture", "bitperm.page", "--source", CorpusSteps.Checkout);
    Assert.That(import.ExitCode, Is.Zero, import.Output);
    Assert.That(File.Exists(this.Page), Is.True, this.Page);
  }

  private string Page => CorpusImporter.FilePath(workspace.Path, Repository, Pin, "BitPerm/index.html");

  [When("^its mul.findRoutings runs under node on the 8-bit test route maps of " + StepText.Quoted + "$")]
  public void RunBlock(string routeMaps) {
    var result = this.Node(RepositoryFile("tooling/bitperm/mul-claims.mjs"), "--page", this.Page, "--routemaps", RepositoryFile(routeMaps));
    Assert.That(result.ExitCode, Is.Zero, result.Stderr);
    this._derived = result.Stdout;
  }

  [Then("^it gives ([0-9]+) claims and they agree with " + StepText.Quoted + "$")]
  public void Agree(int count, string path) {
    using var document = JsonDocument.Parse(this._derived);
    Assert.That(document.RootElement.GetProperty("claims").GetArrayLength(), Is.EqualTo(count));
    Assert.That(File.ReadAllText(RepositoryFile(path)).ReplaceLineEndings("\n"), Is.EqualTo(this._derived));
  }

  /// <summary>Runs <c>node</c> in the workspace and logs what it did.</summary>
  private CommandResult Node(params string[] arguments) {
    var start = new ProcessStartInfo("node") {
      WorkingDirectory = workspace.Path,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false
    };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);

    try {
      using var process = Process.Start(start)!;
      var error = process.StandardError.ReadToEndAsync();
      var output = process.StandardOutput.ReadToEnd();
      process.WaitForExit();
      return log.Add(new CommandResult(process.ExitCode, output, error.Result));
    } catch (Win32Exception exception) {
      Assert.Fail($"node is required to run BitPerm's multiply block but could not be started: {exception.Message}");
      throw;
    }
  }

  [GeneratedRegex(@"^\(x & (?<mask>0x[0-9A-Fa-f]+)\) \* (?<multiplier>0x[0-9A-Fa-f]+)$")]
  private static partial Regex FormText();

  [GeneratedRegex(@"out(?<out>[0-9]+)=(?:in(?<in>[0-9]+)|0)")]
  private static partial Regex ClaimEntry();

}
