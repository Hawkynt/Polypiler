using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Polypiler.Core.Verification.Runners;

/// <summary>
/// Reads what minitest prints (#733): its summary line <c>&lt;r&gt; runs, &lt;a&gt; assertions,
/// &lt;f&gt; failures, &lt;e&gt; errors, &lt;s&gt; skips</c> and its numbered <c>Failure:</c>,
/// <c>Error:</c> and <c>Skipped:</c> blocks. Passed is runs minus failures, errors and skips; a skip
/// counts as failed, by <c>Class#test_name</c> with the block's text as its message.
/// </summary>
public static partial class MinitestReportParser {

  /// <summary>The report of a minitest run.</summary>
  /// <param name="output">Standard output of the run.</param>
  /// <returns>The report, or <see langword="null"/> when the output holds no summary line.</returns>
  public static TestReport? Parse(string output) {
    ArgumentNullException.ThrowIfNull(output);
    var text = output.ReplaceLineEndings("\n");
    var summaries = Summary().Matches(text);
    if (summaries.Count == 0)
      return null;

    var summary = summaries[^1];
    int Count(string name) => int.Parse(summary.Groups[name].Value, CultureInfo.InvariantCulture);
    var (runs, failures, errors, skips) = (Count("runs"), Count("failures"), Count("errors"), Count("skips"));
    var failed = Block().Matches(text).Select(match => new TestFailure(match.Groups["test"].Value, match.Groups["body"].Value.Trim())).ToList();
    var unnamed = failures + errors + skips - failed.Count;
    for (var index = 0; index < unnamed; ++index)
      failed.Add(new($"test {failed.Count + 1}", "minitest named no test for this failure"));

    return new(runs, runs - failures - errors - skips, failures + errors + skips, skips, failed);
  }

  [GeneratedRegex(@"^(?<runs>\d+) runs, (?<assertions>\d+) assertions, (?<failures>\d+) failures, (?<errors>\d+) errors, (?<skips>\d+) skips$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
  private static partial Regex Summary();

  [GeneratedRegex(@"^\s*\d+\) (?:Failure|Error|Skipped):\n(?<test>[A-Za-z_][\w:]*#\S+?)(?: \[[^\]\n]*\])?:\n(?<body>(?:(?!\s*\d+\) (?:Failure|Error|Skipped):\n|\d+ runs, ).*\n?)*)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
  private static partial Regex Block();

}
