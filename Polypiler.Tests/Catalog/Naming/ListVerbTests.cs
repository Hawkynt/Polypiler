using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling;
using Polypiler.Tooling.Catalog;
using Polypiler.Tooling.Commands;

namespace Polypiler.Tests.Catalog.Naming;

/// <summary><c>polypiler-tooling catalog list</c> (#601).</summary>
[TestFixture]
public sealed class ListVerbTests {

  private static readonly string _root = PrototypeFixture.RepositoryRoot;
  private const string Fixture = "tests/fixtures/catalog/naming/catalog";

  private static (int Code, string Output, string Error) Run(Func<string?> locate, params string[] args) {
    using var output = new StringWriter();
    using var error = new StringWriter();
    var code = new ListVerb(_root, locate).Run(args, output, error);
    return (code, output.ToString().ReplaceLineEndings("\n"), error.ToString().ReplaceLineEndings("\n"));
  }

  private static (int Code, string Output, string Error) Run(params string[] args) => Run(() => null, ["--catalog", Fixture, .. args]);

  [Test]
  public void WithoutASelector_EveryEntryIsListed() {
    var (code, output, error) = Run();
    Assert.That((code, error), Is.EqualTo((0, "")));
    Assert.That(output, Is.EqualTo("checksum.adler32\nchecksum.crc32\ncolor.dithering.bayer-8x8\ncolor.dithering.floyd-steinberg\n"
      + "file-formats.images.raster.qoi.reader\nfile-formats.images.raster.windows-bmp.reader\nfile-formats.images.raster.windows-bmp.writer\n"));
  }

  /// <summary>The evidence of the issue: the namespace selector mapped for C#.</summary>
  [Test]
  public void ANamespace_IsListedWithItsNames() {
    var (code, output, _) = Run("--select", "file-formats.images", "--map", "csharp");
    Assert.That((code, output), Is.EqualTo((0,
      "file-formats.images.raster.qoi.reader Hawkynt.FileFormats.Images.Raster.Qoi.Reader\n"
      + "file-formats.images.raster.windows-bmp.reader Hawkynt.FileFormats.Images.Raster.WindowsBmp.Reader\n"
      + "file-formats.images.raster.windows-bmp.writer Hawkynt.FileFormats.Images.Raster.WindowsBmp.Writer\n")));
  }

  /// <summary>Test design 11 on the command line.</summary>
  [TestCase("Acme", "checksum.adler32 Acme.Checksum.Adler32\n")]
  [TestCase("", "checksum.adler32 Checksum.Adler32\n")]
  public void TheRoot_IsTheOptionsValue(string root, string line)
    => Assert.That(Run("--select", "checksum.adler32", "--map", "csharp", "--root-namespace", root), Is.EqualTo((0, line, "")));

  /// <summary>Test design 12 and 13: an invalid selector exits 2, one that matches nothing exits 1.</summary>
  [TestCase("a..b", 2, "PLY0901: selector 'a..b' is not valid: segment 2 is empty")]
  [TestCase("A.b", 2, "PLY0901: selector 'A.b' is not valid")]
  [TestCase("", 2, "PLY0901: selector '' is not valid: it is empty")]
  [TestCase("audio.codecs", 1, "PLY0901: selector 'audio.codecs' matches no catalogue entry")]
  [TestCase("file-formats.images.raster.*", 1, "PLY0901: selector 'file-formats.images.raster.*' matches no catalogue entry")]
  public void ARefusedSelector_IsPLY0901(string selector, int exit, string message) {
    var (code, output, error) = Run("--select", selector);
    Assert.That((code, output), Is.EqualTo((exit, "")));
    Assert.That(error, Does.Contain(message));
  }

  /// <summary>Test design 16 and the other usage errors.</summary>
  [TestCase(new[] { "--map", "cobol" }, "PLY0003: unknown language 'cobol' for '--map': csharp, visualbasic,")]
  [TestCase(new[] { "--root-namespace", "1x" }, "PLY0003: '1x' is no root namespace")]
  [TestCase(new[] { "--frobnicate", "x" }, "unknown option '--frobnicate'")]
  [TestCase(new[] { "--map" }, "option '--map' requires a value")]
  [TestCase(new[] { "--map", "c", "--map", "go" }, "option '--map' is given more than once")]
  public void AUsageError_Exits2(string[] args, string message) {
    var (code, output, error) = Run(args);
    Assert.That((code, output), Is.EqualTo((Program.UsageError, "")));
    Assert.That(error, Does.Contain(message));
  }

  [Test]
  public void WithoutCatalog_TheLocatorDecides() {
    Assert.That(Run(() => Path.Combine(_root, "tests", "fixtures", "catalog", "naming", "catalog"), "--select", "checksum").Output, Is.EqualTo("checksum.adler32\nchecksum.crc32\n"));
    var (code, _, error) = Run(() => null);
    Assert.That((code, error.Contains("no catalogue found", StringComparison.Ordinal)), Is.EqualTo((Program.UsageError, true)));
  }

  [Test]
  public void ABrokenCatalogue_IsPLY0900() {
    var (code, output, error) = Run(() => null, "--catalog", "tests/fixtures/catalog/model/reference-not-blocked");
    Assert.That((code, output), Is.EqualTo((1, "")));
    Assert.That(error, Does.Contain("PLY0900: catalogue entry 'checksum.adler32' violates rule 'use-requires-blocked'"));
  }

  [Test]
  public void AnUnreadablePolicy_IsReported() {
    var tree = Directory.CreateTempSubdirectory("polypiler-list-policy-").FullName;
    try {
      Directory.CreateDirectory(Path.Combine(tree, "tooling", "licensing"));
      File.WriteAllText(Path.Combine(tree, "tooling", "licensing", "policy.yaml"), "schema: [");
      Directory.CreateDirectory(Path.Combine(tree, "cat"));
      using var output = new StringWriter();
      using var error = new StringWriter();
      Assert.That(new ListVerb(tree, () => null).Run(["--catalog", "cat"], output, error), Is.EqualTo(1));
      Assert.That(error.ToString(), Does.Contain("not YAML"));
    } finally {
      Directory.Delete(tree, true);
    }
  }

  [Test]
  public void TheCatalogCommand_DispatchesList() {
    using var output = new StringWriter();
    using var error = new StringWriter();
    Assert.That(new CatalogCommand(_root).Run(["list", "--catalog", Fixture, "--select", "color.dithering.*"], output, error), Is.Zero);
    Assert.That(output.ToString().ReplaceLineEndings("\n"), Is.EqualTo("color.dithering.bayer-8x8\ncolor.dithering.floyd-steinberg\n"));
  }

  [Test]
  public void NullArguments_AreRefused() {
    var verb = new ListVerb();
    Assert.That(() => verb.Run(null!, TextWriter.Null, TextWriter.Null), Throws.ArgumentNullException);
    Assert.That(() => verb.Run([], null!, TextWriter.Null), Throws.ArgumentNullException);
    Assert.That(() => verb.Run([], TextWriter.Null, null!), Throws.ArgumentNullException);
  }

}
