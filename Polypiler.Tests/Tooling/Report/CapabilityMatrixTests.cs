using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Verification.Capabilities;
using Polypiler.Core.Verification.Gates;
using Polypiler.Tooling.Report;
using static Polypiler.Tests.Tooling.Report.CapabilityMatrixFixtures;

namespace Polypiler.Tests.Tooling.Report;

/// <summary>
/// The model and the page of the capability matrix (#182): the rows of its test design that need no
/// file, with every expected cell and count written by hand from the fixtures.
/// </summary>
[TestFixture]
public sealed class CapabilityMatrixTests {

  private static CapabilityMatrixPage Render(CapabilityReport report) => CapabilityMatrixPage.Parse(CapabilityMatrixHtml.Render(CapabilityMatrixModel.Build(report)));

  private static CapabilityReport Of(params CapabilityPair[] pairs) => CapabilityMatrixFixtures.Report(pairs);

  /// <summary>The committed fixture files are what the report writer of #49 writes for their builders.</summary>
  [TestCaseSource(typeof(CapabilityMatrixFixtures), nameof(Names))]
  public void TheCommittedFixture_IsWhatTheReportWriterWrites(string name)
    => Assert.That(File.ReadAllText(PathOf(name)).Replace("\r\n", "\n", StringComparison.Ordinal), Is.EqualTo(CapabilityMatrixFixtures.Json(Build(name))));

  /// <summary>Test design 1: four languages, two evidenced pairs, 16 cells.</summary>
  [Test]
  public void FourLanguages_GiveSixteenCellsWithTheirStates() {
    var page = Render(Build("four-languages"));
    Assert.That(page.Columns, Is.EqualTo(new[] { "csharp", "javascript", "kotlin", "perl" }));
    Assert.That(page.Rows.Select(row => row.Element("th")!.Value), Is.EqualTo(new[] { "csharp", "javascript", "kotlin", "perl" }));
    Assert.That(page.Rows.Select(row => row.Elements("td").Count()), Is.All.EqualTo(4));
    Assert.That(page.Cell("csharp", "javascript").Value, Is.EqualTo("verified"));
    Assert.That(page.Cell("javascript", "csharp").Value, Is.EqualTo("compiled"));
    var legend = CapabilityMatrixModel.Build(Build("four-languages")).Legend.ToDictionary(entry => entry.State, entry => entry.Cells);
    Assert.That((legend[GateState.Verified], legend[GateState.Compiled], legend[GateState.Planned]), Is.EqualTo((1, 1, 14)));
    Assert.That(legend.Where(entry => entry.Key is not (GateState.Verified or GateState.Compiled or GateState.Planned)).Select(entry => entry.Value), Is.All.Zero);
    Assert.That(page.Dangling, Is.Empty);
  }

  /// <summary>The legend shows the counts as the page's text, with the row of every value and the total.</summary>
  [Test]
  public void TheLegend_ShowsElevenValuesAndTheTotal() {
    var rows = Render(Build("four-languages")).All("table").First(table => (string?)table.Attribute("class") == "legend").Element("tbody")!.Elements("tr")
      .Select(row => (row.Elements("td").First().Value, row.Elements("td").Last().Value)).ToList();
    Assert.That(rows, Has.Count.EqualTo(12));
    Assert.That(rows[0], Is.EqualTo(("all", "16")));
    Assert.That(rows.Skip(1).Select(row => row.Item1), Is.EqualTo(Enum.GetValues<GateState>().Select(GateStates.Name)));
    Assert.That(rows.Single(row => row.Item1 == "planned").Item2, Is.EqualTo("14"));
  }

  /// <summary>Scenario "A planned pair is shown as planned and claims no evidence".</summary>
  [Test]
  public void APlannedPair_LinksToTheSharedSection() {
    var page = Render(Build("four-languages"));
    var cell = page.Cell("kotlin", "perl");
    Assert.That(cell.Value, Is.EqualTo("planned"));
    Assert.That((string?)cell.Element("a")!.Attribute("href"), Is.EqualTo("#pair.planned"));
    Assert.That(page.ById("pair.kotlin.perl"), Is.Null);
    Assert.That(page.ById("pair.planned")!.Value, Does.Contain(CapabilityMatrixHtml.PlannedText));
  }

