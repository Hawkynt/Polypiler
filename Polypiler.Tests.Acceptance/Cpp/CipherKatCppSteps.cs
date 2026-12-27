using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Cpp;

/// <summary>The steps of <c>tests/features/infra/infra-cipher-kat-cpp.feature</c> (#3203): the stand-in translation, the harness and the pinned g++.</summary>
[Binding, Scope(Feature = "cipher kat checks translations to C++")]
public sealed class CipherKatCppSteps {

  private string _file = "";
  private Action<string>? _change;
  private KatTargetResult? _result;

  [Given("^the stand-in C\\+\\+ translation of \"(.*)\"$")]
  public void TheStandIn(string file) {
    new RequiresToolchainAttribute("gcc").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    this._file = file;
  }

  [Given("^a line of the translation that names the undeclared \"(.*)\"$")]
  public void ALineThatNames(string name)
    => this._change = output => File.AppendAllText(Path.Combine(output, "xorsum.cpp"), $"\nstatic int broken() {{\n  return {name};\n}}\n");

  [Given("^a class \"(.*)\" in the translation$")]
  public void AClass(string name)
    => this._change = output => {
      var header = Path.Combine(output, "xorsum.hpp");
      File.WriteAllText(header, File.ReadAllText(header).Replace("} // namespace xorsum", $"class {name} {{\npublic:\n  {name}() {{}}\n}};\n\n}} // namespace xorsum", StringComparison.Ordinal));
    };

  [When("^cipher kat checks it against the vectors of \"(.*)\"$")]
  public void Check(string goldens) {
    var work = Directory.CreateTempSubdirectory("polypiler-cipher-kat-cpp-").FullName;
    try {
      this._result = new KatHarness(new CipherKatCppTests.StandIn(this._change), ["polypiler"], CipherKatCppTests.Mini, Path.Combine(CipherKatCppTests.Mini, goldens), work)
        .Check(this._file, [KatTarget.Cpp]).Targets[0];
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

  [Then("^the vector \"(.*)\" fails with \"(.*)\"$")]
  public void TheVectorFails(string vector, string reason) {
    Assert.That(this._result!.Stage, Is.EqualTo(KatStage.Ran), this._result.Reason);
    Assert.That(this._result.Failures, Does.Contain($"{vector}: {reason}"));
  }

  [Then("^the build failed with \"(.*)\"$")]
  public void TheBuildFailed(string reason)
    => Assert.That((this._result!.Stage, this._result.Reason, this._result.AllPassed), Is.EqualTo((KatStage.BuildFailed, (string?)reason, false)));

}
