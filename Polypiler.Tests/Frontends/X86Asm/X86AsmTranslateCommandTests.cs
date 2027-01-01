using System.IO;
using NUnit.Framework;
using Polypiler.Cli;

namespace Polypiler.Tests.Frontends.X86Asm;

/// <summary>
/// <c>polypiler translate file.asm --from x86-asm</c> (#1684): the parse gate reports the refusal of
/// a text that does not parse with its own code and exit code, and refuses one that does with
/// <c>PLY3784</c>, naming #912, which assembles it.
/// </summary>
[TestFixture]
public sealed class X86AsmTranslateCommandTests {

  private string _directory = "";

  [SetUp]
  public void CreateDirectory() => this._directory = Directory.CreateTempSubdirectory("polypiler-x86-asm-").FullName;

  [TearDown]
  public void DeleteDirectory() => Directory.Delete(this._directory, recursive: true);

  private (int ExitCode, string Error) Translate(string name, string text) {
    var file = Path.Combine(this._directory, name);
    File.WriteAllText(file, text);
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(["translate", file, "--from", "x86-asm", "--to", "csharp", "--output", Path.Combine(this._directory, "out")], output, error);
    return (exitCode, error.ToString());
  }

  /// <summary>A file that parses is refused: assembling it is #912's.</summary>
  [Test]
  public void AFileThatParses_IsRefusedNamingTheAssembler() {
    var (exitCode, error) = this.Translate("routine.asm", "bits 32\nstart: mov eax, [esp+4]\n        ret\n");
    Assert.That(exitCode, Is.EqualTo(3));
    Assert.That(error, Does.Contain("PLY3784").And.Contain("'routine.asm' parsed as x86 assembler text (3 line(s)); assembling it to machine code is not supported yet (#912)"));
    Assert.That(Directory.Exists(Path.Combine(this._directory, "out")), Is.False);
  }

  /// <summary>A file that does not parse is refused with its diagnostic and place.</summary>
  [Test]
  public void AFileThatDoesNotParse_IsRefusedWhereItFails() {
    var (exitCode, error) = this.Translate("broken.asm", "nop\nmovq qx, qy\n");
    Assert.That(exitCode, Is.EqualTo(4));
    Assert.That(error, Does.Contain("PLY3782").And.Contain("'movq' is not a known x86 mnemonic").And.Contain("(2,1)").Or.Contain(":2:1"));
  }

  /// <summary>A listing is read by its extension.</summary>
  [Test]
  public void AListing_IsReadByItsExtension() {
    var (exitCode, error) = this.Translate("routine.lst", "     1 00000000 90                              nop\n");
    Assert.That((exitCode, error.Contains("(1 line(s))", System.StringComparison.Ordinal)), Is.EqualTo((3, true)));
  }

}
