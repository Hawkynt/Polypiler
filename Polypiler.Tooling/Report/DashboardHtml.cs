using System;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Polypiler.Tooling.Report;

/// <summary>
/// Writes the compatibility dashboard as one self-contained page (#637): well-formed XHTML5 with inline
/// style for a light and a dark colour scheme, one table with a row per pair and a column for the
/// summary and for each CI leg. A cell shows its state as text, links to the leg's run and names the
/// fixtures and toolchain versions behind it; the header names the commit and each leg's toolchains.
/// <c>dashboard.json</c> is embedded in a <c>script</c> element of type <c>application/json</c>, with
/// <c>&lt;</c>, <c>&gt;</c> and <c>&amp;</c> as JSON escapes so that the page stays well-formed and
/// nothing in the data can end the element. No script runs and nothing is loaded from the network.
/// </summary>
public static class DashboardHtml {

  /// <summary>The name of the page.</summary>
  public const string HtmlFile = "index.html";

  /// <summary>The id of the embedded data.</summary>
  public const string DataId = "dashboard-data";

  /// <summary>The sentence the header states the page's provenance with.</summary>
  public const string Provenance = "Built only from the gate records the CI legs of this commit uploaded; a state is shown only where a record proves it.";

  private const string Layout = """
    body{font-family:system-ui,sans-serif;margin:1.5rem;line-height:1.4}
    table{border-collapse:collapse;margin:0.5rem 0 1.5rem}
    th,td{border:1px solid #8a8a8a;padding:0.25rem 0.5rem;text-align:left;vertical-align:top}
    td a{color:inherit}
    .detail{display:block;font-size:0.85em}
    """;

  /// <summary>The page of a dashboard.</summary>
  /// <param name="model">The dashboard.</param>
  /// <returns>The page's text.</returns>
  public static string Render(DashboardModel model) {
    ArgumentNullException.ThrowIfNull(model);
    var page = new StringBuilder();
    page.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\"/>\n<title>Polypiler compatibility dashboard</title>\n<style>\n");
    page.Append(Layout.ReplaceLineEndings("\n")).Append('\n');
    page.Append(StatePalette.Style(StatePalette.Values, selector => "td" + selector));
    page.Append("</style>\n</head>\n<body>\n<h1>Compatibility dashboard</h1>\n");
    page.Append(CultureInfo.InvariantCulture, $"<p>{Provenance}</p>\n<p>Commit <code>{StatePalette.Escape(model.Commit)}</code>.</p>\n");

    page.Append("<h2>CI legs</h2>\n<table id=\"legs\">\n<thead>\n<tr><th scope=\"col\">Leg</th><th scope=\"col\">Operating system</th><th scope=\"col\">Run</th><th scope=\"col\">Finished</th><th scope=\"col\">Toolchains</th></tr>\n</thead>\n<tbody>\n");
    foreach (var leg in model.Legs) {
      var toolchains = string.Join(", ", leg.Toolchains.Select(toolchain => $"{toolchain.Key} {toolchain.Value}"));
      page.Append(CultureInfo.InvariantCulture, $"<tr><th scope=\"row\">{StatePalette.Escape(leg.Leg)}</th><td>{StatePalette.Escape(leg.Os)}</td><td><a href=\"{StatePalette.Escape(leg.RunUrl)}\">{StatePalette.Escape(leg.RunId)}</a></td><td>{StatePalette.Escape(leg.FinishedAt)}</td><td>{StatePalette.Escape(toolchains)}</td></tr>\n");
    }

    page.Append("</tbody>\n</table>\n");

    page.Append("<h2>Pairs</h2>\n<table id=\"pairs\">\n<caption>Gate state per pair and CI leg; the summary is the lowest state among the legs that ran the pair</caption>\n<thead>\n<tr><th scope=\"col\">From</th><th scope=\"col\">To</th><th scope=\"col\">Source profile</th><th scope=\"col\">Target profile</th><th scope=\"col\">Summary</th>");
    foreach (var leg in model.Legs)
      page.Append(CultureInfo.InvariantCulture, $"<th scope=\"col\">{StatePalette.Escape(leg.Leg)}</th>");

    page.Append("</tr>\n</thead>\n<tbody>\n");
    foreach (var pair in model.Pairs) {
      page.Append(CultureInfo.InvariantCulture, $"<tr><th scope=\"row\">{StatePalette.Escape(pair.From)}</th><td>{StatePalette.Escape(pair.To)}</td><td>{StatePalette.Escape(pair.SourceProfile)}</td><td>{StatePalette.Escape(pair.TargetProfile)}</td>");
      page.Append(CultureInfo.InvariantCulture, $"<td class=\"summary {StatePalette.ClassOf(pair.Summary)}\">{pair.Summary}</td>");
      foreach (var (_, cell) in pair.Cells) {
        page.Append(CultureInfo.InvariantCulture, $"<td class=\"cell {StatePalette.ClassOf(cell.State)}\"><a href=\"{StatePalette.Escape(cell.RunUrl)}\">{cell.State}</a>");
        if (cell.State != StatePalette.NotRun) {
          var toolchains = cell.Toolchains.Count == 0 ? "" : "; " + string.Join(", ", cell.Toolchains.Select(toolchain => $"{toolchain.Key} {toolchain.Value}"));
          page.Append(CultureInfo.InvariantCulture, $"<span class=\"detail\">{(cell.Corpus is { } corpus ? corpus.ToString() : cell.Fixtures == 1 ? "1 fixture" : $"{cell.Fixtures} fixtures")}{StatePalette.Escape(toolchains)}</span>");
        }

        page.Append("</td>");
      }

      page.Append("</tr>\n");
    }

    page.Append("</tbody>\n</table>\n");
    var json = model.ToJson().Replace("&", "\\u0026", StringComparison.Ordinal).Replace("<", "\\u003c", StringComparison.Ordinal).Replace(">", "\\u003e", StringComparison.Ordinal);
    page.Append(CultureInfo.InvariantCulture, $"<script type=\"application/json\" id=\"{DataId}\">\n{json}</script>\n");
    page.Append("</body>\n</html>\n");
    return page.ToString();
  }

}
