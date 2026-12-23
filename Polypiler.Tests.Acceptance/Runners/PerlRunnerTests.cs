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

/// <summary>The language-independent runner contract, met by the Perl runner on the locked perl with fixtures of <c>add</c> and <c>div</c>.</summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("pyperl")]
[RequiresToolchain(PerlRunner.Toolchain)]
public sealed class PerlRunnerTests : LanguageRunnerConformance {

  /// <summary>u32 addition wraps by masking; i32 division truncates under <c>use integer</c>, whose division by zero dies with the message the trap table names.</summary>
  private const string _arithmetic = """
    sub add { ($_[0] + $_[1]) & 0xFFFFFFFF }
    sub div { use integer; $_[0] / $_[1] }
    1;
    """;

  private DirectoryInfo? _workspace;

  [SetUp]
  public void CreateWorkspace() => this._workspace = Directory.CreateTempSubdirectory("polypiler-perl-conformance-");

  [TearDown]
  public void DeleteWorkspace() => this._workspace?.Delete(true);

  protected override (ILanguageRunner Runner, RunnerInput Input) Fixture(VectorFile vectors) => this.Fixture(vectors, _arithmetic, null);

  protected override (ILanguageRunner Runner, RunnerInput Input, string RejectionCode) BrokenFixture(VectorFile vectors) {
    var (runner, input) = this.Fixture(vectors, "sub add { my $x = ; }\n1;\n", null);
    return (runner, input, PerlRunnerDiagnostics.Rejected.Code);
  }

  protected override (ILanguageRunner Runner, RunnerInput Input) EndlessFixture(VectorFile vectors)
    => this.Fixture(vectors, "sub add { 1 while 1 }\n1;\n", RunnerTesting.Limits(wallTime: TimeSpan.FromSeconds(3)));

  private (ILanguageRunner Runner, RunnerInput Input) Fixture(VectorFile vectors, string source, RunLimits? driverLimits)
    => (PerlRunnerCaseTests.Runner(this._workspace!.FullName, driverLimits),
      new(new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["arithmetic.pl"] = Encoding.UTF8.GetBytes(source) }, vectors.Export!, vectors.Signature!, "perl/5", TrustLevel.Trusted));

}
