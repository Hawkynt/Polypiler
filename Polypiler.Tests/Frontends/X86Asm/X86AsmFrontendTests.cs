using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.X86.Asm;
using Polypiler.Core.Frontends.X86.Asm.Syntax;

namespace Polypiler.Tests.Frontends.X86Asm;

/// <summary>The parse gate of x86 assembler text (#1684): a source or a listing by its extension, its diagnostics with their file and place, and the refusal to load naming #912.</summary>
[TestFixture]
public sealed class X86AsmFrontendTests {

  /// <summary>Only <c>.lst</c>, in any case, is a listing.</summary>
  [TestCase("a.lst", true)]
  [TestCase("A.LST", true)]
  [TestCase("a.asm", false)]
  [TestCase("a.s", false)]
  [TestCase("lst", false)]
  public void TheExtension_DecidesAListing(string file, bool listing) => Assert.That(X86AsmFrontend.IsListing(file), Is.EqualTo(listing));

  /// <summary>A source parses to its lines, without a diagnostic.</summary>
  [Test]
  public void ASource_Parses() {
    var result = X86AsmFrontend.Parse("a.asm", "bits 32\nnop\n");
    Assert.That((result.Listing!.Lines.Count, result.Diagnostics.Count), Is.EqualTo((2, 0)));
  }

  /// <summary>A listing is read by its columns.</summary>
  [Test]
  public void AListing_Parses() {
    var result = X86AsmFrontend.Parse("a.lst", "     1 00000000 90                              nop\n");
    Assert.That(result.Listing!.Lines.Single().Listing, Is.EqualTo(new AsmListingColumns(1, 0, "90")));
  }

  /// <summary>A refusal becomes the diagnostic of the file at its place, with its exit code.</summary>
  [Test]
  public void ARefusal_IsADiagnosticOfTheFile() {
    var result = X86AsmFrontend.Parse("a.asm", "nop\n  movq qx, qy\n");
    Assert.That(result.Listing, Is.Null);
    var diagnostic = result.Diagnostics.Single();
    Assert.That((diagnostic.Code, diagnostic.File, diagnostic.Line, diagnostic.Column, diagnostic.Message, diagnostic.ExitCode),
      Is.EqualTo(("PLY3782", "a.asm", 2, 3, "'movq' is not a known x86 mnemonic", (ExitCode?)ExitCode.InvalidSource)));
  }

  /// <summary>A file that parses is refused for translation, naming #912; one that does not keeps its own diagnostic.</summary>
  [Test]
  public void Import_RefusesToLoadUntilTheAssemblerExists() {
    var parsed = X86AsmFrontend.Import("dir/a.asm", "nop\nret\n");
    var diagnostic = parsed.Diagnostics.Single();
    Assert.That((diagnostic.Code, diagnostic.Message, diagnostic.ExitCode), Is.EqualTo(("PLY3784",
      "'a.asm' parsed as x86 assembler text (2 line(s)); assembling it to machine code is not supported yet (#912)", (ExitCode?)ExitCode.UnsupportedConstruct)));
    Assert.That(parsed.Listing, Is.Not.Null);
    Assert.That(X86AsmFrontend.Import("a.asm", "%define x").Diagnostics.Single().Code, Is.EqualTo("PLY3781"));
  }

  /// <summary>The arguments are checked.</summary>
  [Test]
  public void TheArguments_AreChecked() {
    Assert.That(() => X86AsmFrontend.Parse(null!, ""), Throws.ArgumentNullException);
    Assert.That(() => new X86AsmException(null!, default, 1), Throws.ArgumentNullException);
  }

  /// <summary>A refusal carries its descriptor and code.</summary>
  [Test]
  public void ARefusal_CarriesItsDescriptor() {
    var exception = new X86AsmException(AsmDiagnostics.Symbol, new AsmPosition(4, 2), 3, "x");
    Assert.That((exception.Descriptor, exception.Code, exception.At, exception.OracleLine, exception.Message), Is.EqualTo((AsmDiagnostics.Symbol, "PLY3783", new AsmPosition(4, 2), 3, "x")));
    Assert.That(exception.ToDiagnostic(null).File, Is.Null);
  }

}
