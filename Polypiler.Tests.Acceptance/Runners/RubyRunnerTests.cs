using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Verification.Running.Support;

namespace Polypiler.Tests.Acceptance.Runners;

/// <summary>The language-independent runner contract, met by the Ruby runner on the locked ruby with fixtures of <c>add</c> and <c>div</c>.</summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("pyperl")]
[RequiresToolchain(RubyRunner.Toolchain)]
public sealed class RubyRunnerTests : LanguageRunnerConformance {

  /// <summary>u32 addition wraps by masking; i32 division truncates toward zero, as the contract's vectors state, and divides by zero with ZeroDivisionError.</summary>
  private const string _arithmetic = """
    def add(a, b) = (a + b) & 0xFFFFFFFF
    def div(a, b) = (a.abs / b.abs) * ((a.negative? == b.negative?) ? 1 : -1)
    """;

  private DirectoryInfo? _workspace;

  [SetUp]
  public void CreateWorkspace() => this._workspace = Directory.CreateTempSubdirectory("polypiler-ruby-conformance-");

  [TearDown]
  public void DeleteWorkspace() => this._workspace?.Delete(true);

  protected override (ILanguageRunner Runner, RunnerInput Input) Fixture(VectorFile vectors) => this.Fixture(vectors, _arithmetic, null);

  protected override (ILanguageRunner Runner, RunnerInput Input, string RejectionCode) BrokenFixture(VectorFile vectors) {
    var (runner, input) = this.Fixture(vectors, "def add(a, b\n", null);
    return (runner, input, RubyRunnerDiagnostics.Rejected.Code);
  }

  protected override (ILanguageRunner Runner, RunnerInput Input) EndlessFixture(VectorFile vectors)
    => this.Fixture(vectors, "def add(_a, _b) = loop {}\n", RunnerTesting.Limits(wallTime: TimeSpan.FromSeconds(3)));

  private (ILanguageRunner Runner, RunnerInput Input) Fixture(VectorFile vectors, string source, RunLimits? driverLimits)
    => (RubyRunnerCaseTests.Runner(this._workspace!.FullName, driverLimits),
      new(new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["arithmetic.rb"] = Encoding.UTF8.GetBytes(source) }, vectors.Export!, vectors.Signature!, "ruby/3.4", TrustLevel.Trusted));

}
