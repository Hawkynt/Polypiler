using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>
/// The steps of <c>tests/features/infra/infra-cipher-kat-cpp-translated.feature</c> (#3375, #3385, #4433): polypiler, the
/// harness and the pinned g++ on <c>tests/fixtures/infra/cipher-cpp</c>, whose answers node gave.
/// </summary>
[Binding, Scope(Feature = "cipher kat runs a translation to C++ by polypiler")]
public sealed class CipherKatCppTranslatedSteps {

  private static readonly string _corpus = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "infra", "cipher-cpp");

  private string _file = "";
  private KatTargetResult? _result;

  [Given("^the C\\+\\+ translation of \"(.*)\" by polypiler$")]
  public void TheTranslation(string file) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    this._file = file;
  }

  [When("^cipher kat checks it against the vectors of \"(.*)\"$")]
  public void Check(string goldens) {
    var configuration = new DirectoryInfo(Path.GetDirectoryName(typeof(CipherKatCppTranslatedSteps).Assembly.Location)!).Parent!.Name;
    var polypiler = CipherCommand.Command(Path.Combine(PrototypeFixture.RepositoryRoot, "Polypiler.Cli", "bin", configuration, "net10.0", "polypiler.dll"));
    var work = Directory.CreateTempSubdirectory("polypiler-cipher-kat-cpp-translated-").FullName;
    try {
      this._result = new KatHarness(new ProcessRunner(), polypiler, _corpus, Path.Combine(_corpus, goldens), work).Check(this._file, [KatTarget.Cpp]).Targets[0];
    } finally {
      Directory.Delete(work, true);
    }
  }

  [Then("^every vector passes: (\\d+)$")]
  public void AllPass(int passed)
    => Assert.That((this._result!.Stage, this._result.Passed, this._result.Failures, this._result.AllPassed), Is.EqualTo((KatStage.Ran, passed, new List<string>(), true)), this._result.Reason);

  [Then("^no vector passes and these fail:$")]
  public void NonePasses(DataTable failures) {
    Assert.That((this._result!.Stage, this._result.Passed), Is.EqualTo((KatStage.Ran, 0)), this._result.Reason);
    Assert.That(this._result.Failures, Is.EqualTo(failures.Rows.Select(row => row["failure"])));
  }

}
