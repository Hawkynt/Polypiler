using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace Polypiler.Tests.Tooling.Report;

/// <summary>
/// Reads a generated page as the tests of #182 and #637 check it: parsed with an XML reader, so that a
/// page that is not well-formed fails, with the grid's cells, the fragment links and the colour rules
/// at hand. Independent of the code that writes the page.
/// </summary>
internal sealed class CapabilityMatrixPage {

  private CapabilityMatrixPage(string text, XDocument document) {
    this.Text = text;
    this.Document = document;
  }

  /// <summary>The page's text.</summary>
  public string Text { get; }

  /// <summary>The parsed page.</summary>
  public XDocument Document { get; }

  /// <summary>Parses a page; throws <see cref="XmlException"/> when it is not well-formed.</summary>
  public static CapabilityMatrixPage Parse(string text) {
    using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
    return new(text, XDocument.Load(reader));
  }

  /// <summary>Every element of a name.</summary>
  public IEnumerable<XElement> All(string name) => this.Document.Descendants(name);

  /// <summary>Every id of the page.</summary>
  public HashSet<string> Ids => [.. this.Document.Descendants().Select(element => (string?)element.Attribute("id")).OfType<string>()];

  /// <summary>Every fragment link, without its <c>#</c>.</summary>
  public List<string> Fragments => [.. this.All("a").Select(link => (string?)link.Attribute("href")).OfType<string>().Where(href => href.StartsWith('#')).Select(href => href[1..])];

  /// <summary>The fragment links that name no id of the page.</summary>
  public List<string> Dangling => [.. this.Fragments.Where(fragment => !this.Ids.Contains(fragment))];

  /// <summary>The element with an id, or <see langword="null"/>.</summary>
  public XElement? ById(string id) => this.Document.Descendants().FirstOrDefault(element => (string?)element.Attribute("id") == id);

  /// <summary>The table with the id <c>grid</c>, or <see langword="null"/>.</summary>
  public XElement? Grid => this.ById("grid");

  /// <summary>The column headers of the grid, without the corner.</summary>
  public List<string> Columns => [.. this.Grid!.Element("thead")!.Element("tr")!.Elements("th").Skip(1).Select(header => header.Value)];

  /// <summary>The data rows of the grid.</summary>
  public List<XElement> Rows => [.. this.Grid!.Element("tbody")!.Elements("tr")];

  /// <summary>The data cell of a row and a column.</summary>
  public XElement Cell(string row, string column) {
    var index = this.Columns.IndexOf(column);
    var tr = this.Rows.Single(candidate => candidate.Element("th")!.Value == row);
    return tr.Elements("td").ElementAt(index);
  }

  /// <summary>The text of the style element.</summary>
  public string Style => this.All("style").Single().Value;

  /// <summary>The style before the dark-scheme block and the block itself.</summary>
  public (string Light, string Dark) Schemes {
    get {
      var style = this.Style;
      var at = style.IndexOf("@media (prefers-color-scheme: dark)", StringComparison.Ordinal);
      return (style[..at], style[at..]);
    }
  }

  /// <summary>The background a block of rules gives a class, or <see langword="null"/>.</summary>
  public static string? Background(string block, string cssClass) {
    var marker = "." + cssClass + "{background:";
    var at = block.IndexOf(marker, StringComparison.Ordinal);
    return at < 0 ? null : block.Substring(at + marker.Length, 7);
  }

  /// <summary>The colour a block of rules gives the body's text.</summary>
  public static string BodyText(string block) {
    var at = block.IndexOf("body{color:", StringComparison.Ordinal);
    return block.Substring(at + "body{color:".Length, 7);
  }

  /// <summary>The contrast ratio of two colours as WCAG 2.2 defines it: (L1 + 0.05) / (L2 + 0.05) of their relative luminances.</summary>
  public static double Contrast(string first, string second) {
    var (a, b) = (Luminance(first), Luminance(second));
    return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
  }

  private static double Luminance(string colour) {
    double Channel(int offset) {
      var value = int.Parse(colour.AsSpan(offset, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
      return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }

    return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
  }

}
