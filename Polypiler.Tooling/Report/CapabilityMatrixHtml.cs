using System;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.Verification.Gates;

namespace Polypiler.Tooling.Report;

/// <summary>
/// Writes the capability matrix as one self-contained page (#182): well-formed XHTML5 with inline
/// style only — no script, no web font, no external resource. A cell shows its state as text and links
/// to the profile pairs behind it; the legend counts the cells per value and a radio group dims every
/// cell of another state through <c>:checked</c> sibling selectors. The same model gives the same bytes:
/// LF line ends, one final line break, no date and no host path.
/// </summary>
public static class CapabilityMatrixHtml {

  /// <summary>The sentence the header states the page's provenance with.</summary>
  public const string Provenance = "Generated from executed evidence; a state is shown only where a gate record proves it.";

  /// <summary>The explanation of the shared section of planned pairs.</summary>
  public const string PlannedText = "No executed evidence exists for this pair: no gate record proves any state of any of its profile pairs, so it is planned.";

  /// <summary>The id of the radio button that highlights every value.</summary>
  public const string AllButton = "hl-all";

  private const string Layout = """
    body{font-family:system-ui,sans-serif;margin:1.5rem;line-height:1.4}
    table{border-collapse:collapse;margin:0.5rem 0 1.5rem}
    th,td{border:1px solid #8a8a8a;padding:0.25rem 0.5rem;text-align:left}
    td.cell a,td.swatch{color:inherit}
    .hl{position:absolute;left:-10000px}
    .legend label{cursor:pointer;text-decoration:underline dotted}
    """;

  /// <summary>The id of the radio button that highlights one value.</summary>
  /// <param name="state">The value.</param>
  /// <returns>For example <c>hl-verified</c>.</returns>
  public static string ButtonOf(GateState state) => "hl-" + GateStates.Name(state);

  /// <summary>The page of a model.</summary>
  /// <param name="model">The grid.</param>
  /// <returns>The page's text.</returns>
  public static string Render(CapabilityMatrixModel model) {
    ArgumentNullException.ThrowIfNull(model);
    var states = Enum.GetValues<GateState>();
    var page = new StringBuilder();
    page.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\"/>\n<title>Polypiler capability matrix</title>\n<style>\n");
    page.Append(Layout.ReplaceLineEndings("\n")).Append('\n');
    page.Append(StatePalette.Style(states.Select(GateStates.Name), selector => "td" + selector));
    foreach (var state in states) {
      var name = StatePalette.ClassOf(GateStates.Name(state));
      page.Append(CultureInfo.InvariantCulture, $"#{ButtonOf(state)}:checked ~ .page td.cell:not(.{name}){{opacity:0.25}}\n");
      page.Append(CultureInfo.InvariantCulture, $"#{ButtonOf(state)}:checked ~ .page label[for='{ButtonOf(state)}'],#{ButtonOf(state)}:focus-visible ~ .page label[for='{ButtonOf(state)}']{{font-weight:bold;outline:2px solid currentColor}}\n");
    }

    page.Append(CultureInfo.InvariantCulture, $"#{AllButton}:checked ~ .page label[for='{AllButton}'],#{AllButton}:focus-visible ~ .page label[for='{AllButton}']{{font-weight:bold;outline:2px solid currentColor}}\n");
    page.Append("</style>\n</head>\n<body>\n");
    page.Append(CultureInfo.InvariantCulture, $"<input type=\"radio\" class=\"hl\" name=\"highlight\" id=\"{AllButton}\" checked=\"checked\"/>\n");
    foreach (var state in states)
      page.Append(CultureInfo.InvariantCulture, $"<input type=\"radio\" class=\"hl\" name=\"highlight\" id=\"{ButtonOf(state)}\"/>\n");

