using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tests.Tooling.Corpus;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Corpus;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/infra-corpus-csharp-command.feature</c> (#2980): the verb
/// <c>corpus csharp</c> on the mini corpus, with the real polypiler and the real <c>dotnet</c>.
/// </summary>
[Binding, Scope(Feature = "The C# corpus is checked from the command line")]
public sealed class CSharpCorpusCommandSteps(ScenarioWorkspace workspace) {

  private const string Report = "report.md";

  private int _exitCode;
  private string _error = "";

  /// <summary>Puts the mini corpus into the workspace.</summary>
  [Given("^the C# corpus of " + StepText.Quoted + "$")]
  public void Corpus(string folder) {
    Assert.That(folder, Is.EqualTo(CSharpMiniCorpus.Fixture));
    CSharpMiniCorpus.Create(workspace.Path);
  }

  /// <summary>Runs the command in the workspace, with polypiler as the tests' configuration built it.</summary>
  [When("^I run " + StepText.Quoted + "$")]
  public void Run(string line) {
    var args = line.Split(' ').Select(word => word == Report ? workspace.Resolve(Report) : word).ToArray();
    Assert.That(args[0], Is.EqualTo(CorpusCommand.Verb));
    using var output = new StringWriter();
    using var error = new StringWriter();
    this._exitCode = new CorpusCommand(new GitProcess(), workspace.Path).Run([.. args[1..], "--polypiler", CSharpCorpusSteps.Polypiler()[^1]], output, error);
    this._error = error.ToString();
  }

  /// <summary>The exit code.</summary>
  [Then(@"^the command exits with (\d+)$")]
  public void ExitsWith(int code) => Assert.That(this._exitCode, Is.EqualTo(code), this._error);

  /// <summary>The report has a row of the entry with the result.</summary>
  [Then("^the report has the row of " + StepText.Quoted + " with " + StepText.Quoted + "$")]
  public void HasTheRow(string entry, string result)
    => Assert.That(File.ReadAllLines(workspace.Resolve(Report)).Single(row => row.StartsWith($"| `{entry}` |", StringComparison.Ordinal)), Does.Contain($"| {result} |"));

  /// <summary>What the command wrote to standard error.</summary>
  [Then("^the error names " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void ErrorNames(string code, string reason) => Assert.That(this._error, Does.Contain(code).And.Contain(reason));

}
