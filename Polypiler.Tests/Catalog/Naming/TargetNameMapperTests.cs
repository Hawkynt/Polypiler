using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Catalog;
using Polypiler.Catalog.Naming;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Catalog.Naming;

/// <summary>The mapping of catalogue IDs to target names (#601), and the reserved words it reads.</summary>
[TestFixture]
public sealed class TargetNameMapperTests {

  private static readonly AlgorithmId _bmp = AlgorithmId.Parse("file-formats.images.raster.windows-bmp.reader");

  /// <summary>Test design 4: each row of the mapping table.</summary>
  [TestCase("csharp", "Hawkynt.FileFormats.Images.Raster.WindowsBmp.Reader")]
  [TestCase("visualbasic", "Hawkynt.FileFormats.Images.Raster.WindowsBmp.Reader")]
  [TestCase("java", "hawkynt.fileformats.images.raster.windowsbmp.reader")]
  [TestCase("kotlin", "hawkynt.fileformats.images.raster.windowsbmp.reader")]
  [TestCase("rust", "hawkynt::file_formats::images::raster::windows_bmp::reader")]
  [TestCase("python", "hawkynt.file_formats.images.raster.windows_bmp.reader")]
  [TestCase("perl", "Hawkynt::FileFormats::Images::Raster::WindowsBmp::Reader")]
  [TestCase("ruby", "Hawkynt::FileFormats::Images::Raster::WindowsBmp::Reader")]
  [TestCase("php", @"Hawkynt\FileFormats\Images\Raster\WindowsBmp\Reader")]
  [TestCase("javascript", "@hawkynt/file-formats/images/raster/windows-bmp/reader")]
  [TestCase("typescript", "@hawkynt/file-formats/images/raster/windows-bmp/reader")]
  [TestCase("go", "hawkynt/fileformats/images/raster/windowsbmp/reader")]
  [TestCase("c", "hawkynt_file_formats_images_raster_windows_bmp_reader")]
  [TestCase("cpp", "hawkynt::file_formats::images::raster::windows_bmp::reader")]
  [TestCase("delphi", "Hawkynt.FileFormats.Images.Raster.WindowsBmp.Reader")]
  [TestCase("powerbasic", "HAWKYNT_FILEFORMATS_IMAGES_RASTER_WINDOWSBMP_READER")]
  [TestCase("freebasic", "HAWKYNT_FILEFORMATS_IMAGES_RASTER_WINDOWSBMP_READER")]
  public void EveryLanguage_RendersTheTableRow(string language, string rendered) {
    var name = TargetNameMapper.Map(_bmp, language);
    Assert.That((name.Rendered, name.ToString(), name.Segments.Length), Is.EqualTo((rendered, rendered, 6)));
    Assert.That(TargetNameMapper.IsLanguage(language), Is.True);
  }

  [Test]
  public void TheLanguages_AreTheTableInOrder() {
    Assert.That(TargetNameMapper.Languages, Is.EqualTo(new[] {
      "csharp", "visualbasic", "java", "kotlin", "rust", "python", "perl", "ruby", "php", "javascript", "typescript", "go", "c", "cpp", "delphi", "powerbasic", "freebasic" }));
    Assert.That(ReservedWords.Embedded.Languages, Is.EquivalentTo(TargetNameMapper.Languages), "every language has its reserved words, and no other is listed");
  }

  /// <summary>Test design 5: a segment with digits and a hyphen.</summary>
  [TestCase("csharp", "Bayer8x8")]
  [TestCase("rust", "bayer_8x8")]
  [TestCase("java", "bayer8x8")]
  [TestCase("javascript", "bayer-8x8")]
  [TestCase("freebasic", "BAYER8X8")]
  public void DigitsAfterAHyphen_KeepTheirSpelling(string language, string last)
    => Assert.That(TargetNameMapper.Map(AlgorithmId.Parse("color.dithering.bayer-8x8"), language).Segments[^1], Is.EqualTo(last));

