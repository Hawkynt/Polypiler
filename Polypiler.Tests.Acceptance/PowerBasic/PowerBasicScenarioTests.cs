using System.IO;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Runners;

namespace Polypiler.Tests.Acceptance.PowerBasic;

/// <summary>
/// The scenarios of #2349 that name their values, run under the pinned PB-Compiler and DOSBox-X: the
/// wrapping product of two 32-bit values, which PowerBASIC's x87 would round, and the arithmetic shift
/// of a negative value, which PowerBASIC's <c>SHIFT RIGHT</c> would fill with zeros.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("basic")]
[RequiresToolchain(PowerBasicRunner.Compiler), RequiresToolchain(PowerBasicRunner.Emulator)]
public sealed class PowerBasicScenarioTests {

  private DirectoryInfo? _workspace;

  [SetUp]
  public void CreateWorkspace() => this._workspace = Directory.CreateTempSubdirectory("polypiler-pbscenario-");

  [TearDown]
  public void DeleteWorkspace() => this._workspace?.Delete(true);

  [TestCase("pb35")]
  [TestCase("pb36")]
  public void WrappingProduct_AndArithmeticShift_GiveTheCSharpResults(string dialect) {
    var profile = PowerBasicProfile.Parse(PowerBasicProfile.Prefix + dialect);
    var module = PrototypeFixture.Import("Scenario.cs", PrototypeFixture.Wrap("public static int Mul(int a, int b) => a * b; public static int Sar(int x, int n) => x >> n;"));
    var translated = PowerBasicFixtures.Translate(module, profile);
    Assert.That(translated.Problems, Is.Empty);
    PrototypeCall[] calls = [new("Mul", [100000, 100000]), new("Sar", [-8, 1]), new("Sar", [-1, 31]), new("Sar", [-8, 33])];
    var outcomes = PowerBasicDriver.Outcomes(PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName), translated.Files!, translated.Module!, translated.Names!, calls, profile.Name);
    Assert.That(outcomes, Is.EqualTo(new[] { "1410065408", "-4", "-1", "-4" }));
  }

}
