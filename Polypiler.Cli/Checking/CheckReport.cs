using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Polypiler.Core;

namespace Polypiler.Cli.Checking;

/// <summary>What <c>check</c> found out about a function.</summary>
public enum FunctionState {

  /// <summary>It translates, with everything it needs.</summary>
  Translates,

  /// <summary>It, or something it needs, is refused.</summary>
  Refused,

  /// <summary>Another error keeps it from being judged, or nothing says what a generic function is used for.</summary>
  NotChecked

}

/// <summary>Which stage refuses something.</summary>
public enum CheckStage {

  /// <summary>The import of the source language.</summary>
  Frontend,

  /// <summary>The passes and the target language.</summary>
  Backend

}

/// <summary>A diagnostic that keeps something from being translated.</summary>
/// <param name="Stage">The stage that reported it.</param>
/// <param name="Diagnostic">The diagnostic.</param>
public sealed record Refusal(CheckStage Stage, Diagnostic Diagnostic);

/// <summary>A function with what was found out about it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="File">The file it stands in, or <see langword="null"/> where the source language does not say.</param>
/// <param name="Line">The 1-based line it begins in, or 0.</param>
/// <param name="State">What was found out.</param>
/// <param name="Refusals">Why it is refused; empty in any other state.</param>
public sealed record CheckedFunction(string Name, string? File, int Line, FunctionState State, IReadOnlyList<Refusal> Refusals);

/// <summary>A reason something is refused for, whatever the place.</summary>
/// <param name="Stage">The stage that refuses it.</param>
/// <param name="Code">The code of its diagnostics.</param>
/// <param name="Message">Their message.</param>
/// <param name="Functions">How many functions it blocks.</param>
/// <param name="Places">Where it stands, in order; empty where the stage names no place.</param>
public sealed record CheckReason(CheckStage Stage, string Code, string Message, int Functions, IReadOnlyList<(string File, int Line, int Column)> Places);

/// <summary>What <c>polypiler check</c> reports (#4571): the functions of a source, and the reasons that keep some from being translated.</summary>
public sealed partial class CheckReport {

  /// <summary>The version of the layout of the JSON, which <c>spec/schemas/check-report.schema.json</c> describes.</summary>
  public const int SchemaVersion = 1;

  /// <summary>How many places of a reason the text names.</summary>
  private const int PlacesShown = 3;

  /// <summary>Counts the functions by reason.</summary>
  /// <param name="from">The source language.</param>
  /// <param name="to">The target language, or <see langword="null"/> for none.</param>
  /// <param name="functions">The functions, or <see langword="null"/> where the import of the language names none of a source it refuses.</param>
  /// <param name="whole">What the translation of everything together is refused for.</param>
  /// <exception cref="ArgumentNullException"><paramref name="from"/> or <paramref name="whole"/> is <see langword="null"/>.</exception>
  public CheckReport(string from, string? to, IReadOnlyList<CheckedFunction>? functions, IReadOnlyList<Refusal> whole) {
    ArgumentNullException.ThrowIfNull(from);
    ArgumentNullException.ThrowIfNull(whole);
    (this.From, this.To, this.Functions) = (from, to, functions);
    this.Reasons = [.. whole.Select(refusal => (Function: -1, Refusal: refusal))
      .Concat((functions ?? []).SelectMany((function, index) => function.Refusals.Select(refusal => (Function: index, Refusal: refusal))))
      .GroupBy(entry => KeyOf(entry.Refusal))
      .Select(same => new CheckReason(same.Key.Stage, same.Key.Code, same.Key.Message, same.Select(entry => entry.Function).Where(index => index >= 0).Distinct().Count(),
        [.. same.Select(entry => entry.Refusal.Diagnostic).Where(diagnostic => diagnostic.File is not null).Select(diagnostic => (diagnostic.File!, diagnostic.Line, diagnostic.Column)).Distinct()
          .OrderBy(place => place.Item1, StringComparer.Ordinal).ThenBy(place => place.Line).ThenBy(place => place.Column)]))
      .OrderByDescending(reason => reason.Functions).ThenBy(reason => reason.Code, StringComparer.Ordinal).ThenBy(reason => reason.Message, StringComparer.Ordinal).ThenBy(reason => reason.Stage)];
  }

  /// <summary>The source language.</summary>
  public string From { get; }

  /// <summary>The target language, or <see langword="null"/> where only the import was checked.</summary>
  public string? To { get; }

  /// <summary>The functions, or <see langword="null"/> where they are not known.</summary>
  public IReadOnlyList<CheckedFunction>? Functions { get; }