  /// <summary>Scenario "Differing profile pairs are marked and listed", and test design 4 (differing).</summary>
  [Test]
  public void DifferingProfilePairs_AreMarkedAndListed() {
    var page = Render(Build("two-profiles"));
    Assert.That(page.Cell("csharp", "javascript").Value, Is.EqualTo("verified*"));
    var rows = page.ById("pair.csharp.javascript")!.Descendants("tbody").Single().Elements("tr").ToList();
    Assert.That(rows.Select(row => row.Elements("td").ElementAt(2).Value), Is.EqualTo(new[] { "verified", "emitted" }));
    Assert.That(rows.Select(row => row.Elements("td").ElementAt(1).Value), Is.EqualTo(new[] { "es2022", "es5" }));
    Assert.That(rows[0].Elements("td").Last().Value, Is.EqualTo("artifacts/gates/csharp--javascript--net10--es2022.json"));
  }

  /// <summary>Test design 4 (all equal): two profile pairs at verified read verified without a mark.</summary>
  [Test]
  public void EqualProfilePairs_AreNotMarked() {
    var page = Render(Of(Pair("csharp", "net10", "javascript", "es2022", GateState.Verified), Pair("csharp", "net10", "javascript", "es5", GateState.Verified)));
    Assert.That(page.Cell("csharp", "javascript").Value, Is.EqualTo("verified"));
  }

  /// <summary>Test design 3: each of the ten states and planned as a cell, the text verbatim, each evidenced state counted once.</summary>
  [Test]
  public void EveryValue_IsShownVerbatim() {
    var states = Enum.GetValues<GateState>();
    var report = Of([.. states.Select((state, index) => Pair("a", "p", $"t{index:00}", "p", state))]);
    var page = Render(report);
    foreach (var (state, index) in states.Select((state, index) => (state, index)))
      Assert.That(page.Cell("a", $"t{index:00}").Value, Is.EqualTo(GateStates.Name(state)));
    var legend = CapabilityMatrixModel.Build(report).Legend;
    Assert.That(legend.Where(entry => entry.State != GateState.Planned).Select(entry => entry.Cells), Is.All.EqualTo(1));
    Assert.That(legend[0], Is.EqualTo((GateState.Planned, 12 * 12 - 10)));
  }

  /// <summary>Test design 5: the diagonal is a pair like any other.</summary>
  [Test]
  public void TheDiagonal_IsAPairLikeAnyOther() {
    var page = Render(Of(Pair("csharp", "net10", "csharp", "net10", GateState.Executed), Pair("javascript", "es2022", "javascript", "es2022", GateState.Planned)));
    Assert.That(page.Cell("csharp", "csharp").Value, Is.EqualTo("executed"));
    Assert.That(page.Cell("javascript", "javascript").Value, Is.EqualTo("planned"));
    Assert.That(page.ById("pair.csharp.csharp"), Is.Not.Null);
  }

  /// <summary>Test design 8: the highest of adjacent states and of the first and last state.</summary>
  [TestCase(GateState.Executed, GateState.Verified, "verified*")]
  [TestCase(GateState.Parsed, GateState.PerformanceValidated, "performance-validated*")]
  public void TheHighestState_Wins(GateState first, GateState second, string expected) {
    var page = Render(Of(Pair("csharp", "net10", "javascript", "es5", first), Pair("csharp", "net10", "javascript", "es2022", second)));
    Assert.That(page.Cell("csharp", "javascript").Value, Is.EqualTo(expected));
  }

  /// <summary>Test design 9: one language is a 1×1 grid.</summary>
  [Test]
  public void OneLanguage_IsAOneByOneGrid() {
    var page = Render(Build("one-language"));
    Assert.That((page.Columns.Count, page.Rows.Count, page.Rows[0].Elements("td").Count()), Is.EqualTo((1, 1, 1)));
    Assert.That(page.Cell("csharp", "csharp").Value, Is.EqualTo("planned"));
  }

  /// <summary>Test design 10: without evidence every cell is planned and the only section is the shared one.</summary>
  [Test]
  public void WithoutEvidence_EveryCellIsPlanned() {
    var page = Render(Build("all-planned"));
    Assert.That(page.All("td").Where(cell => ((string?)cell.Attribute("class"))?.StartsWith("cell", StringComparison.Ordinal) == true).Select(cell => cell.Value).ToList(), Has.Count.EqualTo(16).And.All.EqualTo("planned"));
    Assert.That(page.All("section").Select(section => (string?)section.Attribute("id")), Is.EqualTo(new[] { "pair.planned" }));
  }

