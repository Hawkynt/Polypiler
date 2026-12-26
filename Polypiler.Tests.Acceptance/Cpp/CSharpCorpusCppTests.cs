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

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The C++ driver of the C# corpus harness (#3333) on the pinned g++, beside the scenarios of
/// <c>tests/features/infra/infra-corpus-csharp-cpp.feature</c>: an error of the program that is no
/// rejection, what the sanitizers end, and a translation that does not compile.
/// </summary>
[TestFixture, Layer("native")]
[Category("Acceptance"), Category("EndToEnd")]
public sealed class CSharpCorpusCppTests {

  private const string Condition = "if ((used != length)) {";

  private string _root = "";

  [SetUp]
  public void CreateRoot() => this._root = Directory.CreateTempSubdirectory("polypiler-corpus-csharp-cpp-").FullName;

  [TearDown]
  public void DeleteRoot() => Directory.Delete(this._root, true);

  /// <summary>Runs every process for real and changes the condition of <c>Decode</c> once polypiler has written it.</summary>
  private sealed class Replacing(string by) : IProcessRunner {

    private readonly ProcessRunner _real = new();

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      var result = this._real.Run(argv, timeout);
      if (!argv.Contains("translate"))
        return result;

      var path = Path.Combine(argv[argv.ToList().IndexOf("--output") + 1], "pairs.cpp");
      var source = File.ReadAllText(path);
      Assert.That(source, Does.Contain(Condition));
      File.WriteAllText(path, "#include <optional>\n" + source.Replace(Condition, by, StringComparison.Ordinal));
      return result;
    }

  }

  private KatTargetResult Check(string by) {
    var harness = new CSharpCorpusHarness(new Replacing(by), CSharpCorpusSteps.Polypiler(), CSharpMiniCorpus.Create(this._root), this._root, Path.Combine(this._root, "work"));
    return harness.Check(CSharpCorpusList.Load(this._root).Entries.Single(listed => listed.Id == "mini.codec"), [KatTarget.Cpp]).Targets[0];
  }

  /// <summary>Test design 7: the original rejects the length 4 too, but not because its program is wrong.</summary>
  [Test]
  [RequiresToolchain("gcc")]
  public void EmptyOptionalThatIsRead_IsNoRejection()
    => Assert.That(this.Check("used += std::optional<std::int32_t>().value();\n  " + Condition).Failures,
      Has.Some.StartsWith("Decode(0307, 4): expected ! InvalidOperationException: the stream is shorter than its length, got ? bad optional access"));

  /// <summary>Test design 8: <c>Encode</c> has run when the first <c>Decode</c> does what C++ leaves undefined.</summary>
  [TestCase("used += output.data()[output.size()];\n  ")]
  [TestCase("used += 2147483647;\n  ")]
  [RequiresToolchain("gcc")]
  public void UndefinedBehaviour_EndsTheProgram_AndKeepsTheCasesBeforeIt(string undefined) {
    var result = this.Check(undefined + Condition);
    var encoded = File.ReadAllLines(Path.Combine(this._root, "work", "mini.codec", "cpp", CSharpCorpusDriver.Cases)).TakeWhile(line => line.StartsWith("Encode ", StringComparison.Ordinal)).Count();
    Assert.That((result.Stage, result.Passed), Is.EqualTo((KatStage.Ran, encoded)));
    Assert.That(result.Failures[0], Is.EqualTo("Decode(0307, 3): did not run"));
  }

  [Test]
  [RequiresToolchain("gcc")]
  public void TranslationThatDoesNotCompile_NamesTheError() {
    var result = this.Check("if ((used != nothing)) {");
    Assert.That((result.Stage, result.Reason), Is.EqualTo((KatStage.BuildFailed, "'nothing' was not declared in this scope")));
  }

}
