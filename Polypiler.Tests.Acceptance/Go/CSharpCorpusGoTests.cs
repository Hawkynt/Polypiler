using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Tooling.Corpus;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The Go driver of the C# corpus harness (#3324) on the pinned go, beside the scenarios of
/// <c>tests/features/infra/infra-corpus-csharp-go.feature</c>: a module named like a package of the
/// standard library, a crash that is no rejection, an error Go does not recover from, and a translation
/// that does not compile.
/// </summary>
[TestFixture, Layer("go")]
[Category("Acceptance"), Category("EndToEnd")]
public sealed class CSharpCorpusGoTests {

  private const string Condition = "if used != length {";

  private string _root = "";

  [SetUp]
  public void CreateRoot() => this._root = Directory.CreateTempSubdirectory("polypiler-corpus-csharp-go-").FullName;

  [TearDown]
  public void DeleteRoot() => Directory.Delete(this._root, true);

  /// <summary>Runs every process for real and replaces a text of the translation once polypiler has written it.</summary>
  private sealed class Replacing(string file, string text, string by) : IProcessRunner {

    private readonly ProcessRunner _real = new();

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      var result = this._real.Run(argv, timeout);
      if (!argv.Contains("translate"))
        return result;

      var path = Path.Combine(argv[argv.ToList().IndexOf("--output") + 1], file);
      var source = File.ReadAllText(path);
      Assert.That(source, Does.Contain(text));
      File.WriteAllText(path, source.Replace(text, by, StringComparison.Ordinal));
      return result;
    }

  }

  private CSharpCorpusRow Check(IProcessRunner runner, string entry = "mini.codec") {
    var harness = new CSharpCorpusHarness(runner, CSharpCorpusSteps.Polypiler(), CSharpMiniCorpus.Create(this._root), this._root, Path.Combine(this._root, "work"));
    return harness.Check(CSharpCorpusList.Load(this._root).Entries.Single(listed => listed.Id == entry), [KatTarget.Go]);
  }

  [Test]
  [RequiresToolchain("go")]
  public void ModuleNamedLikeAPackageOfTheLibrary_Builds() {
    var row = this.Check(new Replacing("go.mod", "module mixer", "module hash"), "mini.mixer");
    Assert.That((row.Targets[0].AllPassed, row.Targets[0].Passed), Is.EqualTo((true, row.Cases)), KatReport.Status(row.Targets[0]));
  }

  /// <summary>Test design 7: the original rejects the length 4 too, but not because its program is wrong.</summary>
  [TestCase("\tvar none *int32\n\tused += *none\n", "? runtime error: invalid memory ")]
  [TestCase("\tvar none any\n\tused += none.(int32)\n", "? interface conversion: interfac")]
  [RequiresToolchain("go")]
  public void CrashOfTheProgram_IsNoRejection(string crash, string written) {
    var result = this.Check(new Replacing("pairs.go", Condition, crash + "\t" + Condition)).Targets[0];
    Assert.That(result.Failures, Has.Some.StartsWith($"Decode(0307, 4): expected ! InvalidOperationException: the stream is shorter than its length, got {written}"));
  }

  /// <summary>Test design 8: <c>Encode</c> has run when the first <c>Decode</c> overflows the stack.</summary>
  [Test]
  [RequiresToolchain("go")]
  public void ErrorGoDoesNotRecoverFrom_KeepsTheCasesBeforeIt() {
    var row = this.Check(new Replacing("pairs.go", Condition, "return Decode(data, length)\n\t" + Condition));
    var encoded = File.ReadAllLines(Path.Combine(this._root, "work", "mini.codec", "go", CSharpCorpusDriver.Cases)).TakeWhile(line => line.StartsWith("Encode ", StringComparison.Ordinal)).Count();
    Assert.That((row.Targets[0].Stage, row.Targets[0].Passed), Is.EqualTo((KatStage.Ran, encoded)));
    Assert.That(row.Targets[0].Failures[0], Is.EqualTo("Decode(0307, 3): did not run"));
  }

  [Test]
  [RequiresToolchain("go")]
  public void TranslationThatDoesNotCompile_NamesTheError() {
    var result = this.Check(new Replacing("pairs.go", Condition, "if used != nothing {")).Targets[0];
    Assert.That((result.Stage, result.Reason), Is.EqualTo((KatStage.BuildFailed, "undefined: nothing")));
  }

}