  /// <summary>Test design 11: a report without a language has a header and a legend only.</summary>
  [Test]
  public void AnEmptyReport_HasHeaderAndLegendOnly() {
    var model = CapabilityMatrixModel.Build(Of());
    var page = CapabilityMatrixPage.Parse(CapabilityMatrixHtml.Render(model));
    Assert.That(model.Languages, Is.Empty);
    Assert.That(model.Legend.Select(entry => entry.Cells).ToList(), Has.Count.EqualTo(11).And.All.Zero);
    Assert.That(page.Grid, Is.Null);
    Assert.That(page.All("section"), Is.Empty);
    Assert.That(page.Text, Does.Contain(CapabilityMatrixHtml.Provenance));
  }

  /// <summary>Test design 12: a profile pair explicitly planned next to an evidenced one.</summary>
  [Test]
  public void APlannedProfilePair_IsListedBesideAnEvidencedOne() {
    var page = Render(Of(Pair("csharp", "net10", "javascript", "es5", GateState.Planned), Pair("csharp", "net10", "javascript", "es2022", GateState.Lifted)));
    Assert.That(page.Cell("csharp", "javascript").Value, Is.EqualTo("lifted*"));
    var rows = page.ById("pair.csharp.javascript")!.Descendants("tbody").Single().Elements("tr").Select(row => row.Elements("td").Select(cell => cell.Value).ToList()).ToList();
    Assert.That(rows, Has.Count.EqualTo(2));
    Assert.That(rows[0], Is.EqualTo(new[] { "net10", "es2022", "lifted", "artifacts/gates/csharp--javascript--net10--es2022.json" }));
    Assert.That(rows[1], Is.EqualTo(new[] { "net10", "es5", "planned", "—" }));
  }

  /// <summary>A language that is only a target has a row of planned cells without profile pairs.</summary>
  [Test]
  public void ALanguageThatIsOnlyATarget_HasARowOfPlannedCells() {
    var model = CapabilityMatrixModel.Build(Of(Pair("csharp", "net10", "javascript", "es5", GateState.Emitted)));
    Assert.That(model.Languages, Is.EqualTo(new[] { "csharp", "javascript" }));
    Assert.That(model.Cell("javascript", "csharp"), Is.EqualTo(new CapabilityMatrixCell("javascript", "csharp", GateState.Planned, false, false)));
    Assert.That(model.Details("javascript", "csharp"), Is.Empty);
    Assert.That(() => model.Cell("csharp", "perl"), Throws.TypeOf<KeyNotFoundException>());
  }

  /// <summary>Test design 18: markup in a profile or evidence text is escaped and the page stays well-formed.</summary>
  [Test]
  public void Markup_IsEscaped() {
    var report = Of(new CapabilityPair("csharp", "a<b&c", "javascript", "es\u0001", GateState.Emitted, 1, "gates/'x\"<y>.json", []));
    var text = CapabilityMatrixHtml.Render(CapabilityMatrixModel.Build(report));
    Assert.That(text, Does.Contain("<td>a&lt;b&amp;c</td>").And.Contain("gates/&#39;x&quot;&lt;y&gt;.json").And.Contain("<td>es�</td>"));
    Assert.That(CapabilityMatrixPage.Parse(text).Dangling, Is.Empty);
  }

  /// <summary>A character outside the basic plane passes as its surrogate pair.</summary>
  [Test]
  public void ASurrogatePair_IsKept() => Assert.That(StatePalette.Escape("a\U0001F600b\uD800"), Is.EqualTo("a\U0001F600b�"));

  /// <summary>Test design 6: one rule per value dims the cells of the other ten values.</summary>
  [Test]
  public void TheHighlightFilter_HasOneRulePerValue() {
    var style = Render(Build("four-languages")).Style;
    foreach (var state in Enum.GetValues<GateState>()) {
      var name = GateStates.Name(state);
      Assert.That(style, Does.Contain($"#hl-{name}:checked ~ .page td.cell:not(.s-{name}){{opacity:0.25}}"), name);
    }

    Assert.That(style.Split('\n').Count(line => line.Contains(":checked ~ .page td.cell:not(", StringComparison.Ordinal)), Is.EqualTo(11));
    var page = Render(Build("four-languages"));
    Assert.That(page.All("input").Select(input => (string?)input.Attribute("id")), Is.EqualTo(new[] { "hl-all" }.Concat(Enum.GetValues<GateState>().Select(CapabilityMatrixHtml.ButtonOf))));
    Assert.That(page.All("label").Select(label => (string?)label.Attribute("for")), Is.EquivalentTo(page.All("input").Select(input => (string?)input.Attribute("id"))));
  }

