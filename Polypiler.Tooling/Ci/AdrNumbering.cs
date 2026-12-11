using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Polypiler.Core;

namespace Polypiler.Tooling.Ci;

/// <summary>
/// The numbering rule of the decision records (<c>docs/adr/README.md</c>): every
/// <c>docs/adr/&lt;nnnn&gt;-&lt;slug&gt;.md</c> has a four-digit number no other record uses, lies in
/// the block of the area its line <c>Area: &lt;area&gt;</c> names, and is listed in the index
/// <c>docs/adr/README.md</c>, which lists no record that does not exist. A record whose header says
/// <c>Supersedes: ADR &lt;n&gt;</c> or <c>Supersedes in part: ADR &lt;n&gt;</c> names a record that exists, and
/// the index row of that record says <c>superseded by</c> or <c>superseded in part by</c> it. Every folder of
/// <c>docs/adr/evidence</c> is named after the number of a record that exists, and holds that record's evidence.
/// </summary>
public static partial class AdrNumbering {

  /// <summary>The folder of the records, relative to the repository root.</summary>
  public const string Folder = "docs/adr";

  /// <summary>The folder of the evidence of the records, relative to the repository root: one folder per record, named after its number.</summary>
  public const string Evidence = "docs/adr/evidence";

  /// <summary>The index of the records, relative to the repository root.</summary>
  public const string Index = "docs/adr/README.md";

  /// <summary>The blocks of numbers per area, and the names an <c>Area:</c> line may give each.</summary>
  public static IReadOnlyList<(int First, int Last, string[] Areas)> Blocks { get; } = [
    (1, 29, ["foundation", "infrastructure", "cli", "verification", "specs"]),
    (30, 59, ["catalogue", "catalog", "packaging", "adapters", "upstream"]),
    (60, 99, ["retro"]),
    (100, 199, ["ir", "types", "base"]),
    (200, 299, ["intrinsics", "analysis"]),
    (300, 399, ["optimization", "legalization", "de-dynamicization"]),
    (400, 499, ["recognition", "recovery"]),
    (500, 599, ["native", "assembler"]),
    (600, 699, ["interop"]),
    (700, 799, ["objects", "object model", "language profiles"]),
    (800, 899, ["permutation"]),
    (900, 999, ["bytecode", "portable formats"]),
    (1000, 2999, ["languages"])
  ];

  /// <summary>Checks the records of a repository.</summary>
  /// <param name="root">The repository root.</param>
  /// <returns>A <c>PLY0075</c> for every breach of the rule; none for a repository without <c>docs/adr</c>.</returns>
  public static IReadOnlyList<Diagnostic> Check(string root) {
    ArgumentNullException.ThrowIfNull(root);
    var folder = Path.Combine(root, Folder);
    if (!Directory.Exists(folder))
      return [];

    var problems = new List<Diagnostic>();
    var records = new List<(int Number, string File)>();
    var supersessions = new List<(int Number, int Superseded, bool InPart)>();
    foreach (var path in Directory.GetFiles(folder, "*.md").Order(StringComparer.Ordinal)) {
      var file = Path.GetFileName(path);
      if (file == "README.md")
        continue;

      var match = RecordName().Match(file);
      if (!match.Success) {
        problems.Add(CiDiagnostics.InconsistentWith($"ADR file {file} does not follow <nnnn>-<slug>.md"));
        continue;
      }

      var number = int.Parse(match.Groups["number"].Value, CultureInfo.InvariantCulture);
      records.Add((number, file));
      var text = File.ReadAllText(path);
      supersessions.AddRange(Supersessions(text).Select(supersession => (number, supersession.Number, supersession.InPart)));
      var area = AreaLine().Match(text);
      if (!area.Success) {
        problems.Add(CiDiagnostics.InconsistentWith($"ADR file {file} has no line 'Area: <area>' after its title"));
        continue;
      }

      var name = area.Groups["area"].Value.Trim();
      var block = Blocks.FirstOrDefault(candidate => candidate.Areas.Contains(name, StringComparer.OrdinalIgnoreCase));
      if (block.Areas is null)
        problems.Add(CiDiagnostics.InconsistentWith($"ADR file {file} names the unknown area '{name}'"));
      else if (number < block.First || number > block.Last)
        problems.Add(CiDiagnostics.InconsistentWith($"ADR file {file} lies outside the block {block.First:D4}–{block.Last:D4} of its area '{name}'"));
    }

    foreach (var group in records.GroupBy(record => record.Number).Where(group => group.Count() > 1))
      problems.Add(CiDiagnostics.InconsistentWith($"ADR number {group.Key:D4} is used by {string.Join(" and ", group.Select(record => record.File))}"));

    var index = Path.Combine(root, Index);
    var indexText = File.Exists(index) ? File.ReadAllText(index) : "";
    var listed = IndexLink().Matches(indexText).Select(link => link.Groups["file"].Value).ToHashSet(StringComparer.Ordinal);
    foreach (var record in records.Where(record => !listed.Contains(record.File)))
      problems.Add(CiDiagnostics.InconsistentWith($"ADR file {record.File} is not listed in {Index}"));
    foreach (var file in listed.Where(file => records.All(record => record.File != file)).Order(StringComparer.Ordinal))
      problems.Add(CiDiagnostics.InconsistentWith($"{Index} lists {file}, which does not exist"));

    problems.AddRange(SupersessionProblems(supersessions, records, indexText));
    problems.AddRange(EvidenceProblems(Path.Combine(root, Evidence), records));
    return problems;
  }