  /// <summary>Test design 6: a reserved word as a segment gets the suffix '_'.</summary>
  [TestCase("encoding.type", "rust", "hawkynt::encoding::type_")]
  [TestCase("cipher.class", "java", "hawkynt.cipher.class_")]
  [TestCase("cipher.class", "csharp", "Hawkynt.Cipher.Class")]
  [TestCase("cipher.class", "visualbasic", "Hawkynt.Cipher.Class_")]
  [TestCase("encoding.type", "delphi", "Hawkynt.Encoding.Type_")]
  [TestCase("encoding.type", "go", "hawkynt/encoding/type_")]
  [TestCase("text.package", "kotlin", "hawkynt.text.package_")]
  [TestCase("text.fn", "php", @"Hawkynt\Text\Fn_")]
  [TestCase("text.import", "python", "hawkynt.text.import_")]
  [TestCase("text.class", "cpp", "hawkynt::text::class_")]
  [TestCase("text.class", "javascript", "@hawkynt/text/class")]
  public void AReservedWord_GetsTheSuffix(string id, string language, string rendered)
    => Assert.That(TargetNameMapper.Map(AlgorithmId.Parse(id), language).Rendered, Is.EqualTo(rendered));

  [Test]
  public void AReservedRoot_GetsTheSuffixToo()
    => Assert.That(TargetNameMapper.Map(AlgorithmId.Parse("checksum.adler32"), "java", "Class").Rendered, Is.EqualTo("class_.checksum.adler32"));

  /// <summary>Test design 10: a segment that starts with a digit is prefixed.</summary>
  [TestCase("csharp", "Hawkynt.Cipher.Block.N3way")]
  [TestCase("java", "hawkynt.cipher.block.n3way")]
  [TestCase("powerbasic", "HAWKYNT_CIPHER_BLOCK_N3WAY")]
  [TestCase("rust", "hawkynt::cipher::block::n3way")]
  public void ALeadingDigit_IsPrefixed(string language, string rendered)
    => Assert.That(TargetNameMapper.MapNamespace("cipher.block.3way", language).Rendered, Is.EqualTo(rendered));

  /// <summary>Test design 11: a custom root and an empty one.</summary>
  [TestCase("csharp", "Acme", "Acme.Checksum.Adler32")]
  [TestCase("csharp", "acme", "Acme.Checksum.Adler32")]
  [TestCase("csharp", "PolyCorp", "PolyCorp.Checksum.Adler32")]
  [TestCase("java", "PolyCorp", "polycorp.checksum.adler32")]
  [TestCase("javascript", "Acme", "@acme/checksum/adler32")]
  [TestCase("freebasic", "Acme", "ACME_CHECKSUM_ADLER32")]
  [TestCase("csharp", "", "Checksum.Adler32")]
  [TestCase("javascript", "", "checksum/adler32")]
  [TestCase("rust", "", "checksum::adler32")]
  public void TheRoot_IsTheFirstSegment(string language, string root, string rendered) {
    var name = TargetNameMapper.Map(AlgorithmId.Parse("checksum.adler32"), language, root);
    Assert.That((name.Rendered, name.Segments.Length), Is.EqualTo((rendered, root.Length == 0 ? 2 : 3)));
  }

  [TestCase("file-formats.images", "csharp", "Hawkynt.FileFormats.Images")]
  [TestCase("checksum", "python", "hawkynt.checksum")]
  [TestCase("", "csharp", "Hawkynt")]
  public void ANamespace_FollowsTheSameRule(string path, string language, string rendered)
    => Assert.That(TargetNameMapper.MapNamespace(path, language).Rendered, Is.EqualTo(rendered));

  [Test]
  public void AnEmptyNamespaceUnderAnEmptyRoot_RendersEmpty() {
    var name = TargetNameMapper.MapNamespace("", "csharp", "");
    Assert.That((name.Segments.IsEmpty, name.Rendered), Is.EqualTo((true, "")));
  }

