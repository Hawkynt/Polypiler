using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tests.Architecture;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/infra-modules.feature</c>, through the rule engine
/// <c>DependencyDirectionTests</c> holds to the module issue. The expected projects are the table of
/// the module issue, written from PRD §5.1 by hand — never derived from the rule file or from the
/// references that happen to exist.
/// </summary>
[Binding, Scope(Feature = "Module projects and dependency direction")]
public sealed class ModulesSteps {

  private const string Rules = "tooling/ci/module-rules.yaml";

  /// <summary>The projects the module issue names.</summary>
  private static readonly string[] _named = [
    "Polypiler.Base", "Polypiler.Catalog", "Polypiler.Cli", "Polypiler.Core", "Polypiler.Core.Analysis",
    "Polypiler.Core.Backends.CSharp", "Polypiler.Core.Backends.JavaScript", "Polypiler.Core.BinaryFormats",
    "Polypiler.Core.Frontends.CSharp", "Polypiler.Core.Frontends.JavaScript", "Polypiler.Core.IR", "Polypiler.Core.Legalize",
    "Polypiler.Core.MachineSemantics", "Polypiler.Core.Optimize", "Polypiler.Core.Recognize", "Polypiler.Core.Recovery",
    "Polypiler.Core.Types", "Polypiler.Core.Verification", "Polypiler.Interop", "Polypiler.Permutation", "Polypiler.Tooling"
  ];

  /// <summary>The test and benchmark projects, which the issue does not count among its modules; <c>Polypiler.Benchmarks</c> came with the benchmark harness (#27).</summary>
  /// <summary>The projects of the languages added after the module issue, each a frontend or a backend of its own.</summary>
  private static readonly string[] _languages = [
    "Polypiler.Core.Backends.Batch",
    "Polypiler.Core.Backends.Cpp",
    "Polypiler.Core.Backends.DosCom",
    "Polypiler.Core.Backends.Go",
    "Polypiler.Core.Backends.Jvm",
    "Polypiler.Core.Backends.Kotlin",
    "Polypiler.Core.Backends.Mos6502",
    "Polypiler.Core.Backends.Msil",
    "Polypiler.Core.Backends.Perl",
    "Polypiler.Core.Backends.PowerBasic",
    "Polypiler.Core.Backends.Python",
    "Polypiler.Core.Backends.Rust",
    "Polypiler.Core.Backends.VBScript",
    "Polypiler.Core.Backends.VisualBasic",
    "Polypiler.Core.Frontends.AArch64",
    "Polypiler.Core.Frontends.Arm32",
    "Polypiler.Core.Frontends.Batch",
    "Polypiler.Core.Frontends.C",
    "Polypiler.Core.Frontends.Cpp",
    "Polypiler.Core.Frontends.Elf",
    "Polypiler.Core.Frontends.Go",
    "Polypiler.Core.Frontends.Java",
    "Polypiler.Core.Frontends.Jvm",
    "Polypiler.Core.Frontends.Kotlin",
    "Polypiler.Core.Frontends.Msil",
    "Polypiler.Core.Frontends.Perl",
    "Polypiler.Core.Frontends.PowerBasic",
    "Polypiler.Core.Frontends.Python",
    "Polypiler.Core.Frontends.Rust",
    "Polypiler.Core.Frontends.VBScript",
    "Polypiler.Core.Frontends.VisualBasic",
    "Polypiler.Core.Frontends.X86",
    "Polypiler.Core.Frontends.X86.Asm"
  ];

  /// <summary>The projects added after the module issue that the frontends share: the runtime of the generated parsers and the source generator that writes them (ADR 1000) and the classic Visual Basic both Visual Basic frontends lower with (#1633).</summary>
  private static readonly string[] _shared = ["Polypiler.Core.Languages.VisualBasic", "Polypiler.Core.Syntax", "Polypiler.Core.Syntax.Generator"];

  /// <summary>The levels of the IR added after the module issue as projects of their own: the data-flow IR (ADR 0015, ADR 0100, #2206).</summary>
  private static readonly string[] _levels = ["Polypiler.Core.DataFlow"];

  private static readonly string[] _tests = ["Polypiler.Benchmarks", "Polypiler.Tests", "Polypiler.Tests.Acceptance", "Polypiler.Tests.Generator", "Polypiler.Tests.Probe"];