    page.Append("<div class=\"page\">\n<h1>Capability matrix</h1>\n");
    page.Append(CultureInfo.InvariantCulture, $"<p>{Provenance}</p>\n<p>Commit <code>{StatePalette.Escape(model.Commit)}</code>.</p>\n");
    Legend(page, model);
    Grid(page, model);
    Details(page, model);
    page.Append("</div>\n</body>\n</html>\n");
    return page.ToString();
  }

  private static void Legend(StringBuilder page, CapabilityMatrixModel model) {
    page.Append("<h2>Legend</h2>\n<table class=\"legend\">\n<caption>Cells per state; choose a state to highlight its cells</caption>\n");
    page.Append("<thead>\n<tr><th scope=\"col\">State</th><th scope=\"col\">Cells</th></tr>\n</thead>\n<tbody>\n");
    page.Append(CultureInfo.InvariantCulture, $"<tr><td><label for=\"{AllButton}\">all</label></td><td>{model.Cells.Count}</td></tr>\n");
    foreach (var (state, cells) in model.Legend) {
      var name = GateStates.Name(state);
      page.Append(CultureInfo.InvariantCulture, $"<tr><td class=\"swatch {StatePalette.ClassOf(name)}\"><label for=\"{ButtonOf(state)}\">{name}</label></td><td>{cells}</td></tr>\n");
    }

    page.Append("</tbody>\n</table>\n");
  }

  private static void Grid(StringBuilder page, CapabilityMatrixModel model) {
    if (model.Languages.Count == 0)
      return;

    page.Append("<h2>Source by target</h2>\n<table id=\"grid\">\n<caption>Highest state per source and target language; * marks profile pairs at different states</caption>\n<thead>\n<tr><th scope=\"col\">source \\ target</th>");
    foreach (var language in model.Languages)
      page.Append(CultureInfo.InvariantCulture, $"<th scope=\"col\">{StatePalette.Escape(language)}</th>");

    page.Append("</tr>\n</thead>\n<tbody>\n");
    foreach (var from in model.Languages) {
      page.Append(CultureInfo.InvariantCulture, $"<tr><th scope=\"row\">{StatePalette.Escape(from)}</th>");
      foreach (var to in model.Languages) {
        var cell = model.Cell(from, to);
        page.Append(CultureInfo.InvariantCulture, $"<td class=\"cell {StatePalette.ClassOf(GateStates.Name(cell.State))}\"><a href=\"#{StatePalette.Escape(cell.Anchor)}\">{cell.Text}</a></td>");
      }

      page.Append("</tr>\n");
    }

    page.Append("</tbody>\n</table>\n");
  }

  private static void Details(StringBuilder page, CapabilityMatrixModel model) {
    var evidenced = model.Evidenced.ToList();
    if (evidenced.Count == 0 && !model.HasPlanned)
      return;

    page.Append("<h2>Profile pairs</h2>\n");
    foreach (var cell in evidenced) {
      page.Append(CultureInfo.InvariantCulture, $"<section id=\"{StatePalette.Escape(cell.Anchor)}\">\n<h3>{StatePalette.Escape(cell.From)} to {StatePalette.Escape(cell.To)}</h3>\n");
      page.Append("<table>\n<thead>\n<tr><th scope=\"col\">Source profile</th><th scope=\"col\">Target profile</th><th scope=\"col\">State</th><th scope=\"col\">Evidence</th></tr>\n</thead>\n<tbody>\n");
      foreach (var pair in model.Details(cell.From, cell.To)) {
        var name = GateStates.Name(pair.State);
        var evidence = pair.Evidence is null ? "—" : $"<code>{StatePalette.Escape(pair.Evidence)}</code>";
        page.Append(CultureInfo.InvariantCulture, $"<tr><td>{StatePalette.Escape(pair.SourceProfile)}</td><td>{StatePalette.Escape(pair.TargetProfile)}</td><td class=\"{StatePalette.ClassOf(name)}\">{name}{(pair.Corpus is { } corpus ? $": {corpus}" : "")}</td><td>{evidence}</td></tr>\n");
      }

      page.Append("</tbody>\n</table>\n</section>\n");
    }

    if (model.HasPlanned)
      page.Append(CultureInfo.InvariantCulture, $"<section id=\"{CapabilityMatrixModel.PlannedAnchor}\">\n<h3>planned</h3>\n<p>{PlannedText}</p>\n</section>\n");
  }

}
