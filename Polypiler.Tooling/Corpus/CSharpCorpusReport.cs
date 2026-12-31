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

  private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal);

}
