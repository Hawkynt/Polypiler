using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Polypiler.Tests.Support;

/// <summary>
/// The checks of the documentation the unit tests and the bindings of the documentation features
/// share: the parts of the PRD and their chapters, the architecture guides and the relative links of
/// a Markdown text.
/// </summary>
internal static class DocumentationChecks {

  /// <summary>The repository.</summary>
  public static string Root { get; } = RepositoryRoot();

  /// <summary>The text of a file of the repository.</summary>
  public static string Read(string path) => File.ReadAllText(Path.Combine(Root, path));

  /// <summary>The parts of the PRD, in order.</summary>
  public static string[] Parts() => [.. Directory.GetFiles(Path.Combine(Root, "docs/prd"), "*.md").Order(StringComparer.Ordinal)];

  /// <summary>The architecture guides and the README, which draws the architecture too.</summary>
  public static IEnumerable<string> ArchitecturePaths()
    => Directory.GetFiles(Path.Combine(Root, "docs/architecture"), "*.md").Order(StringComparer.Ordinal).Append(Path.Combine(Root, "README.md"));

  /// <summary>The numbers of the chapters a part opens with <c>## n.</c>.</summary>
  public static IEnumerable<int> Chapters(string text)
    => Regex.Matches(text, @"(?m)^## (\d+)\. ").Select(match => int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));

  /// <summary>Every chapter from 1 to 34 that is missing, repeated or out of that range.</summary>
  public static List<string> ChapterErrors(IEnumerable<int> chapters) {
    var values = chapters.ToArray();
    var errors = Enumerable.Range(1, 34).Except(values).Select(chapter => "missing chapter " + chapter).ToList();
    errors.AddRange(values.GroupBy(chapter => chapter).Where(group => group.Count() > 1)
      .Select(group => "duplicate chapter " + group.Key));
    errors.AddRange(values.Where(chapter => chapter < 1 || chapter > 34)
      .Select(chapter => "unexpected chapter " + chapter));
    return errors;
  }

  /// <summary>The relative links of a Markdown text whose target is neither a file nor a directory of the repository.</summary>
  public static List<string> LinkErrors(string source, string markdown) {
    var failures = new List<string>();
    foreach (Match match in Regex.Matches(markdown, @"\[[^\]\r\n]+\]\(([^)\s]+)\)")) {
      var target = match.Groups[1].Value;
      if (target.StartsWith('#') || Uri.TryCreate(target, UriKind.Absolute, out _))
        continue;
      var file = Uri.UnescapeDataString(target.Split('#')[0]);
      var path = Path.GetFullPath(Path.Combine(Root, Path.GetDirectoryName(source)!, file));
      if (!File.Exists(path) && !Directory.Exists(path))
        failures.Add(source + " -> " + target);
    }
    return failures;
  }

  /// <summary>The relative links of a Markdown text whose target, relative to the repository, does not exist as <paramref name="exists"/> says.</summary>
  public static List<string> MissingLinks(string source, string markdown, Func<string, bool> exists) {
    var missing = new List<string>();
    foreach (Match match in Regex.Matches(markdown, @"\[[^\]\r\n]+\]\(([^)\s]+)\)")) {
      var target = match.Groups[1].Value;
      if (target.StartsWith('#') || Uri.TryCreate(target, UriKind.Absolute, out _))
        continue;
      target = Uri.UnescapeDataString(target.Split('#')[0]);
      var absolute = Path.GetFullPath(Path.Combine(Root, Path.GetDirectoryName(source)!, target));
      var relative = Path.GetRelativePath(Root, absolute).Replace('\\', '/');
      if (!exists(relative))
        missing.Add(source + " -> " + relative);
    }
    return missing;
  }

  /// <summary>The text of a file of the repository with every line ending a line feed, as a checkout on any system gives it.</summary>
  public static string ReadLf(string path) => Read(path).Replace("\r\n", "\n", StringComparison.Ordinal);

  /// <summary>The texts of the Markdown headings of a text, without their <c>#</c> marks, in order.</summary>
  public static List<string> Headings(string markdown)
    => [.. Regex.Matches(markdown, @"(?m)^#{1,6} +(.+?)\s*$").Select(match => match.Groups[1].Value)];

  /// <summary>
  /// The first cells of the rows of the first table below a heading, header and separator left out; empty
  /// when the heading or its table is missing. The table ends at the first line that is not a row.
  /// </summary>
  public static List<string> TableRows(string markdown, string heading) {
    var lines = markdown.Replace("\r\n", "\n").Split('\n');
    var start = Array.FindIndex(lines, line => Regex.IsMatch(line, @"^#{1,6} +" + Regex.Escape(heading) + @"\s*$"));
    if (start < 0)
      return [];

    var rows = new List<string>();
    var index = Array.FindIndex(lines, start + 1, line => line.StartsWith('|') || line.StartsWith('#'));
    if (index < 0 || lines[index].StartsWith('#'))
      return rows;

    // The header and the separator under it.
    for (index += 2; index < lines.Length && lines[index].StartsWith('|'); ++index)
      rows.Add(lines[index].Split('|')[1].Trim());

    return rows;
  }

  /// <summary>Every expected row the rows lack, as <c>missing row X</c>, and every row given more than once, as <c>duplicate row X</c>.</summary>
  public static List<string> RowErrors(IReadOnlyList<string> rows, IEnumerable<string> expected) {
    var errors = expected.Where(row => !rows.Contains(row)).Select(row => "missing row " + row).ToList();
    errors.AddRange(rows.GroupBy(row => row).Where(group => group.Count() > 1).Select(group => "duplicate row " + group.Key));
    return errors;
  }

  /// <summary>The evidence classes of the verification chain, weakest first (<c>docs/quality/VERIFICATION.md</c>, #2239).</summary>
  public static IReadOnlyList<string> EvidenceClasses { get; } = ["tested", "bounded-checked", "proved"];

  /// <summary>
  /// The rows of the table of the section <c>## Verification chain</c>: each row's cells by the headings of
  /// the table. Empty when the section or its table is missing.
  /// </summary>
  public static List<Dictionary<string, string>> VerificationChainRows(string markdown) {
    var rows = new List<Dictionary<string, string>>();
    var section = Regex.Match(markdown, @"(?ms)^## Verification chain\s*$(.*?)(?=^## |\z)");
    if (!section.Success)
      return rows;

    string[]? headings = null;
    foreach (var line in section.Groups[1].Value.Split('\n').Select(line => line.TrimEnd('\r'))) {
      if (!line.StartsWith('|')) {
        if (headings is not null)
          break;
        continue;
      }

      var cells = line.Trim().Trim('|').Split('|').Select(cell => cell.Trim()).ToArray();
      if (headings is null)
        headings = cells;
      else if (!cells.All(cell => cell.Length > 0 && cell.All(character => character is '-' or ':')))
        rows.Add(headings.Zip(cells).ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.Ordinal));
    }

    return rows;
  }

  /// <summary>
  /// The problems of the verification chain: every row that names no check, or whose evidence class is not
  /// exactly one of <see cref="EvidenceClasses"/>, by the boundary it names.
  /// </summary>
  public static List<string> VerificationChainErrors(string markdown) {
    var errors = new List<string>();
    foreach (var row in VerificationChainRows(markdown)) {
      var boundary = row.GetValueOrDefault("Boundary", "");
      if (row.GetValueOrDefault("Check", "") is "" or "—" or "-")
        errors.Add($"row '{boundary}' names no check");
      if (!EvidenceClasses.Contains(row.GetValueOrDefault("Evidence class", "")))
        errors.Add($"row '{boundary}' names no evidence class");
    }

    return errors;
  }

  /// <summary>The six conditions of <c>docs/architecture/PARALLELIZATION.md</c> (#2246), each a section of its own.</summary>
  public static IReadOnlyList<string> ParallelizationConditions { get; } = ["Independence", "Exceptions", "Ordered effects", "Reductions", "Synchronization", "Placement"];

  /// <summary>The six decisions of <c>docs/architecture/TARGET-EXECUTION.md</c> (#2236), each a section of its own, in the order they are taken.</summary>
  public static IReadOnlyList<string> TargetExecutionDecisions { get; } = ["Integer representation", "Storage", "Invocation", "Exceptions", "Parallelism", "Memory access"];

  /// <summary>The six strategies of <c>docs/architecture/VECTORIZATION.md</c> (#2244), each a section of its own.</summary>
  public static IReadOnlyList<string> VectorizationStrategies { get; } = ["Native SIMD", "Vector<T>", "WebAssembly SIMD", "SWAR", "Retro", "Scalar"];

  /// <summary>The five legality conditions every strategy of <c>docs/architecture/VECTORIZATION.md</c> states, each a bold item of its section (#2244).</summary>
  public static IReadOnlyList<string> VectorizationConditions { get; } = ["Independence", "Exceptions", "Ordered effects", "Reductions", "Floating point"];

  /// <summary>
  /// The section headings (<c>## …</c>, one level only, unlike <see cref="Headings"/>) of a Markdown text, in order,
  /// as they read: a heading written as a code span (<c>## `Vector&lt;T&gt;`</c>, so that the angle brackets
  /// render) is its text without the backticks.
  /// </summary>
  public static List<string> SectionHeadings(string markdown)
    => [.. Regex.Matches(markdown, @"(?m)^## (.+?)\s*$").Select(match => HeadingText(match.Groups[1].Value))];

  /// <summary>The conditions of <paramref name="required"/> that a section does not state as a bold list item (<c>- **Condition:**</c>).</summary>
  public static List<string> MissingConditions(string section, IEnumerable<string> required)
    => [.. required.Where(condition => !Regex.IsMatch(section, $@"(?m)^- \*\*{Regex.Escape(condition)}:\*\*"))];

  private static string HeadingText(string heading) => heading.Length > 2 && heading[0] == '`' && heading[^1] == '`' ? heading[1..^1] : heading;

  /// <summary>The headings of <paramref name="required"/> that no section of a Markdown text has.</summary>
  public static List<string> MissingHeadings(string markdown, IEnumerable<string> required) {
    var headings = SectionHeadings(markdown);
    return [.. required.Where(heading => !headings.Contains(heading, StringComparer.Ordinal))];
  }

  /// <summary>The text of a section (<c>## heading</c>, or its heading as a code span) up to the next section, or empty when there is none.</summary>
  public static string Section(string markdown, string heading) {
    var match = Regex.Match(markdown, $@"(?ms)^## (?:{Regex.Escape(heading)}|`{Regex.Escape(heading)}`)\s*$(.*?)(?=^## |\z)");
    return match.Success ? match.Groups[1].Value : "";
  }

  /// <summary>The levels of the recovery-levels guide, as its headings begin.</summary>
  public static IReadOnlyList<string> RecoveryLevels { get; } = [.. Enumerable.Range(0, 6).Select(level => "Level " + level)];

  /// <summary>The headings of <paramref name="expected"/> that no second-level heading of a Markdown text is or begins with (followed by a space), in order.</summary>
  public static List<string> MissingLevelHeadings(string markdown, IEnumerable<string> expected) {
    var headings = Regex.Matches(markdown, @"(?m)^## (.+)$").Select(match => match.Groups[1].Value).ToList();
    return [.. expected.Where(heading => !headings.Any(found => found == heading || found.StartsWith(heading + " ", StringComparison.Ordinal)))];
  }

  private static string RepositoryRoot([CallerFilePath] string source = "")
    => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", ".."));

}
