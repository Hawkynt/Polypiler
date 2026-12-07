using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Permutation.Model;
using Polypiler.Permutation.Networks;
using Polypiler.Permutation.Primitives;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tooling.Corpus;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Permutation;

/// <summary>
/// The steps of <c>tests/features/permutation/perm-prim-shift.feature</c>. The primitive runs in process;
/// BitPerm's own <c>shl</c> and <c>shr</c> blocks run through <c>tooling/bitperm/shift-routings.mjs</c> in
/// a real <c>node</c>, on the pinned page that the real <c>polypiler-tooling corpus import</c> puts into
/// the scenario's workspace.
/// </summary>
[Binding, Scope(Feature = "Shift and mask primitive")]
public sealed class PermPrimShiftSteps(ScenarioWorkspace workspace, CommandLog log) {

  private const string Repository = "Hawkynt/Hawkynt.github.io";
  private const string Pin = "b3a8a8e92cbca83475986391c3cac56f0b185d29";

  private BitMapping? _mapping;
  private string _costs = "bitperm-modern";
  private List<PrimitiveCandidate> _candidates = [];
  private string _derived = "";

  private static string RepositoryFile(string path) => Path.Combine(PrototypeFixture.RepositoryRoot, path.Replace('/', Path.DirectorySeparatorChar));

