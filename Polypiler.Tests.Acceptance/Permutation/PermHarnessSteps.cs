using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tooling.Corpus;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Permutation;

/// <summary>
/// The steps of <c>tests/features/permutation/perm-harness.feature</c> (#266): BitPerm's own test suite,
/// <c>runBuildingBlockTests()</c> of the pinned page, run unmodified by <c>tooling/bitperm/run-tests.mjs</c>
/// in a real <c>node</c>, and the audit of what its tests assert. The page is imported into the
/// scenario's workspace by the real <c>polypiler-tooling corpus import</c>, as for the exporter; in a
/// command line, <c>tooling/bitperm/run-tests.mjs</c> and <c>tests/fixtures/bitperm-audit/audit.json</c> stand
/// for the repository's files and <c>&lt;page&gt;</c> for the imported page.
/// </summary>
[Binding, Scope(Feature = "BitPerm's own tests run in CI with an audited count")]
public sealed class PermHarnessSteps(ScenarioWorkspace workspace, CommandLog log) {

  private const string Repository = "Hawkynt/Hawkynt.github.io";
  private const string Pin = "b3a8a8e92cbca83475986391c3cac56f0b185d29";
  private const string Runner = "tooling/bitperm/run-tests.mjs";
  private const string Audit = "tests/fixtures/bitperm-audit/audit.json";

  private static readonly string _root = PrototypeFixture.RepositoryRoot;

  private string? _page;
  private string? _audit;
  private JsonNode? _document;

