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

/// <summary>The language-independent runner contract, met by the PHP runner on the locked php with fixtures of <c>add</c> and <c>div</c>.</summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("pyperl")]
[RequiresToolchain(PhpRunner.Toolchain)]
public sealed class PhpRunnerTests : LanguageRunnerConformance {

  /// <summary>u32 addition wraps by masking; i32 division truncates toward zero with intdiv, which divides by zero with DivisionByZeroError.</summary>
  private const string _arithmetic = """
    <?php

    function add(int $a, int $b): int { return ($a + $b) & 0xFFFFFFFF; }

    function div(int $a, int $b): int { return intdiv($a, $b); }

    """;

  private DirectoryInfo? _workspace;

  [SetUp]
  public void CreateWorkspace() => this._workspace = Directory.CreateTempSubdirectory("polypiler-php-conformance-");

  [TearDown]
  public void DeleteWorkspace() => this._workspace?.Delete(true);

  protected override (ILanguageRunner Runner, RunnerInput Input) Fixture(VectorFile vectors) => this.Fixture(vectors, _arithmetic, null);

  protected override (ILanguageRunner Runner, RunnerInput Input, string RejectionCode) BrokenFixture(VectorFile vectors) {
    var (runner, input) = this.Fixture(vectors, "<?php function add(int $a, int $b { }\n", null);
    return (runner, input, PhpRunnerDiagnostics.Rejected.Code);
  }

  protected override (ILanguageRunner Runner, RunnerInput Input) EndlessFixture(VectorFile vectors)
    => this.Fixture(vectors, "<?php function add(int $a, int $b): int { while (true) {} }\n", RunnerTesting.Limits(wallTime: TimeSpan.FromSeconds(3)));

  private (ILanguageRunner Runner, RunnerInput Input) Fixture(VectorFile vectors, string source, RunLimits? driverLimits)
    => (PhpRunnerCaseTests.Runner(this._workspace!.FullName, driverLimits),
      new(new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["arithmetic.php"] = Encoding.UTF8.GetBytes(source) }, vectors.Export!, vectors.Signature!, "php/8.5", TrustLevel.Trusted));

}