  /// <summary>Test design 7: every state colour is defined in both schemes, each at a text contrast of at least 4.5:1.</summary>
  [Test]
  public void BothSchemes_DefineEveryStateWithEnoughContrast() {
    var (light, dark) = Render(Build("four-languages")).Schemes;
    foreach (var name in Enum.GetValues<GateState>().Select(GateStates.Name)) {
      var (lightBackground, darkBackground) = (CapabilityMatrixPage.Background(light, "s-" + name), CapabilityMatrixPage.Background(dark, "s-" + name));
      Assert.That(lightBackground, Is.Not.Null, name);
      Assert.That(darkBackground, Is.Not.Null, name);
      Assert.That(CapabilityMatrixPage.Contrast(CapabilityMatrixPage.BodyText(light), lightBackground!), Is.GreaterThanOrEqualTo(4.5), name + " light");
      Assert.That(CapabilityMatrixPage.Contrast(CapabilityMatrixPage.BodyText(dark), darkBackground!), Is.GreaterThanOrEqualTo(4.5), name + " dark");
    }
  }

  /// <summary>Every colour of the palette, not run included, keeps its scheme's text readable.</summary>
  [TestCaseSource(typeof(StatePalette), nameof(StatePalette.Values))]
  public void EveryPaletteColour_HasEnoughContrast(string value) {
    var (light, dark) = StatePalette.Of(value);
    Assert.That(CapabilityMatrixPage.Contrast(StatePalette.LightText, light), Is.GreaterThanOrEqualTo(4.5));
    Assert.That(CapabilityMatrixPage.Contrast(StatePalette.DarkText, dark), Is.GreaterThanOrEqualTo(4.5));
    Assert.That(StatePalette.ClassOf(value), Does.Not.Contain(' '));
  }

  /// <summary>Measurement "cells whose state differs from the report": every cell re-derived from the loaded report, over every positive fixture.</summary>
  [TestCase("four-languages")]
  [TestCase("two-profiles")]
  [TestCase("all-planned")]
  [TestCase("one-language")]
  public void EveryCell_IsTheHighestStateOfItsProfilePairs(string name) {
    var report = CapabilityReport.Load(File.OpenRead(PathOf(name)));
    var page = Render(report);
    var languages = report.Pairs.SelectMany(pair => new[] { pair.From, pair.To }).Distinct().ToList();
    Assert.That(page.Rows.Count * page.Columns.Count, Is.EqualTo(languages.Count * languages.Count), "language pairs missing from the grid");
    foreach (var from in languages)
      foreach (var to in languages) {
        var states = report.Pairs.Where(pair => pair.From == from && pair.To == to).Select(pair => pair.State).ToList();
        var highest = states.Count == 0 ? GateState.Planned : states.Max();
        var expected = GateStates.Name(highest) + (states.Distinct().Count() > 1 ? "*" : "");
        Assert.That(page.Cell(from, to).Value, Is.EqualTo(expected), $"{from} -> {to}");
      }

    Assert.That(page.Dangling, Is.Empty);
    Assert.That(page.All("script"), Is.Empty);
    Assert.That(page.Text, Does.Not.Contain("src=").And.Not.Contain("http").And.Not.Contain("\r"));
    Assert.That(page.Text, Does.EndWith("</html>\n"));
  }

  /// <summary>Scenario "The page needs neither script nor network": two renderings are byte-identical.</summary>
  [Test]
  public void TwoRenderings_AreIdentical() {
    var first = CapabilityMatrixHtml.Render(CapabilityMatrixModel.Build(Build("two-profiles")));
    var second = CapabilityMatrixHtml.Render(CapabilityMatrixModel.Build(Build("two-profiles")));
    Assert.That(second, Is.EqualTo(first));
  }

  /// <summary>The public entry points refuse null.</summary>
  [Test]
  public void NullArguments_AreRefused() {
    Assert.That(() => CapabilityMatrixModel.Build(null!), Throws.ArgumentNullException);
    Assert.That(() => CapabilityMatrixHtml.Render(null!), Throws.ArgumentNullException);
    Assert.That(() => StatePalette.Escape(null!), Throws.ArgumentNullException);
    Assert.That(() => StatePalette.Style(null!, selector => selector), Throws.ArgumentNullException);
    Assert.That(() => StatePalette.Style([], null!), Throws.ArgumentNullException);
  }

}
