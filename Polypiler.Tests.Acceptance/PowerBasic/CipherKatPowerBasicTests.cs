using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Verification.Running.Support;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.PowerBasic;

/// <summary>
/// The PowerBASIC target of <c>polypiler-tooling cipher kat</c> (#2821) on the pinned PB-Compiler and
/// DOSBox-X: polypiler translates the driver of <c>tests/fixtures/infra/cipher-mini</c>'s vectors with the
/// algorithm file, <c>pbc</c> builds it and one emulator run checks every vector. An altered answer, a step
/// that throws and an algorithm the file does not register fail with their reason, and a property the
/// translation lacks keeps the driver from translating.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("basic")]
[RequiresToolchain(PowerBasicRunner.Compiler), RequiresToolchain(PowerBasicRunner.Emulator)]
public sealed class CipherKatPowerBasicTests {

  private static readonly string _mini = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "infra", "cipher-mini");

  private string _work = "";

  [SetUp]
  public void CreateWork() => this._work = Directory.CreateTempSubdirectory("polypiler-cipher-kat-pb-").FullName;

  [TearDown]
  public void DeleteWork() => Directory.Delete(this._work, true);

  private KatTargetResult Check(string goldens) {
    var configuration = new DirectoryInfo(Path.GetDirectoryName(typeof(CipherKatPowerBasicTests).Assembly.Location)!).Parent!.Name;
    var polypiler = CipherCommand.Command(Path.Combine(PrototypeFixture.RepositoryRoot, "Polypiler.Cli", "bin", configuration, "net10.0", "polypiler.dll"));
    var harness = new KatHarness(new ProcessRunner(), polypiler, _mini, Path.Combine(_mini, goldens), this._work) {
      Emulation = () => new CrossLanguageRunner(RunnerTesting.Host, RunnerTesting.Toolchains)
    };
    return harness.Check("checksum/xorsum.js", [KatTarget.PowerBasic]).Targets[0];
  }

  [Test]
  public void Translation_PassesEveryKnownAnswerTest_InOneEmulatorRun() {
    var result = this.Check("goldens");
    Assert.That((result.Stage, result.Reason, result.Passed, result.Failures), Is.EqualTo((KatStage.Ran, (string?)null, 3, new List<string>())), KatReport.Status(result));
  }

  [Test]
  public void PropertyTheTranslationLacks_KeepsTheDriverFromTranslating() {
    var result = this.Check("altered");
    Assert.That((result.Stage, result.Reason), Is.EqualTo((KatStage.Translated, (string?)"translated alone; with the files of its instances refused: PLY1250: the field 'rounds' of the type 'f64?' of the class 'IAlgorithmInstance' has no PowerBASIC representation in profile 'powerbasic/pb35'")));
  }

  [Test]
  public void WrongAnswer_AStepThatThrows_AndAMissingAlgorithm_FailWithTheirReason() {
    // A property the translation lacks is no vector of its own here: the driver that sets it does not translate.
    var result = this.Check("powerbasic-altered");
    Assert.That((result.Stage, result.Passed), Is.EqualTo((KatStage.Ran, 0)), KatReport.Status(result));
    Assert.That(result.Failures, Is.EqualTo(new[] {
      "XorSum-0 #1: the result differs from the answer",
      "XorSum-0 #2: threw: boom",
      "XorSum-9 #1: threw: Object reference not set to an instance of an object."
    }));
  }

}
