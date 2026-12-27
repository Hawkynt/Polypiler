using System.Linq;
using NUnit.Framework;
using Polypiler.Catalog;
using Polypiler.Catalog.Naming;
using Polypiler.Tests.Catalog.Model;

namespace Polypiler.Tests.Catalog.Naming;

/// <summary>The selector grammar and its resolution against the naming fixture (#601).</summary>
[TestFixture]
public sealed class SelectorTests {

  private static readonly Polypiler.Catalog.Catalog _catalog = NamingTesting.Catalog();

  private static Selection Resolve(string text) {
    Assert.That(Selector.TryParse(text, out var selector), Is.True, text);
    return SelectorResolver.Resolve(_catalog, selector);
  }

  [TestCase("checksum.adler32", SelectorForm.Name, "checksum.adler32")]
  [TestCase("checksum", SelectorForm.Name, "checksum")]
  [TestCase("checksum.*", SelectorForm.Children, "checksum")]
  [TestCase("color.**", SelectorForm.Descendants, "color")]
  [TestCase("*", SelectorForm.All, "")]
  public void EveryForm_IsRead(string text, SelectorForm form, string path) {
    Assert.That(Selector.TryParse(text, out var selector, out var reason), Is.True);
    Assert.That((selector.Form, selector.Path, selector.Text, selector.ToString(), reason), Is.EqualTo((form, path, text, text, (string?)null)));
  }

  /// <summary>Test design 12: a malformed selector, with the reason it is refused.</summary>
  [TestCase("a..b", "segment 2 is empty")]
  [TestCase("A.b", "segment 'A' is not a lower-case letter followed by lower-case letters, digits and '-'")]
  [TestCase("a.*.b", "'*' stands alone or ends the selector as '.*' or '.**'")]
  [TestCase("a.***", "'*' stands alone or ends the selector as '.*' or '.**'")]
  [TestCase("", "it is empty")]
  [TestCase(null, "it is empty")]
  [TestCase(".*", "segment 1 is empty")]
  [TestCase("3way.b", "segment '3way' is not a lower-case letter followed by lower-case letters, digits and '-'")]
  [TestCase("a.b_c", "segment 'b_c' is not a lower-case letter followed by lower-case letters, digits and '-'")]
  [TestCase("a.b.c.d.e.f.g.h.i", "it has more than 8 segments")]
  public void AMalformedSelector_IsRefused(string? text, string reason) {
    Assert.That(Selector.TryParse(text, out var selector, out var why), Is.False);
    Assert.That((why, selector), Is.EqualTo((reason, default(Selector))));
    Assert.That(Selector.TryParse(text, out _), Is.False);
    Assert.That((selector.Text, selector.Path, selector.Form), Is.EqualTo(("", "", SelectorForm.Name)));
  }

  [Test]
  public void TheLengthLimit_IsOnTheWholeText() {
    var longest = "a." + new string('b', AlgorithmId.MaxLength - 2);
    Assert.That(Selector.TryParse(longest, out _), Is.True);
    Assert.That(Selector.TryParse(longest + "b", out _, out var reason), Is.False);
    Assert.That(reason, Is.EqualTo("it is longer than 128 characters"));
    Assert.That(Selector.TryParse("a.b.c.d.e.f.g.h", out _), Is.True, "eight segments are the most");
  }

  /// <summary>Test design 1, 2, 3, 7 and 8 and the scenario table of the feature.</summary>
  [TestCase("checksum.adler32", SelectionKind.SingleAlgorithm, "checksum", "checksum.adler32")]
  [TestCase("file-formats.images.raster.windows-bmp.reader", SelectionKind.SingleAlgorithm, "file-formats.images.raster.windows-bmp", "file-formats.images.raster.windows-bmp.reader")]
  [TestCase("checksum.crc32", SelectionKind.SingleAlgorithm, "checksum", "checksum.crc32")]
  [TestCase("file-formats.images", SelectionKind.Namespace, "file-formats.images.raster",
    "file-formats.images.raster.qoi.reader file-formats.images.raster.windows-bmp.reader file-formats.images.raster.windows-bmp.writer")]
  [TestCase("checksum", SelectionKind.Namespace, "checksum", "checksum.adler32 checksum.crc32")]
  [TestCase("checksum.*", SelectionKind.Namespace, "checksum", "checksum.adler32 checksum.crc32")]
  [TestCase("file-formats.images.raster.windows-bmp.*", SelectionKind.Namespace, "file-formats.images.raster.windows-bmp",
    "file-formats.images.raster.windows-bmp.reader file-formats.images.raster.windows-bmp.writer")]
  [TestCase("color.**", SelectionKind.Namespace, "color.dithering", "color.dithering.bayer-8x8 color.dithering.floyd-steinberg")]
  [TestCase("file-formats.**", SelectionKind.Namespace, "file-formats.images.raster",
    "file-formats.images.raster.qoi.reader file-formats.images.raster.windows-bmp.reader file-formats.images.raster.windows-bmp.writer")]
  public void ASelector_PicksItsEntries(string text, SelectionKind kind, string ns, string ids) {
    var selection = Resolve(text);
    Assert.That((selection.Kind, selection.Namespace, selection.IsEmpty, selection.Selector.Text), Is.EqualTo((kind, ns, false, text)));
    Assert.That(selection.Entries.Select(entry => entry.Id.Value), Is.EqualTo(ids.Split(' ')));
  }

  [Test]
  public void Everything_HasNoCommonNamespace() {
    var selection = Resolve("*");
    Assert.That((selection.Kind, selection.Namespace, selection.Entries.Length), Is.EqualTo((SelectionKind.Namespace, "", 7)));
    Assert.That(selection.Entries.Select(entry => entry.Id), Is.Ordered);
  }

  /// <summary>Test design 9, 13 and the forbidden shortcut: matching is by whole segments.</summary>
  [TestCase("file-formats.images.raster.*")]
  [TestCase("audio.codecs")]
  [TestCase("checksum.crc")]
  [TestCase("checksum.adler32.*")]
  [TestCase("checksum.adler32.**")]
  [TestCase("check")]
  public void ASelectorThatMatchesNothing_IsEmpty(string text) {
    var selection = Resolve(text);
    Assert.That((selection.IsEmpty, selection.Namespace, selection.Kind), Is.EqualTo((true, "", SelectionKind.Namespace)));
  }

  [Test]
  public void Resolve_RefusesNullAndTheDefaultSelector() {
    Assert.That(Selector.TryParse("*", out var all), Is.True);
    Assert.That(() => SelectorResolver.Resolve(null!, all), Throws.ArgumentNullException);
    Assert.That(() => SelectorResolver.Resolve(_catalog, default), Throws.ArgumentException.With.Message.Contains("default value"));
  }

}
