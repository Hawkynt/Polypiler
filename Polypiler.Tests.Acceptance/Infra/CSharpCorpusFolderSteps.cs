using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tests.Tooling.Corpus;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Corpus;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/infra-corpus-csharp-folders.feature</c> (#4572): the verb
/// <c>corpus csharp</c> on a whole folder, with the real polypiler and the real toolchains.
/// </summary>
[Binding, Scope(Feature = "Whole folders of the C# corpus are held against the original run by dotnet")]
public sealed class CSharpCorpusFolderSteps(ScenarioWorkspace workspace) {

  private string _root = "";
  private string _folder = "";
  private string _target = "";
  private int _exitCode;
  private string _output = "";
  private string _error = "";

  /// <summary>Puts the mini corpus into the workspace.</summary>
  [Given("^the C# corpus of " + StepText.Quoted + "$")]
  public void Corpus(string folder) {
    Assert.That(folder, Is.EqualTo(CSharpMiniCorpus.Fixture));
    CSharpMiniCorpus.Create(workspace.Path);
    this._root = workspace.Path;
  }

  /// <summary>Takes the corpus of the repository, which the job layer-corpus of ci.yml imports.</summary>
  [Given("^the pinned C# corpus$")]
  public void PinnedCorpus() => this._root = PrototypeFixture.RepositoryRoot;

  /// <summary>Adds a file with state of a thread, which the C# frontend has no meaning for.</summary>
  [Given("^the folder " + StepText.Quoted + " is recorded as " + StepText.Quoted + " on " + StepText.Quoted + " and holds a file that is refused$")]
  public void Breaks(string folder, string state, string target) {
    Assert.That(CSharpCorpusList.Load(this._root).Folders!.Single(entry => entry.Id == folder).States![target], Is.EqualTo(state));
    var beside = Directory.EnumerateFiles(this._root, "RunCodec.cs", SearchOption.AllDirectories).Single();
    File.WriteAllText(Path.Combine(Path.GetDirectoryName(beside)!, "Counter.cs"), "namespace Mini.Corpus.Folder;\n\npublic static class Counter {\n\n  [ThreadStatic]\n  private static uint _count;\n\n  public static uint Next(byte step) => _count += step;\n\n}\n");
  }

  /// <summary>Runs <c>corpus csharp</c> for one folder and the targets between the commas.</summary>
  [When("^the folder entry " + StepText.Quoted + " runs for " + StepText.Quoted + "$")]
  public void RunsFor(string folder, string target) {
    (this._folder, this._target) = (folder, target);
    using var output = new StringWriter();
    using var error = new StringWriter();
    this._exitCode = new CorpusCommand(new GitProcess(), this._root).Run(
      [CSharpCorpusCommand.Verb, folder, "--targets", target, "--work", workspace.Resolve("work"), "--polypiler", CSharpCorpusSteps.Polypiler()[^1]], output, error);
    (this._output, this._error) = (output.ToString(), error.ToString());
  }

  /// <summary>Every case ran and gave the original's result, and the list says so.</summary>
  [Then("^every generated input gives the same bytes as the original$")]
  public void Agrees() {
    Assert.That(this._exitCode, Is.Zero, this._error);
    Assert.That(this._output, Does.Match(@$"^{this._folder}: (\d+) cases, \d+ published; {string.Join("; ", this._target.Split(',').Select(target => @$"{target} \1 / \1 pass"))}\r?\n$"));
  }

  [Then("^the exit code is not 0$")]
  public void Fails() => Assert.That(this._exitCode, Is.Not.Zero);

  /// <summary>What the command wrote to standard error.</summary>
  [Then("^the error names " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void ErrorNames(string first, string second) => Assert.That(this._error, Does.Contain(first).And.Contain(second));

}
