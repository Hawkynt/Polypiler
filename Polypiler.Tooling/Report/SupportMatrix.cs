using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Polypiler.Tooling.Report;

/// <summary>One language or format of the support matrix, as its file under <c>docs/support</c> describes it.</summary>
/// <param name="Id">The file name without its extension.</param>
/// <param name="Name">The name readers know it by.</param>
/// <param name="Table">The table of the README it belongs to: <c>languages</c> or <c>formats</c>.</param>
/// <param name="Order">The place in the table; equal places are ordered by <paramref name="Id"/>.</param>
/// <param name="Dialect">The dialects and versions, as Markdown.</param>
/// <param name="Reads">How much of it is read: <c>full</c>, <c>partial</c> or <c>planned</c>.</param>
/// <param name="Writes">How much of it is written, in the same words.</param>
/// <param name="Sources">The names <c>translate --from</c> takes for it.</param>
/// <param name="Targets">The names <c>translate --to</c> takes for it, each with the prefix of its profiles after a colon where several rows share it.</param>
public sealed record SupportRow(string Id, string Name, string Table, int Order, string Dialect, string Reads, string Writes,
  IReadOnlyList<string> Sources, IReadOnlyList<string> Targets) {

  private static readonly string[] _keys = ["name", "table", "order", "dialect", "reads", "writes", "sources", "targets"];

  /// <summary>Reads the metadata between the two <c>---</c> lines a file opens with.</summary>
  /// <param name="id">The file name without its extension.</param>
  /// <param name="shown">The path messages name.</param>
  /// <param name="text">The text of the file.</param>
  /// <param name="problems">Receives what is wrong with it.</param>
  /// <returns>The row, or <see langword="null"/> when something is wrong.</returns>
  public static SupportRow? Parse(string id, string shown, string text, ICollection<string> problems) {
    ArgumentNullException.ThrowIfNull(text);
    ArgumentNullException.ThrowIfNull(problems);
    var lines = text.ReplaceLineEndings("\n").Split('\n');
    var end = Array.IndexOf(lines, "---", 1);
    if (lines[0] != "---" || end < 0) {
      problems.Add($"'{shown}' does not open with metadata between two '---' lines");
      return null;
    }

    var before = problems.Count;
    var values = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var line in lines[1..end]) {
      var colon = line.IndexOf(':', StringComparison.Ordinal);
      var key = colon < 0 ? line : line[..colon];
      if (!_keys.Contains(key))
        problems.Add($"'{shown}' has the unknown metadata line '{line}'");
      else if (!values.TryAdd(key, line[(colon + 1)..].Trim()))
        problems.Add($"'{shown}' gives '{key}' more than once");
    }

    foreach (var key in _keys.Where(key => !values.ContainsKey(key)))
      problems.Add($"'{shown}' lacks '{key}'");
    if (problems.Count > before)
      return null;

    if (values["name"].Length == 0)
      problems.Add($"'{shown}' has an empty 'name'");
    if (values["table"] is not ("languages" or "formats"))
      problems.Add($"'{shown}' has the table '{values["table"]}'; it is 'languages' or 'formats'");
    if (!int.TryParse(values["order"], NumberStyles.None, CultureInfo.InvariantCulture, out var order))
      problems.Add($"'{shown}' has the order '{values["order"]}', which is no whole number");
    foreach (var key in new[] { "reads", "writes" })
      if (values[key] is not ("full" or "partial" or "planned"))
        problems.Add($"'{shown}' has '{key}: {values[key]}'; it is 'full', 'partial' or 'planned'");

    return problems.Count > before
      ? null
      : new(id, values["name"], values["table"], order, values["dialect"], values["reads"], values["writes"], Names(values["sources"]), Names(values["targets"]));
  }

  private static string[] Names(string value) => value.Split(' ', StringSplitOptions.RemoveEmptyEntries);

}

/// <summary>The support matrix of the README: its rows checked against what the executable translates, and its tables.</summary>
public static class SupportMatrix {

