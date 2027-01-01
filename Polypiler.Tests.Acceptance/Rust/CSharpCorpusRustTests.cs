using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Tooling.Corpus;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>The Rust driver of the C# corpus harness (#2886) on the pinned cargo: a span, a byte, signed and unsigned integers up to 64 bits, each result that of the original; bytes as a result and inputs the original rejects (#2944).</summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class CSharpCorpusRustTests {

  [Test]
  [RequiresToolchain("rust")]
  public void MiniCorpus_PassesEveryCase([Values("mini.mixer", "mini.codec")] string entry) => PassesEveryCase(KatTarget.Rust, entry);

  /// <summary>Checks an entry of the mini corpus on a target with the real toolchains.</summary>
  internal static void PassesEveryCase(KatTarget target, string id) {
    var root = Directory.CreateTempSubdirectory("polypiler-corpus-csharp-").FullName;
    try {
      var harness = new CSharpCorpusHarness(new ProcessRunner(), CSharpCorpusSteps.Polypiler(), CSharpMiniCorpus.Create(root), root, Path.Combine(root, "work"));
      var row = harness.Check(CSharpCorpusList.Load(root).Entries.Single(entry => entry.Id == id), [target]);
      Assert.That((row.Targets[0].AllPassed, row.Targets[0].Passed), Is.EqualTo((true, row.Cases)), KatReport.Status(row.Targets[0]));
    } finally {
      Directory.Delete(root, true);
    }
  }

}
