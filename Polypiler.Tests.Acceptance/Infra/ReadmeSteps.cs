using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tooling.Report;
using Reqnroll;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/infra-docs-readme.feature</c> (#4576): the commands of the
/// README's quick start, run by the real <c>polypiler</c> as they are printed, and the check of what the
/// README claims, run by the real <c>polypiler-tooling</c> on a copy of the README and its sources.
/// </summary>
[Binding, Scope(Feature = "The README is true")]
public sealed partial class ReadmeSteps(ScenarioWorkspace workspace) {

  private const string Readme = "README.md";

  private readonly List<(string Line, CommandResult Result)> _runs = [];
  private string _section = "";
  private CommandResult _check = null!;

  /// <summary>Puts the linked source into the workspace, which holds nothing else.</summary>
  [Given("^an empty folder with " + StepText.Quoted + ", the source the quick start links$")]
  public void EmptyFolder(string file) {
    Assert.That(ReadLf(Readme), Does.Contain($"[`{file}`]({SupportMatrixCommand.Example})"));
    workspace.Copy(Path.Combine(Root, SupportMatrixCommand.Example), file);
  }

  /// <summary>Runs every line of the shell blocks of a section; a line is words without quotes, so no shell takes part.</summary>
  [When("^the commands of the section " + StepText.Quoted + " run there$")]
  public void CommandsRun(string section) {
    this._section = Regex.Match(ReadLf(Readme), $@"(?ms)^## \S+ {Regex.Escape(section)}\n(.*?)(?=^## )").Groups[1].Value;
    var lines = ShellBlock().Matches(this._section).SelectMany(block => block.Groups[1].Value.Split('\n', StringSplitOptions.RemoveEmptyEntries)).ToList();
    Assert.That(lines, Is.Not.Empty);
    foreach (var line in lines) {
      Assert.That(line, Does.Match("^polypiler [^\"'\\\\$|<>&#]+$"), "a line of the quick start is one plain polypiler command");
      this._runs.Add((line, Toolchain.Executable(workspace.Path, line.Split(' ')[1..])));
    }
  }

  /// <summary>Every command succeeded.</summary>
  [Then("^each has exit code 0$")]
  public void EachSucceeded() => Assert.That(this._runs.Where(run => run.Result.ExitCode != 0).Select(run => $"{run.Line}: {run.Result.Output}"), Is.Empty);

  /// <summary>
  /// The printed function is the written one. The refresh after a landing writes the block, so a change of the
  /// backend may leave it behind: compared is the declaration, which the text around it is about.
  /// </summary>
  [Then("^" + StepText.Quoted + " is the Go code the section shows$")]
  public void OutputIsShown(string file) {
    var declaration = GoFunction();
    var shown = declaration.Match(this._section);
    Assert.That(shown.Success, Is.True);
    Assert.That(declaration.Match(File.ReadAllText(workspace.Resolve(file))).Value, Is.EqualTo(shown.Value));
  }

  /// <summary>Copies the README and everything its generated parts are made from.</summary>
  [Given("^a copy of the README and its sources$")]
  public void CopyOfTheSources() {
    foreach (var file in ReadmeStatus.Corpora.Select(corpus => corpus.Path).Append(Readme).Append(SupportMatrixCommand.Capabilities).Append(SupportMatrixCommand.Example)
      .Concat(Directory.GetFiles(Path.Combine(Root, SupportMatrixCommand.Directory), "*.md").Select(path => $"{SupportMatrixCommand.Directory}/{Path.GetFileName(path)}")))
      workspace.Copy(Path.Combine(Root, file), file);
  }

  /// <summary>Raises the state of a pair by hand.</summary>
  [Given("^the status shows ([a-z]+) to ([a-z]+) as " + StepText.Quoted + "$")]
  public void StatusRaised(string from, string to, string state) => this.Edit(from, to, row => row.Replace("| planned |", $"| {state} |", StringComparison.Ordinal));

  /// <summary>Raises the first count of a pair by one.</summary>
  [Given("^the status shows one more algorithm from ([a-z]+) to ([a-z]+)$")]
  public void CountRaised(string from, string to)
    => this.Edit(from, to, row => FirstCount().Replace(row, match => (int.Parse(match.Value, System.Globalization.CultureInfo.InvariantCulture) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), 1));

  /// <summary>Takes the counts of a pair away.</summary>
  [Given("^the status shows no corpus from ([a-z]+) to ([a-z]+)$")]
  public void NoCounts(string from, string to) => this.Edit(from, to, _ => $"| `{from}` | `{to}` | planned | — |");

  /// <summary>Raises the mark of a backend by hand.</summary>
  [Given("^the matrix shows the backend of (\\w+) as " + StepText.Quoted + "$")]
  public void MarkRaised(string name, string mark) => this.EditLine($"| [{name}](", row => row.Replace("| — | — |", $"| — | {mark} |", StringComparison.Ordinal));

  /// <summary>Runs the check on the copy.</summary>
  [When("^the documentation is checked$")]
  public void Checked() => this._check = this.Report("--check");

  /// <summary>Writes the generated parts of the copy.</summary>
  [When("^the README is generated$")]
  public void Generated() {
    this._check = this.Report();
    Assert.That(this._check.ExitCode, Is.Zero, this._check.Output);
  }

  /// <summary>The check refused the copy.</summary>
  [Then("^the exit code is not 0$")]
  public void Refused() => Assert.That(this._check.ExitCode, Is.Not.Zero);

  /// <summary>The check accepted the copy.</summary>
  [Then("^the check passes$")]
  public void Accepted() => Assert.That(this._check.ExitCode, Is.Zero, this._check.Output);

  /// <summary>The check says what is claimed, as <c>PLY0061</c>.</summary>
  [Then("^the check names " + StepText.Quoted + "$")]
  public void Names(string problem) => Assert.That(this._check.Output, Does.Contain("PLY0061").And.Contain(problem));

  /// <summary>The state of a pair in the copy.</summary>
  [Then("^the status shows ([a-z]+) to ([a-z]+) as " + StepText.Quoted + "$")]
  public void StatusShows(string from, string to, string state)
    => Assert.That(File.ReadAllText(workspace.Resolve(Readme)), Does.Contain($"| `{from}` | `{to}` | {state} |"));

  private CommandResult Report(params string[] options)
    => Toolchain.Tooling(workspace.Path, ["report", SupportMatrixCommand.Report, "--polypiler", Path.Combine(AppContext.BaseDirectory, "polypiler.dll"), .. options]);

  private void Edit(string from, string to, Func<string, string> change) => this.EditLine($"| `{from}` | `{to}` |", change);

  private void EditLine(string start, Func<string, string> change) {
    var lines = File.ReadAllText(workspace.Resolve(Readme)).ReplaceLineEndings("\n").Split('\n');
    var index = Array.FindIndex(lines, line => line.StartsWith(start, StringComparison.Ordinal));
    Assert.That(index, Is.Not.Negative, $"the README has a row '{start}'");
    var changed = change(lines[index]);
    Assert.That(changed, Is.Not.EqualTo(lines[index]));
    lines[index] = changed;
    File.WriteAllText(workspace.Resolve(Readme), string.Join('\n', lines));
  }

  [GeneratedRegex(@"(?ms)^```bash\n(.*?)^```$")]
  private static partial Regex ShellBlock();

  [GeneratedRegex(@"(?m)^func Compute\(.*$")]
  private static partial Regex GoFunction();

  [GeneratedRegex(@"\d+(?= of )")]
  private static partial Regex FirstCount();

}
