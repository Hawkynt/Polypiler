using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tests.Tooling.Corpus;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/infra-corpus-csharp.feature</c> (#2886) and
/// <c>infra-corpus-csharp-codecs.feature</c> (#2944): the harness on the mini corpus with the real
/// polypiler and the real <c>dotnet</c>, which compiles and runs the original and the translation, and
/// those of <c>infra-corpus-csharp-entries.feature</c> (#3269): the same on the pinned corpus; and those of
/// <c>infra-corpus-csharp-go.feature</c> (#3324), <c>infra-corpus-csharp-cpp.feature</c> (#3333) and
/// <c>infra-corpus-csharp-jvm.feature</c> (#3116): the mini corpus with the real <c>go</c>, the pinned
/// <c>g++</c> and the pinned JDK.
/// </summary>
[Binding, Scope(Feature = "C# corpus entries are held against the original run by dotnet"), Scope(Feature = "C# codecs of the corpus are held against the original run by dotnet"), Scope(Feature = "Entries of the pinned C# corpus are held against the original run by dotnet"), Scope(Feature = "C# corpus entries translated to Go are held against the original run by dotnet"), Scope(Feature = "C# corpus entries translated to C++ are held against the original run by dotnet"), Scope(Feature = "C# corpus entries translated to the JVM are held against the original run by dotnet")]
public sealed class CSharpCorpusSteps(ScenarioWorkspace workspace) {

  private CorpusManifest _manifest = null!;
  private CSharpCorpusList _list = null!;
  private string _root = "";
  private string _target = "";
  private (string Old, string New)? _change;
  private CSharpCorpusRow? _row;
  private CorpusException? _problem;

  /// <summary>
  /// Runs every process for real and changes a translation once polypiler has written it. A jar has no
  /// text to change: for the JVM the C# file is changed before polypiler reads it.
  /// </summary>
  internal sealed class ChangingRunner((string Old, string New)? change) : IProcessRunner {

    private readonly ProcessRunner _real = new();

    /// <inheritdoc />
    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      if (change is not { } altered || !argv.Contains("translate"))
        return this._real.Run(argv, timeout);

      if (argv.Contains(KatTarget.Jvm.Language)) {
        Replace(argv[argv.ToList().IndexOf("translate") + 1], altered);
        return this._real.Run(argv, timeout);
      }

      var result = this._real.Run(argv, timeout);
      // A Go package has a file of helpers beside the translated one, a C++ translation a header.
      Replace(Directory.EnumerateFiles(argv[argv.ToList().IndexOf("--output") + 1]).Single(name => Path.GetExtension(name) is ".cs" or ".go" or ".cpp" && Path.GetFileName(name) != "polyrt.go"), altered);
      return result;
    }

    private static void Replace(string file, (string Old, string New) altered) {
      var text = File.ReadAllText(file);
      var at = text.IndexOf($" {altered.Old} ", StringComparison.Ordinal);
      Assert.That(at, Is.Positive, text);
      File.WriteAllText(file, $"{text[..at]} {altered.New} {text[(at + altered.Old.Length + 2)..]}");
    }

  }

  /// <summary>Polypiler as the tests' configuration built it.</summary>
  internal static IReadOnlyList<string> Polypiler() {
    var configuration = new DirectoryInfo(Path.GetDirectoryName(typeof(CSharpCorpusSteps).Assembly.Location)!).Parent!.Name;
    return CipherCommand.Command(Path.Combine(PrototypeFixture.RepositoryRoot, "Polypiler.Cli", "bin", configuration, "net10.0", "polypiler.dll"));
  }

  /// <summary>Puts the mini corpus into the workspace.</summary>
  [Given("^the C# corpus of " + StepText.Quoted + "$")]
  public void Corpus(string folder) {
    Assert.That(folder, Is.EqualTo(CSharpMiniCorpus.Fixture));
    this._root = workspace.Path;
    this._manifest = CSharpMiniCorpus.Create(this._root);
    this._list = CSharpCorpusList.Load(this._root);
  }

  /// <summary>Takes the corpus of the repository, which the job layer-corpus of ci.yml imports.</summary>
  [Given("^the pinned C# corpus$")]
  public void PinnedCorpus() {
    this._root = PrototypeFixture.RepositoryRoot;
    this._manifest = CorpusManifest.Load(Path.Combine(this._root, CorpusManifest.RepositoryPath));
    this._list = CSharpCorpusList.Load(this._root);
  }

  /// <summary>Puts another value in place of the first published one of an entry.</summary>
  [Given("^the entry " + StepText.Quoted + " expects " + StepText.Quoted + " of the first published value$")]
  public void Expects(string id, string expected) {
    var entry = this.Entry(id);
    var (first, vectors) = (entry.Methods[0], entry.Methods[0].Vectors);
    var changed = entry with { Methods = [first with { Vectors = [vectors[0] with { Expected = expected }, .. vectors.Skip(1)] }, .. entry.Methods.Skip(1)] };
    this._list = this._list with { Entries = [.. this._list.Entries.Select(listed => listed == entry ? changed : listed)] };
  }

  private CSharpCorpusEntry Entry(string id) => this._list.Entries.Single(entry => entry.Id == id);

  /// <summary>Changes the first occurrence of an operator in what polypiler writes.</summary>
  [Given("^the translation has " + StepText.Quoted + " in place of the first " + StepText.Quoted + "$")]
  public void Changed(string given, string expected) => this._change = (expected, given);

  /// <summary>Checks an entry on a target.</summary>
  [When("^the entry " + StepText.Quoted + " is checked on " + StepText.Quoted + "$")]
  public void Check(string id, string target) {
    if (target is "cpp" or "jvm")
      new RequiresToolchainAttribute(target == "cpp" ? "gcc" : "jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    this._target = target;
    var harness = new CSharpCorpusHarness(new ChangingRunner(this._change), Polypiler(), this._manifest, this._root, workspace.Resolve("work"));
    try {
      this._row = harness.Check(this.Entry(id), [KatTarget.Known[target]]);
    } catch (CorpusException exception) {
      this._problem = exception;
    }
  }

  private KatTargetResult Result(string target) {
    Assert.That(this._problem?.Message, Is.Null);
    return this._row!.Targets.Single(result => result.Target == target);
  }

  /// <summary>Every case ran and gave the original's result.</summary>
  [Then("^every case of " + StepText.Quoted + " passes$")]
  public void Passes(string target) {
    var result = this.Result(target);
    Assert.That(result.AllPassed, Is.True, KatReport.Status(result));
    Assert.That(result.Passed, Is.EqualTo(this._row!.Cases));
  }

  /// <summary>The line a program - <c>original</c> or a target - wrote for a line of its case file.</summary>
  private string Written(string program, string call) {
    var folder = workspace.Resolve($"work/{this._row!.Entry.Id}/{program}");
    var line = Array.IndexOf(File.ReadAllLines(Path.Combine(folder, CSharpCorpusDriver.Cases)), call);
    return File.ReadAllLines(Path.Combine(folder, CSharpCorpusDriver.Results))[line];
  }

  /// <summary>The translation's own result of a case.</summary>
  [Then("^the case with the argument " + StepText.Quoted + " gave " + StepText.Quoted + "$")]
  public void Gave(string argument, string result) => this.CallGave($"Sum {argument}", result);

  /// <summary>The translation's own result of a line of the case file.</summary>
  [Then("^the call " + StepText.Quoted + " gave " + StepText.Quoted + "$")]
  public void CallGave(string call, string result) => Assert.That(this.Written(this._target, call), Is.EqualTo(result));

  /// <summary>The original rejects the input and so does the translation.</summary>
  [Then("^the original and " + StepText.Quoted + " both throw on " + StepText.Quoted + "$")]
  public void BothThrow(string target, string call)
    => Assert.That(new[] { this.Written("original", call), this.Written(target, call) }, Has.All.StartsWith("! "));

  /// <summary>A result in place of a rejection is a failure.</summary>
  [Then("^" + StepText.Quoted + " fails the call " + StepText.Quoted + ", which the original rejects$")]
  public void FailsTheCall(string target, string call)
    => Assert.That(this.Result(target).Failures, Has.Some.StartsWith($"{call}: expected ! InvalidOperationException: "));

  /// <summary>The first failure says what was called, what the original gave and what the translation gave.</summary>
  [Then("^" + StepText.Quoted + " fails cases, and the first failure names the method, the expected and the given value$")]
  public void Fails(string target) {
    var result = this.Result(target);
    Assert.That((result.Stage, result.AllPassed), Is.EqualTo((KatStage.Ran, false)));
    // 1 ^ 2 ^ 3 is 0, where the sum is 6.
    Assert.That(result.Failures[0], Is.EqualTo("Sum(010203): expected 6, got 0"));
  }

  /// <summary>The translation was refused with a diagnostic.</summary>
  [Then("^" + StepText.Quoted + " is refused with " + StepText.Quoted + "$")]
  public void IsRefused(string target, string code) {
    var result = this.Result(target);
    Assert.That((result.Stage, result.Reason), Is.EqualTo((KatStage.Refused, result.Reason)));
    Assert.That(result.Reason, Does.StartWith(code + ": "));
  }

  /// <summary>The entry could not be checked.</summary>
  [Then("^the check fails with " + StepText.Quoted + "$")]
  public void FailsWith(string message) => Assert.That(this._problem?.Message, Does.Contain(message));

}
