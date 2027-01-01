using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml;
using Polypiler.Core.Verification.Gates;

namespace Polypiler.Tooling.Report;

/// <summary>
/// The colours of the gate states on the generated pages, for a light and a dark colour scheme. The
/// state is always written as text; the colour is an addition (WCAG 2.2 criterion 1.4.1). Each
/// background keeps the scheme's text colour at a contrast of at least 4.5:1 (criterion 1.4.3).
/// </summary>
public static class StatePalette {

  /// <summary>The text colour of the light scheme.</summary>
  public const string LightText = "#111111";

  /// <summary>The page background of the light scheme.</summary>
  public const string LightPage = "#ffffff";

  /// <summary>The text colour of the dark scheme.</summary>
  public const string DarkText = "#f2f2f2";

  /// <summary>The page background of the dark scheme.</summary>
  public const string DarkPage = "#161616";

  /// <summary>The value of a pair a CI leg did not run, which only the dashboard shows.</summary>
  public const string NotRun = "not run";

  private static readonly Dictionary<string, (string Light, string Dark)> _colours = new(StringComparer.Ordinal) {
    [NotRun] = ("#ffffff", "#161616"),
    ["planned"] = ("#e4e4e4", "#3a3a3a"),
    ["parsed"] = ("#f6dde0", "#5a2a31"),
    ["lifted"] = ("#f7e3d3", "#5a3a22"),
    ["recognized"] = ("#f6ecc9", "#544619"),
    ["proved"] = ("#eef2c6", "#47501a"),
    ["legalized"] = ("#e2efcf", "#38501f"),
    ["emitted"] = ("#d5ecd9", "#22502e"),
    ["compiled"] = ("#cfeaea", "#1d4d4d"),
    ["executed"] = ("#d3e3f6", "#213f63"),
    ["verified"] = ("#b9e4bd", "#17552a"),
    ["performance-validated"] = ("#dcd3f4", "#3c2c66"),
  };

  /// <summary>The values with a colour: <see cref="NotRun"/>, <c>planned</c> and the ten gate states, in that order.</summary>
  public static IReadOnlyList<string> Values { get; } = [NotRun, .. Enum.GetValues<GateState>().Select(GateStates.Name)];

  /// <summary>The background colours of a value.</summary>
  /// <param name="value">One of <see cref="Values"/>.</param>
  /// <returns>The colour of the light and of the dark scheme, as <c>#rrggbb</c>.</returns>
  /// <exception cref="KeyNotFoundException">The value has no colour.</exception>
  public static (string Light, string Dark) Of(string value) => _colours[value];

  /// <summary>The CSS class of a value: <c>s-</c> and the value with every space as <c>-</c>.</summary>
  /// <param name="value">One of <see cref="Values"/>.</param>
  /// <returns>For example <c>s-not-run</c>.</returns>
  public static string ClassOf(string value) => "s-" + value.Replace(' ', '-');

  /// <summary>The style rules of the colours of some values in both schemes, the dark one under <c>prefers-color-scheme</c>.</summary>
  /// <param name="values">The values, each one of <see cref="Values"/>.</param>
  /// <param name="selector">Turns a class selector into the selector the rule applies to, for example <c>td.s-verified</c>.</param>
  /// <returns>The rules, one per line.</returns>
  public static string Style(IEnumerable<string> values, Func<string, string> selector) {
    ArgumentNullException.ThrowIfNull(values);
    ArgumentNullException.ThrowIfNull(selector);
    var list = values.ToList();
    var text = new StringBuilder();
    text.Append(CultureInfo.InvariantCulture, $":root{{color-scheme:light dark}}\nbody{{color:{LightText};background:{LightPage}}}\n");
    foreach (var value in list)
      text.Append(CultureInfo.InvariantCulture, $"{selector("." + ClassOf(value))}{{background:{Of(value).Light}}}\n");
    text.Append(CultureInfo.InvariantCulture, $"@media (prefers-color-scheme: dark){{\nbody{{color:{DarkText};background:{DarkPage}}}\n");
    foreach (var value in list)
      text.Append(CultureInfo.InvariantCulture, $"{selector("." + ClassOf(value))}{{background:{Of(value).Dark}}}\n");
    text.Append("}\n");
    return text.ToString();
  }

  /// <summary>Escapes text for an element's content or a quoted attribute value of a well-formed page.</summary>
  /// <param name="text">The text.</param>
  /// <returns>The text with <c>&amp;</c>, <c>&lt;</c>, <c>&gt;</c>, <c>"</c> and <c>'</c> as references, and every character XML does not allow as U+FFFD.</returns>
  public static string Escape(string text) {
    ArgumentNullException.ThrowIfNull(text);
    var allowed = new StringBuilder(text.Length);
    for (var index = 0; index < text.Length; ++index)
      if (index + 1 < text.Length && XmlConvert.IsXmlSurrogatePair(text[index + 1], text[index]))
        allowed.Append(text, index++, 2);
      else
        allowed.Append(XmlConvert.IsXmlChar(text[index]) ? text[index] : '\uFFFD');

    return allowed.ToString().Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal)
      .Replace("\"", "&quot;", StringComparison.Ordinal).Replace("'", "&#39;", StringComparison.Ordinal);
  }

}
