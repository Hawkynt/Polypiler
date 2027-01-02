using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Polypiler.Core.Verification.Capabilities;
using Polypiler.Core.Verification.Gates;
using Polypiler.Tooling.Corpus;

namespace Polypiler.Tooling.Report;

/// <summary>What one target does with a corpus, as the summary of the corpus report counts it.</summary>
/// <param name="From">The language the corpus is written in, as <c>translate --from</c> takes it.</param>
/// <param name="To">The target, as <c>translate --to</c> takes it.</param>
/// <param name="Name">The name of the corpus.</param>
/// <param name="Path">The report, relative to the repository.</param>
/// <param name="Passing">The entries that pass every case.</param>
/// <param name="Entries">All entries.</param>
public sealed record CorpusCount(string From, string To, string Name, string Path, int Passing, int Entries);

/// <summary>
/// The status table of the README (#4576): every pair of languages the capability report or a corpus
/// report names, with the state of the one and the counts of the others, and the search for what the
/// README claims beyond them.
/// </summary>
public static partial class ReadmeStatus {

  /// <summary>The name of the block of the README that holds the table.</summary>
  public const string Block = "status";

  /// <summary>The corpus reports, with the language each corpus is written in and its name.</summary>
  public static IReadOnlyList<(string Path, string From, string Name)> Corpora { get; } = [
    ("docs/corpus/cipher.md", "javascript", "Cipher"),
    ("docs/corpus/compression.md", "csharp", "CompressionWorkbench"),
    ("docs/corpus/images.md", "csharp", "PNGCrushCS")
  ];

  /// <summary>
  /// Reads the table under <c>## Summary</c> of a corpus report, and that of its whole folders, which has a
  /// column per target and counts as a corpus of its own.
  /// </summary>
  /// <param name="path">The report, relative to the repository.</param>
  /// <param name="from">The language the corpus is written in.</param>
  /// <param name="name">The name of the corpus.</param>
  /// <param name="text">The text of the report.</param>
  /// <returns>A count per target, empty when the report has no summary.</returns>
  public static IReadOnlyList<CorpusCount> Counts(string path, string from, string name, string text) {
    ArgumentNullException.ThrowIfNull(text);
    var lines = text.ReplaceLineEndings("\n").Split('\n');
    var counts = Section(lines, "## Summary").Select(line => SummaryRow().Match(line)).Where(match => match.Success)
      .Select(match => new CorpusCount(from, match.Groups["target"].Value, name, path, Number(match, "passing"), Number(match, "entries"))).ToList();
    var folders = Section(lines, CSharpCorpusReport.FoldersHeading).Where(line => line.StartsWith('|')).Select(Cells).ToList();
    if (folders.Count > 2)
      foreach (var column in Enumerable.Range(0, folders[0].Length).Where(column => TargetName().IsMatch(folders[0][column])))
        counts.Add(new(from, folders[0][column], $"{name} folders", path, folders.Skip(2).Count(row => AllPass().IsMatch(row[column])), folders.Count - 2));
    return counts;
  }

  /// <summary>The table as Markdown.</summary>
  /// <param name="report">The capability report.</param>
  /// <param name="counts">The counts of every corpus.</param>
  /// <returns>The table, ending in a line feed.</returns>
  public static string Table(CapabilityReport report, IReadOnlyList<CorpusCount> counts) {
    ArgumentNullException.ThrowIfNull(report);
    ArgumentNullException.ThrowIfNull(counts);
    var pairs = report.Pairs.Select(pair => (pair.From, pair.To)).Concat(counts.Select(count => (count.From, count.To))).Distinct()
      .OrderBy(pair => pair.From, StringComparer.Ordinal).ThenBy(pair => pair.To, StringComparer.Ordinal);
    var rows = pairs.Select(pair => {
      var passed = counts.Where(count => (count.From, count.To) == pair).Select(count => $"{count.Passing} of {count.Entries} [{count.Name}]({count.Path})");
      return $"| `{pair.From}` | `{pair.To}` | {GateStates.Name(Highest(report, pair.From, pair.To))} | {string.Join(", ", passed.DefaultIfEmpty("—"))} |";
    });
    return string.Join('\n', ["| `--from` | `--to` | State | Algorithms that pass every test |", "| --- | --- | --- | --- |", .. rows]) + "\n";
  }