  /// <summary>Test design 16 and the argument checks.</summary>
  [Test]
  public void BadArguments_AreRefused() {
    var adler = AlgorithmId.Parse("checksum.adler32");
    Assert.That(() => TargetNameMapper.Map(adler, "cobol"), Throws.ArgumentException.With.Message.Contains("'cobol' is no language of the mapping"));
    Assert.That(() => TargetNameMapper.Map(adler, null!), Throws.ArgumentNullException);
    Assert.That(() => TargetNameMapper.Map(adler, "csharp", null!), Throws.ArgumentNullException);
    Assert.That(() => TargetNameMapper.Map(default, "csharp"), Throws.ArgumentException.With.Message.Contains("default value"));
    foreach (var root in new[] { "1Acme", "Ac-me", "Ac.me", "Äcme", "_" })
      Assert.That(() => TargetNameMapper.Map(adler, "csharp", root), Throws.ArgumentException.With.Message.Contains("is no root"), root);
    foreach (var path in new[] { "a..b", "A.b", ".a", "a.", "-a", "a.b_c" })
      Assert.That(() => TargetNameMapper.MapNamespace(path, "csharp"), Throws.ArgumentException.With.Message.Contains("is no category path"), path);
    Assert.That(() => TargetNameMapper.MapNamespace(null!, "csharp"), Throws.ArgumentNullException);
    Assert.That((TargetNameMapper.IsLanguage(null), TargetNameMapper.IsLanguage("cobol"), TargetNameMapper.IsRoot(null), TargetNameMapper.IsRoot(""), TargetNameMapper.IsRoot("A1")),
      Is.EqualTo((false, false, false, true, true)));
  }

  [Test]
  public void TargetNames_CompareByValue() {
    var first = TargetNameMapper.Map(_bmp, "csharp");
    var second = TargetNameMapper.Map(_bmp, "csharp");
    var shorter = new TargetName([.. first.Segments.Take(5)], first.Rendered);
    TargetName? none = null;
    Assert.That((first.Equals(second), first.GetHashCode() == second.GetHashCode(), first.Equals(shorter), first.Equals(none), first == TargetNameMapper.Map(_bmp, "java")),
      Is.EqualTo((true, true, false, false, false)));
  }

  [Test]
  public void TheEmbeddedWords_AreTheCommittedDocument() {
    var committed = ReservedWords.Parse(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, ReservedWords.DocumentPath)));
    Assert.That(committed.Languages, Is.EqualTo(ReservedWords.Embedded.Languages));
    foreach (var language in committed.Languages)
      foreach (var word in new[] { "class", "Class", "type", "fn", "package", "import", "int", "Type" })
        Assert.That(committed.IsReserved(language, word), Is.EqualTo(ReservedWords.Embedded.IsReserved(language, word)), $"{language} {word}");
  }

  [Test]
  public void ReservedWords_MatchWithTheLanguagesCase() {
    var words = ReservedWords.Embedded;
    Assert.That((words.IsReserved("csharp", "class"), words.IsReserved("csharp", "Class"), words.IsReserved("visualbasic", "CLASS"), words.IsReserved("delphi", "Type"),
      words.IsReserved("rust", "Self"), words.IsReserved("rust", "SELF"), words.IsReserved("cobol", "class"), words.IsReserved("perl", "package")),
      Is.EqualTo((true, false, true, true, true, false, false, false)));
  }

  [TestCase("languages: [", "not YAML")]
  [TestCase("- a", "expected a mapping with a 'languages' mapping")]
  [TestCase("other: {}", "expected a mapping with a 'languages' mapping")]
  [TestCase("languages: []", "expected a mapping with a 'languages' mapping")]
  [TestCase("languages: {c: []}", "language 'c' needs")]
  [TestCase("languages: {c: {words: []}}", "language 'c' needs")]
  [TestCase("languages: {c: {caseSensitive: yes, words: []}}", "language 'c' needs")]
  [TestCase("languages: {c: {caseSensitive: [true], words: []}}", "language 'c' needs")]
  [TestCase("languages: {c: {caseSensitive: true}}", "language 'c' needs")]
  [TestCase("languages: {c: {caseSensitive: true, words: x}}", "language 'c' needs")]
  [TestCase("languages: {c: {caseSensitive: true, words: [\"\"]}}", "language 'c' needs")]
  [TestCase("languages: {c: {caseSensitive: true, words: [[a]]}}", "language 'c' needs")]
  public void AMalformedDocument_IsRefused(string text, string message)
    => Assert.That(() => ReservedWords.Parse(text), Throws.TypeOf<FormatException>().With.Message.Contains(message));

  [Test]
  public void AnEmptyText_IsNoDocument() {
    Assert.That(() => ReservedWords.Parse(""), Throws.TypeOf<FormatException>());
    Assert.That(() => ReservedWords.Parse("a: 1\n---\nb: 2\n"), Throws.TypeOf<FormatException>());
    Assert.That(() => ReservedWords.Parse(null!), Throws.ArgumentNullException);
  }

}