  private static string RepositoryFile(string path) => Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar));

  /// <summary>Imports the page into the workspace with the repository's manifest and lock, once per scenario.</summary>
  private string Page() {
    if (this._page is not null)
      return this._page;

    workspace.Copy(RepositoryFile(CorpusManifest.RepositoryPath), CorpusManifest.RepositoryPath);
    workspace.Copy(RepositoryFile(CorpusLock.RepositoryPath), CorpusLock.RepositoryPath);
    var import = Toolchain.Tooling(workspace.Path, "corpus", "import", "--fixture", "bitperm.page", "--source", CorpusSteps.Checkout);
    Assert.That(import.ExitCode, Is.Zero, import.Output);
    this._page = CorpusImporter.FilePath(workspace.Path, Repository, Pin, "BitPerm/index.html");
    Assert.That(File.Exists(this._page), Is.True, this._page);
    return this._page;
  }

  /// <summary>Runs <c>node</c> in the workspace and logs what it did.</summary>
  private CommandResult Node(params string[] arguments) {
    var start = new ProcessStartInfo("node") {
      WorkingDirectory = workspace.Path,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      // node writes UTF-8 ("✗"); the console code page of a Windows runner is not.
      StandardOutputEncoding = Encoding.UTF8,
      StandardErrorEncoding = Encoding.UTF8,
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
      Assert.Fail($"node is required to run BitPerm's tests but could not be started: {exception.Message}");
      throw;
    }
  }

  /// <summary>Makes sure the page is imported.</summary>
  [Given("^the pinned BitPerm page from the corpus$")]
  public void PinnedPage() => this.Page();

  /// <summary>Runs a <c>node</c> command line, with the runner, the audit and <c>&lt;page&gt;</c> resolved.</summary>
  [When(@"^I run the test runner as ""node (.*)""$")]
  public void RunNode(string line) {
    var arguments = CommandLine.Split(line).Select(word => word switch {
      Runner or Audit => RepositoryFile(word),
      "<page>" => this.Page(),
      _ => word
    });
    this.Node([.. arguments]);
  }

  /// <summary>Runs the runner on the page of the workspace.</summary>
  [When("^I run the runner on it$")]
  public void RunOnIt() => this.Node(RepositoryFile(Runner), "--page", this._page!);

  /// <summary>Runs the runner on the pinned page with the audit of the workspace.</summary>
  [When("^I run the runner on the pinned page with that audit$")]
  public void RunWithAudit() => this.Node(RepositoryFile(Runner), "--page", this.Page(), "--audit", this._audit!);

  /// <summary>Reads a JSON file of the repository.</summary>
  [Given("^" + StepText.Quoted + "$")]
  public void TheFile(string path) => this._document = JsonNode.Parse(File.ReadAllText(RepositoryFile(path)));

  /// <summary>Counts the tests of the audit in one class.</summary>
  [Then(@"^(\d+) tests are classified " + StepText.Quoted + "$")]
  public void ClassifiedAs(int count, string name) => this.CountClassified(count, [name]);

  /// <summary>Counts the tests of the audit in either of two classes.</summary>
  [Then(@"^(\d+) tests are classified " + StepText.Quoted + " or " + StepText.Quoted + "$")]
  public void ClassifiedAsEither(int count, string first, string second) => this.CountClassified(count, [first, second]);

  private void CountClassified(int count, string[] classes)
    => Assert.That(this._document!["tests"]!.AsArray().Count(entry => classes.Contains((string)entry!["class"]!)), Is.EqualTo(count));

  /// <summary>Checks the class of one test of the audit.</summary>
  [Then("^the test " + StepText.Quoted + " is classified " + StepText.Quoted + "$")]
  public void TestClass(string name, string expected)
    => Assert.That((string?)this._document!["tests"]!.AsArray().Single(entry => (string?)entry!["name"] == name)!["class"], Is.EqualTo(expected));

  /// <summary>Copies the page into the workspace with the expected value of one assertion changed.</summary>
  [Given("^a copy of the page in which " + StepText.Quoted + " expects (.+)$")]
  public void PageWithExpectation(string assertion, string expected) {
    var text = File.ReadAllText(this.Page());
    Assert.That(text.Split(assertion).Length, Is.EqualTo(2), assertion);
    var at = assertion.LastIndexOf(", ", StringComparison.Ordinal);
    var changed = $"{assertion[..at]}, {expected})";
    this._page = workspace.Write("changed/index.html", text.Replace(assertion, changed, StringComparison.Ordinal));
  }

  /// <summary>Copies the page into the workspace without the last <c>test(…)</c> call of the suite.</summary>
  [Given("^a copy of the page with the last test removed$")]
  public void PageWithoutLastTest() {
    var lines = File.ReadAllLines(this.Page()).ToList();
    var results = lines.FindIndex(line => line.Trim() == "// Print results");
    var first = lines.FindLastIndex(results, line => line.StartsWith("    test(", StringComparison.Ordinal));
    var last = lines.FindIndex(first, line => line == "    });");
    Assert.That((first, last), Is.Not.EqualTo((-1, -1)));
    lines.RemoveRange(first, last - first + 1);
    this._page = workspace.Write("changed/index.html", string.Join('\n', lines));
  }

  /// <summary>Copies the audit into the workspace without one test.</summary>
  [Given(@"^a copy of the audit without test (\d+)$")]
  public void AuditWithout(int index) {
    var audit = JsonNode.Parse(File.ReadAllText(RepositoryFile(Audit)))!;
    var tests = audit["tests"]!.AsArray();
    tests.Remove(tests.Single(entry => (int)entry!["index"]! == index));
    this._audit = workspace.Write("audit.json", audit.ToJsonString());
  }

  /// <summary>Checks the count, the verdicts and the section sizes of the runner's JSON result.</summary>
  [Then("^" + StepText.Quoted + @" lists (\d+) tests, all passed, in sections of (.+)$")]
  public void JsonSections(string path, int count, string sizes) {
    this._document = JsonNode.Parse(File.ReadAllText(workspace.Resolve(path)));
    var tests = this._document!["tests"]!.AsArray();
    var expected = sizes.Replace(" and ", ", ", StringComparison.Ordinal).Split(", ").Select(int.Parse).ToArray();
    var actual = new List<int>();
    string? section = null;
    foreach (var test in tests) {
      if (actual.Count == 0 || (string?)test!["section"] != section)
        actual.Add(0);
      section = (string?)test!["section"];
      ++actual[^1];
    }
    Assert.Multiple(() => {
      Assert.That(((int)this._document["total"]!, (int)this._document["passed"]!, (int)this._document["failed"]!), Is.EqualTo((count, count, 0)));
      Assert.That(tests.Select(test => (string?)test!["status"]), Is.All.EqualTo("PASS"));
      Assert.That(tests.Select(test => (string?)test!["section"]), Is.All.Not.Null);
      Assert.That(actual, Is.EqualTo(expected));
    });
  }

  /// <summary>Checks the name of the first and of the last test of the runner's JSON result.</summary>
  [Then("^test 1 of " + StepText.Quoted + " is " + StepText.Quoted + @" and test (\d+) is " + StepText.Quoted + "$")]
  public void FirstAndLast(string path, string first, int index, string last) {
    var tests = JsonNode.Parse(File.ReadAllText(workspace.Resolve(path)))!["tests"]!.AsArray();
    Assert.That(((string?)tests[0]!["name"], (int)tests[^1]!["index"]!, (string?)tests[^1]!["name"]), Is.EqualTo((first, index, last)));
  }

}