  private static readonly string _root = PrototypeFixture.RepositoryRoot;

  private readonly List<ProjectFile> _projects = [];
  private ModuleRules _rules = ModuleRules.Load(Path.Combine(_root, Rules));
  private IReadOnlyList<RuleViolation> _violations = [];
  private string? _tree;
  private CancellationTokenSource? _stopWriter;
  private Task? _writer;
  private readonly List<IReadOnlyList<ProjectFile>> _reads = [];

  /// <summary>Stops the writer and removes the temporary tree of the scenario.</summary>
  [AfterScenario]
  public void RemoveTree() {
    this._stopWriter?.Cancel();
    this._writer?.GetAwaiter().GetResult();
    this._stopWriter?.Dispose();
    if (this._tree is not null && Directory.Exists(this._tree))
      Directory.Delete(this._tree, true);
  }

  /// <summary>Creates a temporary tree, outside the repository, whose root holds one project without references.</summary>
  [Given("^a tree with the project " + StepText.Quoted + "$")]
  public void TreeWithProject(string name) {
    this._tree = Path.Combine(Path.GetTempPath(), "polypiler-modules-" + Path.GetRandomFileName());
    WriteProject(this._tree, name, []);
  }

  /// <summary>Writes a project into a directory of the tree, referencing a project at the tree's root.</summary>
  [Given("^under " + StepText.Quoted + " of that tree a project " + StepText.Quoted + " that references " + StepText.Quoted + "$")]
  public void ProjectUnderDirectory(string directory, string name, string reference) {
    var folder = Path.Combine(this.Tree, directory);
    WriteProject(folder, name, [Path.GetRelativePath(folder, Path.Combine(this.Tree, reference + ".csproj"))]);
  }

  /// <summary>Reads every project file of the tree.</summary>
  [Given("^every " + StepText.Quoted + " under that tree$")]
  public void EveryProjectOfTheTree(string pattern) {
    Assert.That(pattern, Is.EqualTo("*.csproj"));
    this._projects.AddRange(ProjectFile.Discover(this.Tree));
  }

  /// <summary>Starts a writer that creates and deletes nested directories, the way the command-line scenarios leave and clean their evidence.</summary>
  [Given("^a writer that keeps creating and deleting directories under " + StepText.Quoted + " and " + StepText.Quoted + " of that tree$")]
  public void Writer(string first, string second) {
    var tree = this.Tree;
    this._stopWriter = new CancellationTokenSource();
    var stop = this._stopWriter.Token;
    this._writer = Task.Run(() => {
      for (var round = 0; !stop.IsCancellationRequested; ++round)
        foreach (var parent in new[] { first, second }) {
          var run = Path.Combine(tree, parent, "run-" + round);
          Directory.CreateDirectory(Path.Combine(run, "step"));
          Directory.Delete(run, true);
        }
    });
  }

  /// <summary>Reads the project files of the tree several times while the writer runs.</summary>
  [When(@"^every " + StepText.Quoted + @" under that tree is read (\d+) times$")]
  public void ReadRepeatedly(string pattern, int times) {
    Assert.That(pattern, Is.EqualTo("*.csproj"));
    for (var read = 0; read < times; ++read)
      this._reads.Add(ProjectFile.Discover(this.Tree));
  }

  /// <summary>Every read found the one project and nothing else.</summary>
  [Then("^every read finds exactly the project " + StepText.Quoted + "$")]
  public void EveryReadFinds(string name) {
    Assert.That(this._reads, Is.Not.Empty);
    Assert.That(this._reads.Select(projects => string.Join(",", projects.Select(project => project.Name))), Has.All.EqualTo(name));
  }

  /// <summary>The number of violations, each one a reference that breaks a layer rule.</summary>
  [Then(@"^(\d+) violations are reported$")]
  public void ViolationsAreReported(int count) {
    Assert.That(this._violations, Has.Count.EqualTo(count));
    Assert.That(this._violations.Select(violation => violation.Message), Has.All.StartWith(ModuleRules.Code + ": "));
  }

  private string Tree => this._tree ?? throw new InvalidOperationException("No tree: the scenario has no \"a tree with the project\" step.");

