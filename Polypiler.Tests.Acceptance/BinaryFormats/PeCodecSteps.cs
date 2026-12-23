using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.BinaryFormats;
using Polypiler.Core.BinaryFormats.Pe;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.BinaryFormats;

/// <summary>Binds the PE/COFF reader feature to the production codec and the LLVM oracle.</summary>
[Binding, Scope(Feature = "PE/COFF reader")]
public sealed class PeCodecSteps {

  private readonly PeCodecAcceptanceTests.PeFixture _fixture = new();
  private string _file = "";
  private BinaryResult<BinaryImage> _result = null!;

  [Given("^the PE calls fixture built for \"(x86|x64)\"$")]
  public void Build(string machine) {
    var require = Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable);
    foreach (var key in new[] { "clang", "lld", "llvm" })
      new RequiresToolchainAttribute(key).Check(require);
    var triple = machine == "x86" ? "i686-pc-windows-msvc" : "x86_64-pc-windows-msvc";
    this._file = this._fixture.Link("calls.exe", machine, this._fixture.Compile("calls.c", triple), "/entry:start");
  }

  [Given("^a managed test assembly$")]
  public void SelectManaged() => this._file = typeof(PeCodecSteps).Assembly.Location;

  [Given("^the corrupt PE fixture \"([^\"]+)\"$")]
  public void SelectCorrupt(string fixture)
    => this._file = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "native", "mach-bin-pe", "corrupt", fixture);

  [When("^the PE reader opens the fixture$")]
  public void Read() => this._result = new PeCodec().Read(File.ReadAllBytes(this._file), null, this._file);

  [Then("^the \"([^\"]+)\" image in \"([^\"]+)\" mode agrees with llvm-readobj$")]
  public void Compare(string isa, string mode) {
    Assert.That(this._result.Succeeded, Is.True);
    Assert.That(this._result.Problems, Is.Empty);
    var wide = isa == "x64";
    var expected = PeCodecAcceptanceTests.CompareImage(this._file, this._fixture.Oracle(this._file), isa, mode,
      wide ? 0x8664 : 0x14c, wide ? 0x20b : 0x10b);
    Assert.That(this._result.Value, Is.EqualTo(expected));
  }

  [Then("^PE reading fails with (PLY[0-9]+) mentioning \"([^\"]+)\"$")]
  public void Refusal(string code, string detail) {
    Assert.That(this._result.Succeeded, Is.False);
    var diagnostic = this._result.Problems.Single();
    Assert.That(diagnostic.Code, Is.EqualTo(code));
    Assert.That(diagnostic.Message, Does.Contain(detail));
  }

  [AfterScenario]
  public void Cleanup() => this._fixture.Dispose();

}