  /// <summary>
  /// The records a record's header says it supersedes: every <c>ADR &lt;n&gt;</c> after <c>Supersedes:</c>
  /// or <c>Supersedes in part:</c>, in the inline form (<c>**Supersedes in part:** [ADR 0001](…)</c>) or as
  /// a row of the header table (<c>| Supersedes in part | ADR 0001 |</c>). The header is the text before
  /// the first <c>## </c> heading, so prose that quotes the words is not read as a claim.
  /// </summary>
  /// <param name="text">The text of the record.</param>
  public static IReadOnlyList<(int Number, bool InPart)> Supersessions(string text) {
    ArgumentNullException.ThrowIfNull(text);
    var end = text.IndexOf("\n## ", StringComparison.Ordinal);
    var header = end < 0 ? text : text[..end];
    return [.. SupersedesClause().Matches(header)
      .SelectMany(clause => AdrReference().Matches(clause.Groups["references"].Value)
        .Select(reference => (int.Parse(reference.Groups["number"].Value, CultureInfo.InvariantCulture), clause.Groups["part"].Success)))];
  }

  private static IEnumerable<Diagnostic> SupersessionProblems(
    IEnumerable<(int Number, int Superseded, bool InPart)> supersessions, IReadOnlyCollection<(int Number, string File)> records, string index) {
    foreach (var (number, superseded, inPart) in supersessions.Distinct()) {
      var claim = $"record {number:D4} supersedes {superseded:D4}{(inPart ? " in part" : "")}";
      if (records.All(record => record.Number != superseded)) {
        yield return CiDiagnostics.InconsistentWith($"{claim}, but there is no record {superseded:D4}");
        continue;
      }

      var phrase = inPart ? "superseded in part by" : "superseded by";
      var row = IndexRow().Matches(index).FirstOrDefault(match => match.Groups["number"].Value == superseded.ToString("D4", CultureInfo.InvariantCulture))?.Value ?? "";
      var says = row.IndexOf(phrase, StringComparison.OrdinalIgnoreCase) is var at and >= 0
        && row[(at + phrase.Length)..].Contains(number.ToString("D4", CultureInfo.InvariantCulture), StringComparison.Ordinal);
      if (!says)
        yield return CiDiagnostics.InconsistentWith($"{claim}, but {superseded:D4}'s index row does not say so");
    }
  }

  private static IEnumerable<Diagnostic> EvidenceProblems(string folder, IReadOnlyCollection<(int Number, string File)> records) {
    if (!Directory.Exists(folder))
      yield break;
    foreach (var file in Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal))
      yield return CiDiagnostics.InconsistentWith($"{Evidence}/{file} is not in a folder named after a record");
    foreach (var name in Directory.GetDirectories(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal)) {
      if (!EvidenceName().IsMatch(name!))
        yield return CiDiagnostics.InconsistentWith($"{Evidence}/{name} is not named after the four-digit number of a record");
      else if (records.All(record => record.Number != int.Parse(name!, CultureInfo.InvariantCulture)))
        yield return CiDiagnostics.InconsistentWith($"{Evidence}/{name} holds the evidence of no record: there is no record {name}");
    }
  }

  [GeneratedRegex(@"^\d{4}$")]
  private static partial Regex EvidenceName();

  [GeneratedRegex(@"^(?<number>\d{4})-[a-z0-9]+(-[a-z0-9]+)*\.md$")]
  private static partial Regex RecordName();

  [GeneratedRegex(@"\A[^\n]*\n(?:[ \t]*\r?\n)*Area:(?<area>[^\r\n]*)")]
  private static partial Regex AreaLine();

  [GeneratedRegex(@"\]\((?<file>\d{4}-[a-z0-9-]+\.md)\)")]
  private static partial Regex IndexLink();

  [GeneratedRegex(@"Supersedes(?<part> in part)?(?:\*\*)?\s*[:|](?:\*\*)?(?<references>[^·|\r\n]*)")]
  private static partial Regex SupersedesClause();

  [GeneratedRegex(@"ADR (?<number>\d{4})\b")]
  private static partial Regex AdrReference();

  [GeneratedRegex(@"^\| \[(?<number>\d{4})\]\([^\r\n]*", RegexOptions.Multiline)]
  private static partial Regex IndexRow();

}
