using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Polypiler.Catalog;
using Polypiler.Core;

namespace Polypiler.Cli.Search;

/// <summary>
/// The <c>search</c> command (#636): turns a name somebody remembers into the catalogue ID <c>generate</c> takes.
/// <c>polypiler search &lt;query&gt; [--language &lt;language&gt;] [--limit &lt;n&gt;] [--format text|json] [--catalog &lt;path&gt;]</c>.
/// It only reads the catalogue; every valid search exits with 0, one without a hit too.
/// </summary>
public sealed class SearchCommand : ICliCommand {

  /// <summary>The fewest hits <c>--limit</c> allows.</summary>
  public const int MinLimit = 1;

  /// <summary>The most hits <c>--limit</c> allows.</summary>
  public const int MaxLimit = 1000;

  /// <summary>The hits without <c>--limit</c>.</summary>
  public const int DefaultLimit = 20;

  private const string Language = "--language";
  private const string Limit = "--limit";
  private const string Format = "--format";
  private const string CatalogOption = "--catalog";

  /// <inheritdoc/>
  public string Name => "search";

  /// <inheritdoc/>
  public string Description => "find a catalogued algorithm by name, alias or tag and the languages it is verified in";

  /// <inheritdoc/>
  public void Configure(Command command) {
    ArgumentNullException.ThrowIfNull(command);
    command.Arguments.Add(new Argument<string>("query") { Description = "the words to find; every one must match" });
    command.Options.Add(new Option<string>(Language) { Description = "only algorithms whose source or a verified target is this language", HelpName = "language" });
    command.Options.Add(new Option<string>(Limit) { Description = $"the most results, {MinLimit} to {MaxLimit} (default {DefaultLimit})", HelpName = "n" });
    command.Options.Add(OptionRules.AcceptOnly(new Option<string>(Format) { Description = "the output format", HelpName = "format", DefaultValueFactory = _ => "text" }, "text", "json"));
    command.Options.Add(new Option<string>(CatalogOption) { Description = "the catalogue directory or its index.json; by default the one POLYPILER_CATALOG or the current directory names", HelpName = "path" });
  }

  /// <inheritdoc/>
  public int Execute(ParseResult parse, CliContext context) {
    ArgumentNullException.ThrowIfNull(parse);
    ArgumentNullException.ThrowIfNull(context);
    var symbol = parse.CommandResult.Command;
    string? Value(string name) => parse.GetValue((Option<string>)symbol.Options.First(option => option.Name == name));
    var query = parse.GetValue((Argument<string>)symbol.Arguments[0])!;
    if (CatalogSearch.Terms(query).Count == 0)
      return Usage(context, "the query must contain at least one letter or digit");

    var limit = DefaultLimit;
    if (Value(Limit) is { } text && (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit is < MinLimit or > MaxLimit))
      return Usage(context, $"'{Limit}' must be a whole number from {MinLimit} to {MaxLimit}, not '{text}'");

    var language = Value(Language);
    if (language is not null && !TranslateCommand.Languages.Contains(language))
      return Usage(context, $"unknown language '{language}'; expected one of: {string.Join(", ", TranslateCommand.Languages)}");

    if (CatalogReader.Load(Value(CatalogOption), context) is not { } catalog)
      return (int)ExitCode.EnvironmentError;

    var hits = CatalogSearch.Find(catalog.Entries, query, language, limit);
    context.Output.Write(Value(Format) == "json" ? Json(query, hits) : Text(query, hits));
    return (int)ExitCode.Success;
  }

  private static int Usage(CliContext context, string message) {
    context.Report(Diagnostic.Create(CliDiagnostics.CommandLine, null, message));
    return (int)ExitCode.UsageError;
  }

  /// <summary>
  /// The text output: per hit <c>&lt;id&gt;  &lt;title&gt;  [&lt;source&gt; → &lt;targets&gt;]</c>, the targets
  /// comma-separated or <c>-</c>, then <c>&lt;n&gt; result(s)</c>; without a hit the one line
  /// <c>no algorithm matches '&lt;query&gt;'</c>.
  /// </summary>
  /// <param name="query">The query as typed.</param>
  /// <param name="hits">The hits.</param>
  /// <returns>The text, each line ending in LF.</returns>
  public static string Text(string query, IReadOnlyList<SearchHit> hits) {
    ArgumentNullException.ThrowIfNull(query);
    ArgumentNullException.ThrowIfNull(hits);
    if (hits.Count == 0)
      return $"no algorithm matches '{query}'\n";

    var text = new StringBuilder();
    foreach (var hit in hits)
      text.Append(hit.Id).Append("  ").Append(hit.Title).Append("  [").Append(hit.Source).Append(" → ")
        .Append(hit.Targets.Count == 0 ? "-" : string.Join(", ", hit.Targets)).Append("]\n");
    return text.Append(hits.Count.ToString(CultureInfo.InvariantCulture)).Append(" result(s)\n").ToString();
  }

  /// <summary>The JSON output: <c>{"query", "results": [{"id", "title", "source", "targets", "score"}]}</c>.</summary>
  /// <param name="query">The query as typed.</param>
  /// <param name="hits">The hits.</param>
  /// <returns>The JSON text, ending in LF.</returns>
  public static string Json(string query, IReadOnlyList<SearchHit> hits) {
    ArgumentNullException.ThrowIfNull(query);
    ArgumentNullException.ThrowIfNull(hits);
    var results = new JsonArray([.. hits.Select(hit => (JsonNode)new JsonObject {
      ["id"] = hit.Id,
      ["title"] = hit.Title,
      ["source"] = hit.Source,
      ["targets"] = new JsonArray([.. hit.Targets.Select(target => (JsonNode)target)]),
      ["score"] = hit.Score
    })]);
    return new JsonObject { ["query"] = query, ["results"] = results }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings("\n") + "\n";
  }

}
