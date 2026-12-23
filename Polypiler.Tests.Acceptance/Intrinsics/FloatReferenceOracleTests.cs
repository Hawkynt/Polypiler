using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.Intrinsics;

/// <summary>
/// The independent oracle of the reference vectors (#650): <c>tests/vectors/float/generate/crosscheck.py</c>
/// re-derives the vectors with mpmath at 400 and 800 bits, and its self-test, a 60-bit run on the hard
/// cases of <c>exp.f64.txt</c>, must fail and name the input (test design 8).
/// </summary>
[TestFixture, Category("ExternalInterop"), Category("Slow"), Layer("pyperl")]
[RequiresToolchain(Toolchain)]
public sealed class FloatReferenceOracleTests {

  /// <summary>The toolchain key of the oracle.</summary>
  public const string Toolchain = "mpmath";

  private static readonly string _script = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "vectors", "float", "generate", "crosscheck.py");

  /// <summary>Every committed vector file agrees with mpmath, every special and edge record and a sample of the others.</summary>
  [Test]
  public void EveryVectorFile_AgreesWithMpmath() {
    var (exit, output) = Run("--sample", "300");
    Assert.That(exit, Is.Zero, output);
    Assert.That(output, Does.Contain("mpmath 1.4.1").And.Contain(", 0 disagree\n").And.Not.Contain("precision check failed"));
  }

  /// <summary>Test design 8: a run at 60 bits disagrees with the one at 400 bits, and the input is named.</summary>
  [Test]
  public void SixtyBitRun_FailsThePrecisionCheck_NamingTheInput() {
    var (exit, output) = Run("--self-test");
    Assert.That(exit, Is.Not.Zero, output);
    Assert.That(output, Does.Match(@"precision check failed for exp\(0x[0-9a-f]{16}\)"));
  }

  private static (int Exit, string Output) Run(params string[] arguments) {
    var python = new ToolchainLocator(ToolchainLock.Load(Path.Combine(PrototypeFixture.RepositoryRoot, ToolchainLock.RepositoryPath)), new ProcessRunner()).Probe(Toolchain).Path!;
    var start = new ProcessStartInfo(python) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    start.ArgumentList.Add(_script);
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return (process.ExitCode, output.Replace("\r\n", "\n", System.StringComparison.Ordinal) + error.Result);
  }

}
