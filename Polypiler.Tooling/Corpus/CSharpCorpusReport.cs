using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Tooling.Cipher;

namespace Polypiler.Tooling.Corpus;

/// <summary>The table of a run of the C# corpus as Markdown (#2886): the entries each target passes, and a row per entry.</summary>
public static class CSharpCorpusReport {

  /// <summary>The Markdown of a run.</summary>
  /// <param name="rows">The entries, in the order of the list.</param>
  /// <param name="targets">The targets, in the order of the columns.</param>
  /// <param name="header">What stands above the summary: the title and how the table was made.</param>
  public static string Markdown(IReadOnlyList<CSharpCorpusRow> rows, IReadOnlyList<KatTarget> targets, string header) {
    ArgumentNullException.ThrowIfNull(rows);
    ArgumentNullException.ThrowIfNull(targets);
    ArgumentNullException.ThrowIfNull(header);
    var text = new StringBuilder(header.TrimEnd()).Append("\n\n## Summary\n\n| Target | Entries | Translated | Built and run | Every case passes |\n| --- | ---: | ---: | ---: | ---: |\n");
    foreach (var (target, index) in targets.Select((target, index) => (target, index))) {
      var results = rows.Select(row => row.Targets[index]).ToList();
      text.Append($"| {target.Name} | {rows.Count} | {results.Count(result => result.Stage != KatStage.Refused)} | {results.Count(result => result.Stage == KatStage.Ran)} | {results.Count(result => result.AllPassed)} |\n");
    }

    text.Append($"\n## Entries\n\n| Entry | Class | Methods | Published / all cases |{string.Concat(targets.Select(target => $" {target.Name} |"))}\n");
    text.Append($"| --- | --- | --- | ---: |{string.Concat(targets.Select(_ => " --- |"))}\n");
    foreach (var row in rows) {
      var methods = string.Join(", ", row.Entry.Methods.Select(method => $"`{method.Name}`"));
      var uses = row.Entry.Uses is { Count: > 0 } used ? $" with {string.Join(", ", used.Select(type => $"`{type}`"))}" : "";
      text.Append($"| `{row.Entry.Id}` | {(row.Entry.Adapter is null ? "" : "adapter ")}`{row.Entry.Type}`{uses} | {methods} | {row.Vectors} / {row.Cases} |{string.Concat(row.Targets.Select(result => $" {Cell(KatReport.Status(result))} |"))}\n");
    }

    return text.ToString();
  }

  /// <summary>The heading of the part about whole folders (#4572), the last one of a report.</summary>
  public const string FoldersHeading = "## Whole folders";

  /// <summary>The part about whole folders: a row per folder, a column per target.</summary>
  /// <param name="rows">The folders, in the order of the list.</param>
  /// <param name="targets">The targets, in the order of the columns.</param>
  /// <param name="selection">How the command line named them, <c>--folders</c>.</param>
  public static string Folders(IReadOnlyList<CSharpCorpusRow> rows, IReadOnlyList<KatTarget> targets, string selection) {
    ArgumentNullException.ThrowIfNull(rows);
    ArgumentNullException.ThrowIfNull(targets);
    var text = new StringBuilder($"""
      {FoldersHeading}

      Every file of a folder, unchanged and with the files it needs from elsewhere, as one `polypiler translate
      <folder> --implicit-usings` (#4572). Random bytes, runs, repetitions and text of up to 64 KiB go through both
      programs, and the original's streams back, whole and damaged. Written by
      `{Program.Name} corpus {CSharpCorpusCommand.Verb} {selection} --targets {string.Join(',', targets.Select(target => target.Name))} --report <file>`.

      | Folder | Methods | Published / all cases |{string.Concat(targets.Select(target => $" {target.Name} |"))}
      | --- | --- | ---: |{string.Concat(targets.Select(_ => " --- |"))}

      """.ReplaceLineEndings("\n"));
    foreach (var row in rows)
      text.Append($"| `{row.Entry.Id}` | {string.Join(", ", row.Entry.Methods.Select(method => $"`{method.Name}`"))} | {row.Vectors} / {row.Cases} |{string.Concat(row.Targets.Select(result => $" {Cell(KatReport.Status(result))} |"))}\n");
    return text.ToString();
  }

  /// <summary>A report as its part about classes and the one about folders, each empty where the report has none.</summary>
  /// <param name="report">The text of the report.</param>
  public static (string Classes, string Folders) Split(string report) {
    ArgumentNullException.ThrowIfNull(report);
    var text = report.ReplaceLineEndings("\n");
    var at = text.StartsWith(FoldersHeading + "\n", StringComparison.Ordinal) ? 0 : text.IndexOf("\n" + FoldersHeading + "\n", StringComparison.Ordinal) is var found and >= 0 ? found + 1 : text.Length;
    return (text[..at].TrimEnd('\n'), text[at..].TrimEnd('\n'));
  }

  /// <summary>Both parts as one report; the opposite of <see cref="Split"/>.</summary>
  /// <param name="classes">The part about classes.</param>
  /// <param name="folders">The part about folders.</param>
  public static string Join(string classes, string folders)
    => string.Join("\n\n", new[] { classes, folders }.Where(part => !string.IsNullOrEmpty(part)).Select(part => part.TrimEnd('\n'))) + "\n";

  private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal);

}