  /// <summary>
  /// What a status table claims that the reports do not: a state above the one of the pair, more passing
  /// algorithms than the corpus report counts, and a row that cannot be read. A table that claims less is
  /// behind, which the refresh on the default branch puts right.
  /// </summary>
  /// <param name="table">The text between the marks of the block.</param>
  /// <param name="report">The capability report.</param>
  /// <param name="counts">The counts of every corpus.</param>
  /// <returns>The problems.</returns>
  public static IReadOnlyList<string> Claims(string table, CapabilityReport report, IReadOnlyList<CorpusCount> counts) {
    ArgumentNullException.ThrowIfNull(table);
    ArgumentNullException.ThrowIfNull(report);
    ArgumentNullException.ThrowIfNull(counts);
    var problems = new List<string>();
    foreach (var line in Body(table)) {
      var row = StatusRow().Match(line);
      if (!row.Success || !GateStates.TryParse(row.Groups["state"].Value, out var claimed)) {
        problems.Add($"the status row '{line}' cannot be read");
        continue;
      }

      var (from, to) = (row.Groups["from"].Value, row.Groups["to"].Value);
      var proved = Highest(report, from, to);
      if (claimed > proved)
        problems.Add($"{from} -> {to} is shown as '{GateStates.Name(claimed)}' but the capability report gives '{GateStates.Name(proved)}'");

      var cell = row.Groups["corpora"].Value;
      if (cell == "—")
        continue;

      foreach (var part in cell.Split(", ")) {
        var count = CountCell().Match(part);
        if (!count.Success) {
          problems.Add($"the status row '{line}' cannot be read");
          continue;
        }

        var (name, path) = (count.Groups["name"].Value, count.Groups["path"].Value);
        var found = counts.FirstOrDefault(known => known.From == from && known.To == to && known.Name == name && known.Path == path);
        if (found is null)
          problems.Add($"{from} -> {to} is shown with the corpus '{name}', whose report does not name the target");
        else if (Number(count, "passing") > found.Passing)
          problems.Add($"{from} -> {to} is shown with {count.Groups["passing"].Value} passing algorithms of '{name}' but its report counts {found.Passing}");
      }
    }

    return problems;
  }

  /// <summary>The rows of a Markdown table below its head.</summary>
  /// <param name="table">The table, or nothing.</param>
  internal static IEnumerable<string> Body(string table)
    => table.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(2);

  /// <summary>The cells of a row; an escaped bar belongs to its cell.</summary>
  /// <param name="line">The row.</param>
  internal static string[] Cells(string line) => [.. Bar().Split(line).Select(cell => cell.Trim())];

  private static IEnumerable<string> Section(IEnumerable<string> lines, string heading)
    => lines.SkipWhile(line => line != heading).Skip(1).TakeWhile(line => !line.StartsWith("## ", StringComparison.Ordinal));

  private static GateState Highest(CapabilityReport report, string from, string to)
    => report.Pairs.Where(pair => pair.From == from && pair.To == to).Select(pair => pair.State).DefaultIfEmpty(GateState.Planned).Max();

  private static int Number(Match match, string group) => int.Parse(match.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture);

  // Target, entries, translated, built and run, passing; the report of Cipher has one column more.
  [GeneratedRegex(@"^\| (?<target>[a-z]+) \| (?<entries>\d{1,9}) \| \d+ \| \d+ \| (?<passing>\d{1,9}) \|(?: \d+ \|)?$")]
  private static partial Regex SummaryRow();

  // The heads of the other columns begin with a capital letter.
  [GeneratedRegex("^[a-z]+$")]
  private static partial Regex TargetName();

  [GeneratedRegex(@"^(\d+) / \1 pass$")]
  private static partial Regex AllPass();

  [GeneratedRegex(@"(?<!\\)\|")]
  private static partial Regex Bar();

  [GeneratedRegex(@"^\| `(?<from>[^`]+)` \| `(?<to>[^`]+)` \| (?<state>\S+) \| (?<corpora>[^|]+) \|$")]
  private static partial Regex StatusRow();

  [GeneratedRegex(@"^(?<passing>\d{1,9}) of \d+ \[(?<name>[^\]]+)\]\((?<path>[^)]+)\)$")]
  private static partial Regex CountCell();

}