  /// <summary>How many profiles a cell names before it gives the first, the last and their number.</summary>
  private const int ShownProfiles = 4;

  /// <summary>
  /// What the rows say that the executable does not: a language it does not register, and a registered
  /// one no row names. A row may be read or written without a name, by a library the command line does not reach.
  /// </summary>
  /// <param name="rows">The rows.</param>
  /// <param name="sources">The languages <c>translate --from</c> takes.</param>
  /// <param name="targets">The languages <c>translate --to</c> takes, with their profiles.</param>
  /// <returns>The problems, empty when the rows agree with the executable.</returns>
  public static IReadOnlyList<string> Problems(IReadOnlyList<SupportRow> rows, IReadOnlyList<string> sources, IReadOnlyList<ShowcaseTarget> targets) {
    ArgumentNullException.ThrowIfNull(rows);
    ArgumentNullException.ThrowIfNull(sources);
    ArgumentNullException.ThrowIfNull(targets);
    var problems = new List<string>();
    foreach (var row in rows) {
      problems.AddRange(row.Sources.Where(name => !sources.Contains(name)).Select(name => $"'{row.Id}' names the source '{name}', which 'translate --from' does not take"));
      problems.AddRange(row.Targets.Where(name => Profiles(name, targets).Count == 0).Select(name => $"'{row.Id}' names the target '{name}', which 'translate --to' does not take"));
      if (row.Writes != "planned" || row.Targets.Count == 0)
        continue;

      problems.Add($"'{row.Id}' names a target but says 'writes: planned'");
    }

    problems.AddRange(sources.Where(name => !rows.Any(row => row.Sources.Contains(name))).Select(name => $"no row names the source '{name}'"));
    foreach (var target in targets) {
      var named = rows.SelectMany(row => row.Targets).Where(name => Backend(name) == target.Backend).SelectMany(name => Profiles(name, targets)).ToHashSet(StringComparer.Ordinal);
      if (named.Count == 0)
        problems.Add($"no row names the target '{target.Backend}'");
      else
        problems.AddRange(target.Profiles.Where(profile => !named.Contains(profile)).Select(profile => $"no row names the profile '{profile}' of the target '{target.Backend}'"));
    }

    return problems;
  }

  /// <summary>One table of the matrix as Markdown, its names linked to the files that describe them.</summary>
  /// <param name="rows">All rows.</param>
  /// <param name="table"><c>languages</c> or <c>formats</c>.</param>
  /// <param name="targets">The languages <c>translate --to</c> takes, with their profiles.</param>
  /// <param name="directory">The directory of the files, relative to the document.</param>
  /// <returns>The table, ending in a line feed.</returns>
  public static string Table(IReadOnlyList<SupportRow> rows, string table, IReadOnlyList<ShowcaseTarget> targets, string directory) {
    ArgumentNullException.ThrowIfNull(rows);
    ArgumentNullException.ThrowIfNull(targets);
    var head = table == "languages"
      ? "| Language | Dialect / version | Frontend | Backend | Profiles (`--profile`) |"
      : "| Format / instruction set | Dialect / variant | Lift | Emit | Profiles (`--profile`) |";
    var body = rows.Where(row => row.Table == table).OrderBy(row => row.Order).ThenBy(row => row.Id, StringComparer.Ordinal)
      .Select(row => $"| [{row.Name}]({directory}/{row.Id}.md) | {row.Dialect} | {Sign(row.Reads)} | {Sign(row.Writes)} | {Cell(row, targets)} |");
    return string.Join('\n', [head, "| --- | --- | :---: | :---: | --- |", .. body]) + "\n";
  }

  /// <summary>Replaces what stands between the two marks of a block.</summary>
  /// <param name="document">The document.</param>
  /// <param name="block">The name of the block.</param>
  /// <param name="content">What stands between the marks afterwards.</param>
  /// <returns>The document, or <see langword="null"/> when it does not hold the two marks once each, in order.</returns>
  public static string? Replace(string document, string block, string content) {
    ArgumentNullException.ThrowIfNull(document);
    return Bounds(document, block) is var (from, to) ? document[..from] + content + document[to..] : null;
  }

