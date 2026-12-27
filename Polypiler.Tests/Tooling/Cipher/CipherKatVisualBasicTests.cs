using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Tooling.Corpus;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Tooling.Cipher;

/// <summary>
/// The Visual Basic .NET side of <c>polypiler-tooling cipher kat</c> (#3238) without dotnet: the project
/// it writes, the command lines and the reading of the results; and the VBScript target, which has no
/// test project yet. The real SDK runs in <c>Polypiler.Tests.Acceptance/VisualBasic/CipherKatVisualBasicTests</c>.
/// </summary>
[TestFixture]
public sealed class CipherKatVisualBasicTests {

  private static readonly string _mini = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "infra", "cipher-mini");

  private string _root = "";

  [SetUp]
  public void CreateRoot() => this._root = Scratch.Create("polypiler-cipher-kat-vb-");

  [TearDown]
  public void DeleteRoot() => Scratch.Delete(this._root);

  /// <summary>Stands in for polypiler, which writes nothing, and dotnet, which writes the results it is told.</summary>
  private sealed class FakeDotnet(string? trx, ProcessResult? run = null) : IProcessRunner {

    public List<IReadOnlyList<string>> Calls { get; } = [];

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      this.Calls.Add(argv);
      if (argv.Contains("translate"))
        return new(0, "", "", false);

      if (trx is not null) {
        var results = argv[argv.ToList().IndexOf("--results-directory") + 1];
        Directory.CreateDirectory(results);
        File.WriteAllText(Path.Combine(results, "kat.trx"), trx);
      }

      return run ?? new(0, "", "", false);
    }

  }

  private KatTargetResult Check(FakeDotnet runner, KatTarget target)
    => new KatHarness(runner, ["polypiler"], _mini, Path.Combine(_mini, "goldens"), Path.Combine(this._root, "work")).Check("checksum/xorsum.js", [target]).Targets[0];

  [Test]
  public void Harness_TranslatesToTheNewestProfile_ReferencesTheTranslation_AndCountsEveryVector() {
    var runner = new FakeDotnet("""
      <TestRun><Results>
        <UnitTestResult testName="XorSum-0 #1" outcome="Passed" />
        <UnitTestResult testName="XorSum-0 #2" outcome="Failed"><Output><ErrorInfo><Message>setKey threw Exception: boom</Message></ErrorInfo></Output></UnitTestResult>
      </Results></TestRun>
      """);
    var result = this.Check(runner, KatTarget.VisualBasic);
    var folder = Path.Combine(this._root, "work", "checksum", "xorsum", "visualbasic");
    Assert.That(runner.Calls[0].Skip(5), Is.EqualTo(new[] { "--to", "visualbasic", "--output", Path.Combine(folder, "src"), "--profile", "vbnet/vb16.9" }));
    Assert.That(runner.Calls[1].Take(3), Is.EqualTo(new[] { "dotnet", "test", Path.Combine(folder, "Kat.Tests.csproj") }));
    Assert.That(File.ReadAllText(Path.Combine(folder, "Kat.Tests.csproj")), Does.Contain("<ProjectReference Include=\"src/*.vbproj\" />"));
    Assert.That(File.Exists(Path.Combine(folder, "KatTests.cs")) && File.Exists(Path.Combine(folder, "kats.json")), Is.True);
    Assert.That((result.Target, result.Stage, result.Reason, result.Passed, result.AllPassed), Is.EqualTo(("visualbasic", KatStage.Ran, (string?)null, 1, false)));
    Assert.That(result.Failures, Is.EqualTo(new[] { "XorSum-0 #2: setKey threw Exception: boom", "XorSum-7 #1: did not run" }));
  }

  [TestCase(false, "BC30451: 'missing' is not declared.")]
  [TestCase(true, "the build and the tests timed out")]
  public void Harness_WithoutResults_NamesTheCompilersError_OrTheTimeout(bool timedOut, string reason) {
    var result = this.Check(new FakeDotnet(null, new(1, "/w/src/xorsum.vb(3,5): error BC30451: 'missing' is not declared. [/w/src/xorsum.vbproj]\n", "", timedOut)), KatTarget.VisualBasic);
    Assert.That((result.Stage, result.Reason, result.AllPassed), Is.EqualTo((KatStage.BuildFailed, (string?)reason, false)));
  }

  [Test]
  public void Targets_AreKnownByName() {
    Assert.That(KatTarget.Known["visualbasic"], Is.SameAs(KatTarget.VisualBasic));
    Assert.That(KatTarget.Known["vbscript"], Is.SameAs(KatTarget.VBScript));
    Assert.That((KatTarget.VisualBasic.Language, KatTarget.VisualBasic.Profile, KatTarget.VBScript.Language, KatTarget.VBScript.Profile), Is.EqualTo(("visualbasic", "vbnet/vb16.9", "vbscript", (string?)null)));
  }

  [Test]
  public void VBScript_IsTranslated_AndNotRunYet() {
    var runner = new FakeDotnet(null);
    var result = this.Check(runner, KatTarget.VBScript);
    Assert.That((result.Stage, result.Reason), Is.EqualTo((KatStage.Translated, "no test project for vbscript yet")));
    Assert.That(runner.Calls.Single(), Does.Contain("vbscript").And.Not.Contain("--profile"));
  }

}
