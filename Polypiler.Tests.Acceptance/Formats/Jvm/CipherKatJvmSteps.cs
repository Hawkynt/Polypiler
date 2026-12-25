using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/infra/infra-cipher-kat-jvm.feature</c> (#2911): the stand-in translation, the harness and the pinned JDK.</summary>
[Binding, Scope(Feature = "cipher kat checks translations to JVM bytecode")]
public sealed class CipherKatJvmSteps {

  private string _file = "";
  private string? _further;
  private Action<string>? _change;
  private KatTargetResult? _result;

  [Given("^the stand-in JVM translation of \"(.*)\"$")]
  public void TheStandIn(string file) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    this._file = file;
  }

  /// <summary>A static method <c>int(Object, int)</c> whose <c>iload_1; ireturn</c> becomes <c>aload_0; ireturn</c>, which no compiler writes.</summary>
  [Given("^a class \"(.*)\" in the jar that returns a reference as an int$")]
  public void ABrokenClass(string name) {
    this._further = $"class {name} {{\n  static int broken(Object reference, int number) {{\n    return number;\n  }}\n}}\n";
    this._change = classes => {
      var path = Path.Combine(classes, name + ".class");
      var code = File.ReadAllBytes(path);
      var at = code.AsSpan().IndexOf([(byte)0x1B, (byte)0xAC]);
      Assert.That(at, Is.Positive, "iload_1; ireturn");
      code[at] = 0x2A;
      File.WriteAllBytes(path, code);
    };
  }

  [Given("^an instance in the jar that has a method per kind of value$")]
  public void OverloadedMethods() => this._further = File.ReadAllText(Path.Combine(CipherKatJvmTests.Mini, "jvm", "overloads.java"));

  [When("^cipher kat checks it against the vectors of \"(.*)\"$")]
  public void Check(string goldens) {
    var work = Directory.CreateTempSubdirectory("polypiler-cipher-kat-jvm-").FullName;
    try {
      this._result = new KatHarness(new CipherKatJvmTests.StandIn(this._further, this._change), ["polypiler"], CipherKatJvmTests.Mini, Path.Combine(CipherKatJvmTests.Mini, goldens), work)
        .Check(this._file, [KatTarget.Jvm]).Targets[0];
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
