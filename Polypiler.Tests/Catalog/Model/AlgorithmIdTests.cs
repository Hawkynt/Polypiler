using System;
using NUnit.Framework;
using Polypiler.Catalog;

namespace Polypiler.Tests.Catalog.Model;

/// <summary><see cref="AlgorithmId"/> (#291): the grammar, its boundaries (test design 6 and 7) and ordinal comparison.</summary>
[TestFixture]
public sealed class AlgorithmIdTests {

  [TestCase("checksum.adler32", true)]
  [TestCase("file-formats.images.raster.windows-bmp.reader", true)]
  [TestCase("a.b", true)]
  [TestCase("a.b.c.d.e.f.g.h", true)]
  [TestCase("a-.b0-9", true)]
  [TestCase("adler32", false)]
  [TestCase("a.b.c.d.e.f.g.h.i", false)]
  [TestCase("Checksum.Adler32", false)]
  [TestCase("checksum..adler32", false)]
  [TestCase("checksum.32adler", false)]
  [TestCase("checksum.adler_32", false)]
  [TestCase("checksum.adler32.", false)]
  [TestCase(".checksum.adler32", false)]
  [TestCase("", false)]
  [TestCase("checksum.ädler", false)]
  public void TheGrammar(string text, bool accepted) {
    Assert.That(AlgorithmId.TryParse(text, out var id), Is.EqualTo(accepted));
    Assert.That(id.Value, Is.EqualTo(accepted ? text : ""));
    if (accepted)
      Assert.That(AlgorithmId.Parse(text).Value, Is.EqualTo(text));
    else
      Assert.That(() => AlgorithmId.Parse(text), Throws.TypeOf<FormatException>().With.Message.Contains($"'{text}' is no algorithm ID"));
  }

  [Test]
  public void Null_IsRejected() => Assert.That(AlgorithmId.TryParse(null, out _), Is.False);

  [TestCase(128, true)]
  [TestCase(129, false)]
  public void TheLengthLimit(int length, bool accepted) => Assert.That(AlgorithmId.TryParse("a." + new string('b', length - 2), out _), Is.EqualTo(accepted));

  [Test]
  public void NameCategoryAndSegments() {
    var id = AlgorithmId.Parse("file-formats.images.bmp");
    Assert.That((id.Name, id.Category, id.Segments.Length, id.ToString()), Is.EqualTo(("bmp", "file-formats.images", 3, "file-formats.images.bmp")));
    var none = default(AlgorithmId);
    Assert.That((none.Value, none.Name, none.Category, none.Segments.IsEmpty, none.ToString()), Is.EqualTo(("", "", "", true, "")));
  }

  [Test]
  public void Comparison_IsOrdinal() {
    var lower = AlgorithmId.Parse("a.b");
    var upper = AlgorithmId.Parse("a.b-c");
    Assert.That((lower.CompareTo(upper) < 0, upper.CompareTo(lower) > 0, lower.CompareTo(AlgorithmId.Parse("a.b"))), Is.EqualTo((true, true, 0)));
    Assert.That(lower, Is.EqualTo(AlgorithmId.Parse("a.b")));
    Assert.That(lower.GetHashCode(), Is.EqualTo(AlgorithmId.Parse("a.b").GetHashCode()));
    Assert.That(lower == upper, Is.False);
  }

}
