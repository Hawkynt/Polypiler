using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Verification.Running.Support;

namespace Polypiler.Tests.Acceptance.Runners;

/// <summary>The language-independent runner contract, met by the TypeScript runner on tsc and node with fixtures of <c>add</c> and <c>div</c>.</summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("js")]
[RequiresToolchain(TypeScriptRunner.Node), RequiresToolchain(TypeScriptRunner.TypeScript)]
public sealed class TypeScriptRunnerTests : LanguageRunnerConformance {

  /// <summary>u32 addition wraps with <c>&gt;&gt;&gt; 0</c>; i32 division truncates through BigInt, whose division by zero is the RangeError the trap table names.</summary>
  private const string _arithmetic = """
    export const add = (a: number, b: number): number => (a + b) >>> 0;
    export const div = (a: number, b: number): number => Number(BigInt(a) / BigInt(b));
    """;

  private DirectoryInfo? _workspace;

  [SetUp]
  public void CreateWorkspace() => this._workspace = Directory.CreateTempSubdirectory("polypiler-typescript-conformance-");

  [TearDown]
  public void DeleteWorkspace() => this._workspace?.Delete(true);

  protected override (ILanguageRunner Runner, RunnerInput Input) Fixture(VectorFile vectors) => this.Fixture(vectors, _arithmetic, null);

  protected override (ILanguageRunner Runner, RunnerInput Input, string RejectionCode) BrokenFixture(VectorFile vectors) {
    var (runner, input) = this.Fixture(vectors, "export const add = (a: number, b: number): number => a + ;", null);
    return (runner, input, TypeScriptRunnerDiagnostics.Rejected.Code);
  }

  protected override (ILanguageRunner Runner, RunnerInput Input) EndlessFixture(VectorFile vectors)
    => this.Fixture(vectors, "export function add(a: number, b: number): number {\n  for (;;) {}\n}\n", RunnerTesting.Limits(wallTime: TimeSpan.FromSeconds(3)));

  private (ILanguageRunner Runner, RunnerInput Input) Fixture(VectorFile vectors, string source, RunLimits? driverLimits)
    => (TypeScriptRunnerCaseTests.Runner(this._workspace!.FullName, driverLimits),
      new(TypeScriptRunnerCaseTests.Files("arithmetic.ts", source), vectors.Export!, vectors.Signature!, "typescript", TrustLevel.Trusted));

}
