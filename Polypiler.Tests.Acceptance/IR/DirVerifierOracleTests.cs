using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.DataFlow.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>
/// The verifier of DIR (#130) against LLVM's: every fixture under <c>tests/fixtures/dataflow/verifier</c> has
/// an LLVM IR twin, with phis for block parameters and the callee's type on every call, which
/// <c>opt -passes=verify</c> accepts exactly when <c>DirVerifier</c> does; and the dominator tree of every valid
/// fixture is the one <c>opt -passes='print&lt;domtree&gt;'</c> prints. Linux only: the job of the native layer
/// installs the whole of LLVM there, while on macOS and Windows it extracts tools that do not include opt.
/// </summary>
[TestFixture, Layer("native"), Category("Acceptance"), Category("ExternalInterop"), Platform("Linux")]
[RequiresToolchain("llvm")]
public sealed class DirVerifierOracleTests {

  private static IEnumerable<TestCaseData> Fixtures()
    => new[] { "valid", "invalid" }.SelectMany(verdict => DirVerifierFixtures.Names(verdict).Select(name => new TestCaseData(verdict, name).SetName($"{verdict}/{name}")));

  private static IEnumerable<string> Valid() => DirVerifierFixtures.Names("valid");

  [TestCaseSource(nameof(Fixtures))]
  public void OptAndDirVerifier_GiveTheSameVerdict(string verdict, string name) {
    var (exit, _, error) = Opt(Path.Combine(DirVerifierFixtures.Folder(verdict), name + ".ll"), "-passes=verify");
    var verification = DirVerifierFixtures.Verify(verdict, name);
    TestContext.Out.WriteLine($"{verdict}/{name}: opt {(exit == 0 ? "accepts" : "rejects")}, DirVerifier {(verification.IsValid ? "accepts" : "rejects")}");
    Assert.That((exit == 0, verification.IsValid), Is.EqualTo((verdict == "valid", verdict == "valid")), error + string.Join("\n", verification.Diagnostics));
  }

  [TestCaseSource(nameof(Valid))]
  public void TheDominatorTree_IsLlvms(string name) {
    var (exit, output, error) = Opt(Path.Combine(DirVerifierFixtures.Folder("valid"), name + ".ll"), "-passes=print<domtree>");
    Assert.That(exit, Is.Zero, error);
    var llvm = DirVerifierFixtures.ParseDominatorTrees(output + error);
    foreach (var function in DirVerifierFixtures.Module("valid", name).Functions) {
      var ours = DirVerifierFixtures.DominatorsOf(function);
      TestContext.Out.WriteLine($"{name}/{function.Name}: " + string.Join(", ", ours.Select(pair => $"{pair.Key}<-{(pair.Value.Length == 0 ? "root" : pair.Value)}")));
      Assert.That(ours, Is.EqualTo(llvm[function.Name]), function.Name);
    }
  }

  private static (int Exit, string Output, string Error) Opt(string path, string passes) {
    var start = new ProcessStartInfo("opt", [passes, "-disable-output", path]) { RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return (process.ExitCode, output, error.Result);
  }

}
