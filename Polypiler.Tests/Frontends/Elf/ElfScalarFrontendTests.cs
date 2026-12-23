using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Elf;

[TestFixture]
public sealed class ElfScalarFrontendTests {

  private static string PinnedFile => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "native", "elf-x64-scalar", "scalar.elf");

  [Test]
  public void RecoverThePinnedElfCallChain() {
    var image = File.ReadAllBytes(PinnedFile);
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(image)),
      Is.EqualTo("17a2a0e4c738c76e27627b2d13e81937b9c34a4dbe1b77d6555b853091266655"));
    Assert.That(Recover(image), Is.EqualTo(42));
  }

  [Test]
  public void RecoveredAdditionWrapsAtTheNativeWidth() {
    var image = File.ReadAllBytes(PinnedFile);
    // The native run function places its arguments in EDI and ESI with imm32 MOVs.
    BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x165), int.MaxValue);
    BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x16A), 1);
    Assert.That(Recover(image), Is.EqualTo(int.MinValue));
  }

  [TestCase(0x18A, 0x0F, "PLY4090", "0x20118A")]
  [TestCase(0x184, 0xBB, "PLY4091", "0x201184")]
  [TestCase(0x185, 0xD8, "PLY4091", "function")]
  [TestCase(0x185, 0xF7, "PLY4091", "recursive")]
  [TestCase(0x149, 0xF4, "PLY4091", "uninitialized")]
  [TestCase(0x169, 0xB9, "PLY4091", "uninitialized")]
  public void UnsupportedInstructionsAndDataflowRefuseTheWholeResult(int offset, int value, string diagnostic, string detail) {
    var image = File.ReadAllBytes(PinnedFile);
    image[offset] = (byte)value;
    using var scratch = new Workspace(image);
    var outcome = scratch.Translate("polypiler_run");
    Assert.That(outcome.Exit, Is.Not.Zero);
    Assert.That(outcome.Error, Does.Contain(diagnostic).And.Contain(detail));
    Assert.That(scratch.Sources, Is.Empty);
  }

  [TestCase(null, "PLY0003")]
  [TestCase("polypiler_run,_start", "PLY0003")]
  [TestCase("polypiler_run,", "PLY0003")]
  [TestCase(" ", "PLY0003")]
  [TestCase("missing", "PLY4091")]
  [TestCase("_start", "PLY4091")]
  public void TheElfFrontendRequiresAnExplicitSupportedExport(string? export, string diagnostic) {
    using var scratch = new Workspace(File.ReadAllBytes(PinnedFile));
    var outcome = scratch.Translate(export);
    Assert.That(outcome.Exit, Is.Not.Zero);
    Assert.That(outcome.Error, Does.Contain(diagnostic));
    Assert.That(scratch.Sources, Is.Empty);
  }

  [Test]
  public void ElfErrorsRetainTheirLoaderDiagnostic() {
    using var scratch = new Workspace([0x7F, (byte)'E', (byte)'L', (byte)'F']);
    var outcome = scratch.Translate("polypiler_run");
    Assert.That(outcome.Exit, Is.Not.Zero);
    Assert.That(outcome.Error, Does.Contain("PLY4060"));
    Assert.That(scratch.Sources, Is.Empty);
  }

  private static object? Recover(byte[] image) {
    using var scratch = new Workspace(image);
    var outcome = scratch.Translate("polypiler_run");
    Assert.That(outcome.Exit, Is.Zero, outcome.Error);
    var source = File.ReadAllText(scratch.Sources.Single());
    return GeneratedCSharp.Compile(source, checkOverflow: true).Method("Run").Invoke(null, null);
  }

  private sealed class Workspace : IDisposable {

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("polypiler-elf-scalar-");
    private readonly string _input;
    private readonly string _output;

    public Workspace(byte[] bytes) {
      this._input = Path.Combine(this._directory.FullName, "input.elf");
      this._output = Path.Combine(this._directory.FullName, "out");
      File.WriteAllBytes(this._input, bytes);
    }

    public string[] Sources => Directory.Exists(this._output) ? Directory.GetFiles(this._output, "*.cs") : [];

    public (int Exit, string Error) Translate(string? export) {
      using var stdout = new StringWriter();
      using var stderr = new StringWriter();
      string[] args = ["translate", this._input, "--from", "elf", "--to", "csharp", "--opt", "none", "--output", this._output];
      if (export is not null)
        args = [.. args, "--export", export];
      var code = Program.Run(args, stdout, stderr);
      return (code, stderr.ToString());
    }

    public void Dispose() => this._directory.Delete(recursive: true);

  }

}