  private static void WriteProject(string directory, string name, string[] references) {
    Directory.CreateDirectory(directory);
    var items = string.Concat(references.Select(reference => $"<ProjectReference Include=\"{reference}\" />"));
    File.WriteAllText(Path.Combine(directory, name + ".csproj"), $"<Project><ItemGroup>{items}</ItemGroup></Project>");
  }

  /// <summary>Loads a rule file of the repository.</summary>
  [Given("^the rule file " + StepText.Quoted + "$")]
  public void RuleFile(string path) => this._rules = ModuleRules.Load(Path.Combine(_root, path));

  /// <summary>Reads every project file of the repository.</summary>
  [Given("^every " + StepText.Quoted + " under the repository root$")]
  public void EveryProject(string pattern) {
    Assert.That(pattern, Is.EqualTo("*.csproj"));
    this._projects.AddRange(ProjectFile.Discover(_root));
  }

  /// <summary>Takes a project with one reference.</summary>
  [Given("^a project " + StepText.Quoted + " that references " + StepText.Quoted + "$")]
  public void ProjectReferencing(string from, string to) => this._projects.Add(new ProjectFile(from, [to]));

  /// <summary>Checks the projects against the rules.</summary>
  [When("^the dependency rules are checked$")]
  public void RulesAreChecked() => this._violations = this._rules.Check(this._projects);

  /// <summary>No reference breaks a rule, and every project is covered by the rules.</summary>
  [Then("^there are 0 violations$")]
  public void NoViolations() {
    Assert.That(this._violations.Select(violation => violation.Message), Is.Empty);
    Assert.That(this._projects.Where(project => !this._rules.Covers(project.Name)), Is.Empty);
  }

  /// <summary>The repository has exactly the projects of the issue, and the solution lists each of them.</summary>
  [Then(@"^the solution " + StepText.Quoted + @" lists each of the (\d+) projects named in this issue$")]
  public void SolutionListsTheProjects(string solution, int count) {
    Assert.That(_named, Has.Length.EqualTo(count));
    string[] all = [.. _named.Concat(_languages).Concat(_shared).Concat(_levels).Concat(_tests).Order(System.StringComparer.Ordinal)];
    Assert.That(this._projects.Select(project => project.Name), Is.EqualTo(all));
    var listed = XDocument.Load(Path.Combine(_root, solution)).Descendants("Project").Select(project => Path.GetFileNameWithoutExtension((string)project.Attribute("Path")!));
    Assert.That(listed, Is.EquivalentTo(all));
  }

  /// <summary>Exactly one reference breaks a rule, the rule of the step.</summary>
  [Then("^there is 1 violation with rule " + StepText.Quoted + "$")]
  public void OneViolationWithRule(string rule) {
    Assert.That(this._violations, Has.Count.EqualTo(1));
    Assert.That(this._violations[0].Rule, Is.EqualTo(rule));
    var project = this._projects.Single();
    Assert.That((this._violations[0].From, this._violations[0].To), Is.EqualTo((project.Name, project.References.Single())));
  }

  /// <summary>Exactly one violation.</summary>
  [Then("^there is 1 violation$")]
  public void OneViolation() => Assert.That(this._violations, Has.Count.EqualTo(1));

  /// <summary>The violation's message starts with the text of the step.</summary>
  [Then("^its message starts with " + StepText.Quoted + "$")]
  public void MessageStartsWith(string text) => Assert.That(this._violations.Single().Message, Does.StartWith(text));

  /// <summary>The violation's message is the text of the step: a project the rules do not cover.</summary>
  [Then("^its message is " + StepText.Quoted + "$")]
  public void MessageIs(string text) {
    Assert.That(this._violations.Single().Message, Is.EqualTo(text));
    Assert.That(this._violations.Single().Rule, Is.EqualTo("uncovered"));
  }

  /// <summary>One violation has the rule; the cycle closes a same-layer reference, which is reported first.</summary>
  [Then("^exactly 1 violation has rule " + StepText.Quoted + "$")]
  public void ExactlyOneHasRule(string rule) {
    Assert.That(this._violations.Count(violation => violation.Rule == rule), Is.EqualTo(1));
    Assert.That(this._violations.Select(violation => violation.Rule), Is.EqualTo(new[] { "same layer", rule }));
  }

}
