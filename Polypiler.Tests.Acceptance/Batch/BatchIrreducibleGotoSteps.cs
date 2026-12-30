using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Batch;

/// <summary>Binds the scenarios of Batch GOTO flow through the shared structurer (#2226).</summary>
[Binding, Scope(Feature = "Irreducible GOTO flow in Batch")]
public sealed class BatchIrreducibleGotoSteps {

  private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
  private string _source = "";
  private string _errors = "";
  private int _status;

  /// <summary>The fixture whose one loop is entered at two labels.</summary>
  [Given("^the Batch fixture irreducible-goto\\.bat, which enters its loop at :A when entry is 1 and at :B when entry is 2$")]
  public void TwoEntries() => this._source = File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "batch", "irreducible-goto.bat"));

  /// <summary>A kernel that skips one assignment with a forward GOTO.</summary>
  [Given("^a Batch kernel with one forward \"goto end\"$")]
  public void ForwardGoto()
    => this._source = "@echo off\r\nsetlocal EnableExtensions DisableDelayedExpansion\r\nset /a \"x=1\"\r\ngoto end\r\nset /a \"x=2\"\r\n:end\r\nexit /b %x%\r\n";

  /// <summary>Translates the script to C#.</summary>
  [When("^it is translated to C# under the cmd profile$")]
  public void Translate() {
    var source = Path.Combine(this._directory.FullName, "kernel.bat");
    File.WriteAllText(source, this._source);
    using var errors = new StringWriter();
    this._status = Program.Run(["translate", source, "--from", "batch", "--to", "csharp", "--opt", "none",
      "--output", this.Output], TextWriter.Null, errors);
    this._errors = errors.ToString();
  }

  /// <summary>The translation returns the status, and so does cmd where it is installed.</summary>
  [Then("^the native and translated results are both ([0-9]+)$")]
  public void SameStatus(int expected) {
    this.TranslatedResult(expected);
    new RequiresToolchainAttribute("cmd").Check(Environment.GetEnvironmentVariable("POLYPILER_REQUIRE_TOOLCHAINS"));
    Assert.That(BatchFrontendNativeTests.NativeStatus(this._source), Is.EqualTo(expected));
  }

  /// <summary>The translation returns the status.</summary>
  [Then("^the translated result is ([0-9]+)$")]
  public void TranslatedResult(int expected) {
    Assert.That(this._status, Is.Zero, this._errors);
    Assert.That(GeneratedCSharp.Compile(this.Generated, checkOverflow: true).Method("Run").Invoke(null, null), Is.EqualTo(expected));
  }

  /// <summary>The translation reports the dispatch form, and the C# has its loop.</summary>
  [Then("^PLY4103 reports the dispatch form$")]
  public void Dispatched() {
    Assert.That(this._errors, Does.Contain("PLY4103").And.Contain("'Run': structured through a dispatch loop (an irreducible loop)"));
    Assert.That(this.Generated, Does.Contain("switch (label)"));
  }

  /// <summary>Neither the diagnostics nor the C# show a dispatch loop.</summary>
  [Then("^no dispatch loop is produced$")]
  public void NotDispatched() {
    Assert.That(this._errors, Does.Not.Contain("PLY4103"));
    Assert.That(this.Generated, Does.Not.Contain("switch"));
  }

  private string Output => Path.Combine(this._directory.FullName, "out");

  private string Generated => File.ReadAllText(Directory.EnumerateFiles(this.Output, "*.cs").Single());

  /// <summary>Removes the scenario's files.</summary>
  [AfterScenario]
  public void CleanUp() => this._directory.Delete(recursive: true);

}
