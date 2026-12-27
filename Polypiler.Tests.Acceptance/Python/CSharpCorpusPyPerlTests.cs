using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Rust;
using Polypiler.Tooling.Cipher;

namespace Polypiler.Tests.Acceptance.Python;

/// <summary>The Python and Perl drivers of the C# corpus harness (#2886, #2944) on the pinned interpreters, on the same cases as <see cref="CSharpCorpusRustTests"/>.</summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("pyperl")]
public sealed class CSharpCorpusPyPerlTests {

  [Test]
  [RequiresToolchain("python")]
  public void MiniCorpus_PassesEveryCaseOnPython([Values("mini.mixer", "mini.codec")] string entry) => CSharpCorpusRustTests.PassesEveryCase(KatTarget.Python, entry);

  [Test]
  [RequiresToolchain("perl")]
  public void MiniCorpus_PassesEveryCaseOnPerl([Values("mini.mixer", "mini.codec")] string entry) => CSharpCorpusRustTests.PassesEveryCase(KatTarget.Perl, entry);

}
