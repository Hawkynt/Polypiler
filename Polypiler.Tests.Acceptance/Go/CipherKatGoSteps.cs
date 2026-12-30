using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>The steps of <c>tests/features/infra/infra-cipher-kat-go.feature</c> (#2885): the stand-in translation, the harness and the pinned go.</summary>
[Binding, Scope(Feature = "cipher kat checks translations to Go")]
public sealed class CipherKatGoSteps {

  private string _file = "";
  private Action<string>? _change;
  private KatTargetResult? _result;

  [Given("^the stand-in Go translation of \"(.*)\"$")]
  public void TheStandIn(string file) {
    new RequiresToolchainAttribute("go").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    this._file = file;
  }

  [Given("^a file of the package that names the undefined \"(.*)\"$")]
  public void AFileThatNames(string name)
    => this._change = output => File.WriteAllText(Path.Combine(output, "broken.go"), $"package xorsum\n\nfunc broken() int {{\n\treturn {name}\n}}\n");

  [Given("^its instances are given as the base class they embed$")]
  public void InstancesOfABaseClass() => this._change = CipherKatGoTests.Embedding;

  [When("^cipher kat checks it against the vectors of \"(.*)\"$")]
  public void Check(string goldens) {
    var work = Directory.CreateTempSubdirectory("polypiler-cipher-kat-go-").FullName;
    try {
      this._result = new KatHarness(new CipherKatGoTests.StandIn(this._change), ["polypiler"], CipherKatGoTests.Mini, Path.Combine(CipherKatGoTests.Mini, goldens), work)
        .Check(this._file, [KatTarget.Go]).Targets[0];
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
  public void TheBuildFailed(string reason)
    => Assert.That((this._result!.Stage, this._result.Reason, this._result.AllPassed), Is.EqualTo((KatStage.BuildFailed, (string?)reason, false)));

}