  private static BigInteger Hex(string text) => BigInteger.Parse("0" + text.Trim()[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  private static List<PrimitiveCandidate> Propose(BitMapping mapping, string costs)
    => [.. new ShiftMaskPrimitive().FindRoutings(new RoutingProblem(mapping, (BigInteger.One << mapping.OutputWidth) - 1,
      PrimitiveCostTable.Load(RepositoryFile($"spec/permutations/costs/{costs}.yaml"))))];

  /// <summary>The term's network over the mapping's input.</summary>
  private BitOperationNetwork Term(PrimitiveCandidate candidate) {
    var builder = new NetworkBuilder(this._mapping!.InputWidth);
    return builder.Build(candidate.Emit(builder));
  }

  /// <summary>A value of a network as one nested expression, such as <c>ShiftLeft(And(v0, 0x0F), 4)</c>.</summary>
  private static string Expression(BitOperationNetwork network, int value) {
    if (value == 0)
      return "v0";

    var step = network.Steps[value - 1];
    var parts = step.Operands.Select(operand => Expression(network, operand)).ToList();
    if (step.Immediate is not null)
      parts.Add(step.Immediate.ToString()!);
    return $"{step.Op}({string.Join(", ", parts)})";
  }

  private PrimitiveCandidate Named(string description) => this._candidates.Single(candidate => candidate.Description == description);

  /// <summary>A mapping, every output still to route, under a cost table.</summary>
  [Given("^the mapping " + StepText.Quoted + " with all source entries remaining and the cost table " + StepText.Quoted + "$")]
  public void MappingAndCosts(string mapping, string costs) {
    this._mapping = BitMapping.Parse(mapping);
    this._costs = costs;
  }

  /// <summary>A mapping, every output still to route, under <c>bitperm-modern</c>.</summary>
  [Given("^the mapping " + StepText.Quoted + "$")]
  public void Mapping(string mapping) => this._mapping = BitMapping.Parse(mapping);

  /// <summary>Asks the primitive for its candidates.</summary>
  [When("^the shift primitive proposes candidates$")]
  public void ProposeCandidates() => this._candidates = Propose(this._mapping!, this._costs);

  /// <summary>Exactly one candidate, with its routed bits and cost.</summary>
  [Then("^there is exactly one candidate: " + StepText.Quoted + " with Routed (0x[0-9A-Fa-f]+) and cost ([0-9]+)$")]
  public void ExactlyOne(string description, string routed, long cost) {
    Assert.That(this._candidates.Select(candidate => candidate.Description), Is.EqualTo(new[] { description }));
    Assert.That((this._candidates[0].Routed, this._candidates[0].Cost), Is.EqualTo((Hex(routed), cost)));
  }

  /// <summary>The single candidate's term as an expression, and its value on one input.</summary>
  [Then("^its term " + StepText.Quoted + " evaluates (0x[0-9A-Fa-f]+) to (0x[0-9A-Fa-f]+)$")]
  public void TermEvaluates(string term, string input, string output) {
    var network = this.Term(this._candidates.Single());
    Assert.That(Expression(network, network.Result), Is.EqualTo(term));
    Assert.That(NetworkEvaluator.Evaluate(network, Hex(input)), Is.EqualTo(Hex(output)));
  }

  /// <summary>The candidates of one direction, by amount and routed bits.</summary>
  [Then("^the (left|right) candidates are amounts ([0-9, ]+) with Routed ([0-9A-Fa-fx, ]+)$")]
  public void Direction(string direction, string amounts, string routed) {
    var expected = amounts.Split(',').Zip(routed.Split(','), (amount, bits) => $"{direction} {amount.Trim()} {NetworkText.Hex(Hex(bits))}");
    var actual = this._candidates.Where(candidate => candidate.Description.StartsWith(direction + " ", StringComparison.Ordinal))
      .Select(candidate => $"{candidate.Description} {NetworkText.Hex(candidate.Routed)}");
    Assert.That(actual, Is.EqualTo(expected));
  }

  /// <summary>The single candidate with its routed bits, cost and term.</summary>
  [Then("^the only candidate is " + StepText.Quoted + " with Routed (0x[0-9A-Fa-f]+), cost ([0-9]+) and term " + StepText.Quoted + "$")]
  public void OnlyCandidate(string description, string routed, long cost, string term) {
    this.ExactlyOne(description, routed, cost);
    var network = this.Term(this._candidates[0]);
    Assert.That(Expression(network, network.Result), Is.EqualTo(term));
  }

  /// <summary>No candidate routes a mask.</summary>
  [Then("^no candidate has Routed (0x[0-9A-Fa-f]+)$")]
  public void NoneRoutes(string routed) => Assert.That(this._candidates.Select(candidate => candidate.Routed), Has.None.EqualTo(Hex(routed)));

  /// <summary>Exactly two candidates, each with its routed bits.</summary>
  [Then("^the candidates are " + StepText.Quoted + " with Routed (0x[0-9A-Fa-f]+) and " + StepText.Quoted + " with Routed (0x[0-9A-Fa-f]+)$")]
  public void TwoCandidates(string first, string firstRouted, string second, string secondRouted) {
    Assert.That(this._candidates.Select(candidate => candidate.Description), Is.EqualTo(new[] { first, second }));
    Assert.That((this.Named(first).Routed, this.Named(second).Routed), Is.EqualTo((Hex(firstRouted), Hex(secondRouted))));
  }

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

  /// <summary>Runs <c>tooling/bitperm/shift-routings.mjs</c> on the page and the route maps.</summary>
  [When("^its shl and shr findRoutings run under node on the 19 test route maps of " + StepText.Quoted + "$")]
  public void RunBlocks(string routeMaps) {
    var result = this.Node(RepositoryFile("tooling/bitperm/shift-routings.mjs"), "--page", this.Page, "--routemaps", RepositoryFile(routeMaps));
    Assert.That(result.ExitCode, Is.Zero, result.Stderr);
    this._derived = result.Stdout;
    using var document = JsonDocument.Parse(this._derived);
    Assert.That(document.RootElement.GetProperty("routings").EnumerateObject().Count(), Is.EqualTo(19));
  }

  /// <summary>The captured routings the unit tests use are the ones the page gives.</summary>
  [Then("^they agree with " + StepText.Quoted + "$")]
  public void Agree(string path) => Assert.That(File.ReadAllText(RepositoryFile(path)).ReplaceLineEndings("\n"), Is.EqualTo(this._derived));

  /// <summary>The primitive's left and right candidates for each mapping are the page's.</summary>
  [Then("^the shift primitive offers exactly those left and right candidates for the same 19 mappings$")]
  public void PrimitiveAgrees() {
    using var document = JsonDocument.Parse(this._derived);
    var differences = new List<string>();
    foreach (var routing in document.RootElement.GetProperty("routings").EnumerateObject()) {
      using var stream = File.OpenRead(RepositoryFile($"tests/fixtures/bitperm/mappings/{routing.Name}.json"));
      var expected = new[] { "left", "right" }.SelectMany(side => routing.Value.GetProperty(side).EnumerateArray()
        .Select(found => $"{side} {found.GetProperty("amount").GetInt32().ToString(CultureInfo.InvariantCulture)} {NetworkText.Hex(Hex(found.GetProperty("routed").GetString()!))}"));
      var actual = Propose(BitPermState.Read(stream, routing.Name), "bitperm-modern").Where(candidate => candidate.Description != "mask")
        .Select(candidate => $"{candidate.Description} {NetworkText.Hex(candidate.Routed)}");
      if (!actual.SequenceEqual(expected))
        differences.Add($"{routing.Name}: [{string.Join("; ", actual)}] against [{string.Join("; ", expected)}]");
    }

    Assert.That(differences, Is.Empty);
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
      Assert.Fail($"node is required to run BitPerm's shift blocks but could not be started: {exception.Message}");
      throw;
    }
  }

}