  /// <summary>The reasons, those that block most functions first.</summary>
  public IReadOnlyList<CheckReason> Reasons { get; }

  private static (CheckStage Stage, string Code, string Message) KeyOf(Refusal refusal) => (refusal.Stage, refusal.Diagnostic.Code, FunctionNamed().Replace(refusal.Diagnostic.Message, ""));

  /// <summary>The function a message of a backend ends with, which is the place and no part of the reason.</summary>
  [GeneratedRegex(@" \(function '[^']*'\)$", RegexOptions.CultureInvariant)]
  private static partial Regex FunctionNamed();

  private int Count(FunctionState state) => this.Functions!.Count(function => function.State == state);

  /// <summary>The text: the totals, then every reason with the number of functions it blocks and its first places.</summary>
  /// <returns>The text, each line ending in LF.</returns>
  public string Text() {
    var text = new StringBuilder();
    if (this.Functions is null)
      text.Append(CultureInfo.InvariantCulture, $"functions not counted: the import of '{this.From}' names none of a source it refuses\n");
    else
      text.Append(CultureInfo.InvariantCulture, $"{Counted(this.Functions.Count)}: {this.Count(FunctionState.Translates)} translate, {this.Count(FunctionState.Refused)} refused, {this.Count(FunctionState.NotChecked)} not checked\n");

    foreach (var reason in this.Reasons) {
      text.Append(CultureInfo.InvariantCulture, $"\n{reason.Code} ({NameOf(reason.Stage)}){this.Blocks(reason)}: {reason.Message}\n");
      if (reason.Places.Count > 0)
        text.Append("  ").AppendJoin(", ", reason.Places.Take(PlacesShown).Select(place => string.Create(CultureInfo.InvariantCulture, $"{place.File}({place.Line},{place.Column})")))
          .Append(reason.Places.Count > PlacesShown ? string.Create(CultureInfo.InvariantCulture, $" and {reason.Places.Count - PlacesShown} more") : "").Append('\n');
    }

    return text.ToString();
  }

  /// <summary>How many functions a reason blocks; nothing where that is not known, because functions are not counted or not checked.</summary>
  private string Blocks(CheckReason reason) => reason.Functions > 0 ? $" blocks {Counted(reason.Functions)}"
    : this.Functions is null || this.Count(FunctionState.NotChecked) > 0 ? "" : " blocks no function by itself";

  private static string Counted(int count) => string.Create(CultureInfo.InvariantCulture, $"{count} {(count == 1 ? "function" : "functions")}");

  /// <summary>The JSON, as <c>spec/schemas/check-report.schema.json</c> describes it; a function names its reasons by their index.</summary>
  /// <returns>The JSON text, ending in LF.</returns>
  public string Json() {
    var indices = this.Reasons.Select((reason, index) => ((reason.Stage, reason.Code, reason.Message), index)).ToDictionary();
    return new JsonObject {
      ["schemaVersion"] = SchemaVersion,
      ["from"] = this.From,
      ["to"] = this.To,
      ["summary"] = this.Functions is null ? null : new JsonObject {
        ["functions"] = this.Functions.Count,
        ["translate"] = this.Count(FunctionState.Translates),
        ["refused"] = this.Count(FunctionState.Refused),
        ["notChecked"] = this.Count(FunctionState.NotChecked)
      },
      ["reasons"] = new JsonArray([.. this.Reasons.Select(reason => new JsonObject {
        ["stage"] = NameOf(reason.Stage),
        ["code"] = reason.Code,
        ["message"] = reason.Message,
        ["functions"] = this.Functions is null ? null : reason.Functions,
        ["places"] = new JsonArray([.. reason.Places.Select(place => new JsonObject { ["file"] = place.File, ["line"] = place.Line, ["column"] = place.Column })])
      })]),
      ["functions"] = this.Functions is null ? null : new JsonArray([.. this.Functions.Select(function => new JsonObject {
        ["name"] = function.Name,
        ["file"] = function.File,
        ["line"] = function.Line,
        ["state"] = function.State switch { FunctionState.Translates => "translates", FunctionState.Refused => "refused", _ => "not-checked" },
        ["reasons"] = new JsonArray([.. function.Refusals.Select(refusal => indices[KeyOf(refusal)]).Distinct().Order().Select(index => JsonValue.Create(index))])
      })])
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings("\n") + "\n";
  }

  private static string NameOf(CheckStage stage) => stage == CheckStage.Frontend ? "frontend" : "backend";

}
