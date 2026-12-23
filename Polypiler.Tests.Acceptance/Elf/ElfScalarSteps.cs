using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Elf;

/// <summary>Binds the ELF scalar CLI and generated C# scenarios.</summary>
[Binding, Scope(Feature = "Lift a Linux x86-64 scalar ELF executable")]
public sealed class ElfScalarSteps {

  private string _input = "";
  private string _output = "";
  private int _exit;
  private string _diagnostics = "";

  [Given("^the pinned scalar ELF64 executable$")]
  public void Select() {
    this._input = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "native", "elf-x64-scalar", "scalar.elf");
    this._output = Directory.CreateTempSubdirectory("polypiler-elf-scalar-").FullName;
  }

  [When("^the ELF export \"([^\"]+)\" is translated to C#$")]
  public void Translate(string export) {
    using var stdout = new StringWriter();
    using var stderr = new StringWriter();
    this._exit = Program.Run(
      ["translate", this._input, "--from", "elf", "--export", export, "--to", "csharp", "--opt", "none", "--output", this._output],
      stdout, stderr);
    this._diagnostics = stderr.ToString();
  }

  [Then("^the compiled recovered C# returns (-?[0-9]+)$")]
  public void Invoke(int expected) {
    Assert.That(this._exit, Is.Zero, this._diagnostics);
    var source = File.ReadAllText(Directory.EnumerateFiles(this._output, "*.cs").Single());
    var module = GeneratedCSharp.Compile(source, checkOverflow: true);
    Assert.That(module.Method("Run").Invoke(null, null), Is.EqualTo(expected));
  }

  [Then("^translation reports (PLY[0-9]+) and writes no C# file$")]
  public void Refused(string diagnostic) {
    Assert.That(this._exit, Is.Not.Zero);
    Assert.That(this._diagnostics, Does.Contain(diagnostic));
    Assert.That(Directory.EnumerateFiles(this._output, "*.cs"), Is.Empty);
  }

  [AfterScenario]
  public void Cleanup() {
    if (Directory.Exists(this._output))
      Directory.Delete(this._output, recursive: true);
  }

}
