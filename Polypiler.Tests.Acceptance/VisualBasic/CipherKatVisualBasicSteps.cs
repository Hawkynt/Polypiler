using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.VisualBasic;

/// <summary>The steps of <c>tests/features/infra/infra-cipher-kat-visualbasic.feature</c> (#3238): the stand-in translation, the harness and the pinned SDK.</summary>
[Binding, Scope(Feature = "cipher kat checks translations to Visual Basic .NET")]
public sealed class CipherKatVisualBasicSteps {

  private string _file = "";
  private string? _member;
  private KatTargetResult? _result;

  [Given("^the stand-in Visual Basic .NET translation of \"(.*)\"$")]
  public void TheStandIn(string file) {
    new RequiresToolchainAttribute("dotnet-sdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    this._file = file;
  }

  [Given("^a function of the module that names the undeclared \"(.*)\"$")]
  public void AFunctionThatNames(string name) => this._member = $"    Public Function Broken() As Integer\n        Return {name}\n    End Function\n";

  [When("^cipher kat checks it against the vectors of \"(.*)\"$")]
  public void Check(string goldens) {
    var work = Directory.CreateTempSubdirectory("polypiler-cipher-kat-vb-").FullName;
    try {
      this._result = new KatHarness(new CipherKatVisualBasicTests.StandIn(this._member), ["polypiler"], CipherKatVisualBasicTests.Mini, Path.Combine(CipherKatVisualBasicTests.Mini, goldens), work)
        .Check(this._file, [KatTarget.VisualBasic]).Targets[0];
    } finally {
      Directory.Delete(work, true);
    }
  }

  [Then("^(\\d+) vectors pass and none fails$")]
  public void AllPass(int passed)
    => Assert.That((this._result!.Stage, this._result.Passed, this._result.Failures, this._result.AllPassed), Is.EqualTo((KatStage.Ran, passed, new List<string>(), true)), this._result.Reason);

  [Then("^(\\d+) vectors pass and these fail:$")]
  public void TheseFail(int passed, DataTable failures) {
    Assert.That((this._result!.Stage, this._result.Passed), Is.EqualTo((KatStage.Ran, passed)), this._result.Reason);
    Assert.That(this._result.Failures, Is.EqualTo(failures.Rows.Select(row => row["failure"])));
  }

  [Then("^the build failed with \"(.*)\"$")]
  public void TheBuildFailed(string code) {
    Assert.That((this._result!.Stage, this._result.AllPassed), Is.EqualTo((KatStage.BuildFailed, false)));
    Assert.That(this._result.Reason, Does.StartWith(code + ": "));
  }

}