  /// <summary>What stands between the two marks of a block.</summary>
  /// <param name="document">The document.</param>
  /// <param name="block">The name of the block.</param>
  /// <returns>The content, or <see langword="null"/> when the document does not hold the two marks once each, in order.</returns>
  public static string? Content(string document, string block) {
    ArgumentNullException.ThrowIfNull(document);
    return Bounds(document, block) is var (from, to) ? document[from..to] : null;
  }

  /// <summary>
  /// What a table of the README claims that the files do not: a direction shown above the one its file
  /// states, a name without a file, and a row that cannot be read. One that claims less is behind, which the
  /// refresh on the default branch puts right.
  /// </summary>
  /// <param name="table">The text between the marks of the block.</param>
  /// <param name="rows">All rows.</param>
  /// <param name="directory">The directory of the files, relative to the document.</param>
  /// <returns>The problems.</returns>
  public static IReadOnlyList<string> Claims(string table, IReadOnlyList<SupportRow> rows, string directory) {
    ArgumentNullException.ThrowIfNull(table);
    ArgumentNullException.ThrowIfNull(rows);
    var problems = new List<string>();
    foreach (var line in ReadmeStatus.Body(table)) {
      var cells = ReadmeStatus.Cells(line);
      if (cells.Length != 7 || Rank(cells[3]) < 0 || Rank(cells[4]) < 0) {
        problems.Add($"the row '{line}' cannot be read");
        continue;
      }

      if (rows.FirstOrDefault(row => cells[1] == $"[{row.Name}]({directory}/{row.Id}.md)") is not { } row) {
        problems.Add($"{cells[1]} has no file under '{directory}'");
        continue;
      }

      foreach (var (shown, stated, direction) in new[] { (cells[3], row.Reads, "reads"), (cells[4], row.Writes, "writes") })
        if (Rank(shown) > Rank(Sign(stated)))
          problems.Add($"{row.Name} is shown with {shown} but '{directory}/{row.Id}.md' says '{direction}: {stated}'");
    }

    return problems;
  }

  private static int Rank(string sign) => Array.IndexOf(["—", "⚠️", "✅"], sign);

  private static (int From, int To)? Bounds(string document, string block) {
    var (start, end) = ($"<!-- {block}:start -->\n", $"<!-- {block}:end -->");
    var (from, to) = (document.IndexOf(start, StringComparison.Ordinal), document.IndexOf(end, StringComparison.Ordinal));
    return from < 0 || to < from || document.LastIndexOf(start, StringComparison.Ordinal) != from || document.LastIndexOf(end, StringComparison.Ordinal) != to
      ? null
      : (from + start.Length, to);
  }

  private static string Cell(SupportRow row, IReadOnlyList<ShowcaseTarget> targets) {
    var profiles = row.Targets.SelectMany(name => Profiles(name, targets)).ToArray();
    return profiles.Length <= ShownProfiles
      ? string.Join(", ", profiles.Select(Code))
      : $"{Code(profiles[0])} … {Code(profiles[^1])} ({profiles.Length})";
  }

  private static string Code(string profile) => $"`{profile}`";

  private static string Sign(string state) => state switch { "full" => "✅", "partial" => "⚠️", _ => "—" };

  private static string Backend(string name) => name.Split(':')[0];

  private static IReadOnlyList<string> Profiles(string name, IReadOnlyList<ShowcaseTarget> targets) {
    var parts = name.Split(':', 2);
    var profiles = targets.FirstOrDefault(target => target.Backend == parts[0])?.Profiles ?? [];
    return parts.Length == 1 ? profiles : [.. profiles.Where(profile => profile.StartsWith(parts[1], StringComparison.Ordinal))];
  }

}
