using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Verification.Running.Support;

namespace Polypiler.Tests.Acceptance.Runners;

/// <summary>
/// The language-independent runner contract, met by the PowerBASIC runner on the pinned PB-Compiler and
/// DOSBox-X with <c>CONFORM.BAS</c>, whose <c>add???</c> and <c>div&amp;</c> have the suite's u32 and i32
/// signatures.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("basic")]
[RequiresToolchain(PowerBasicRunner.Compiler), RequiresToolchain(PowerBasicRunner.Emulator)]
public sealed class PowerBasicRunnerTests : LanguageRunnerConformance {

  private DirectoryInfo? _workspace;

  [SetUp]
  public void CreateWorkspace() => this._workspace = Directory.CreateTempSubdirectory("polypiler-pb-conformance-");

  [TearDown]
  public void DeleteWorkspace() => this._workspace?.Delete(true);

  protected override (ILanguageRunner Runner, RunnerInput Input) Fixture(VectorFile vectors) => this.Fixture(vectors, "CONFORM.BAS", null);

  protected override (ILanguageRunner Runner, RunnerInput Input, string RejectionCode) BrokenFixture(VectorFile vectors) {
    var (runner, input) = this.Fixture(vectors, "BROKEN.BAS", null);
    return (runner, input, PowerBasicRunnerDiagnostics.Rejected.Code);
  }

  protected override (ILanguageRunner Runner, RunnerInput Input) EndlessFixture(VectorFile vectors) {
    var (runner, input) = this.Fixture(vectors, "CONFORM.BAS", RunnerTesting.Limits(wallTime: TimeSpan.FromSeconds(5)));
    var files = PowerBasicRunnerCaseTests.Files(("CONFORM.BAS", "DECLARE FUNCTION add???(BYVAL a AS DWORD, BYVAL b AS DWORD)\nFUNCTION add???(BYVAL a AS DWORD, BYVAL b AS DWORD)\n  DO\n  LOOP\nEND FUNCTION\n"));
    return (runner, input with { Files = files });
  }

  private (ILanguageRunner Runner, RunnerInput Input) Fixture(VectorFile vectors, string file, RunLimits? driverLimits)
    => (PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName, driverLimits), PowerBasicRunnerCaseTests.FixtureInput(file, vectors.Export!, vectors.Signature!));

}
