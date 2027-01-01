using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Polypiler.Core.Verification.Runners;

/// <summary>Reads the TAP report <c>node --test --test-reporter=tap</c> prints, for the runners of JavaScript and TypeScript.</summary>
public static partial class TapParser {

  /// <summary>
  /// The counts and failures of the TAP report of <c>node --test</c>: the summary lines
  /// <c># tests</c>, <c># pass</c>, <c># fail</c>, <c># skipped</c> and <c># todo</c>, and the
  /// top-level <c>not ok</c> lines with the <c>error</c> of their YAML block.
  /// </summary>
  /// <param name="tap">The report.</param>
  /// <returns>The report, or <see langword="null"/> when the text has no <c># tests</c> count.</returns>
  public static TestReport? Read(string tap) {
    ArgumentNullException.ThrowIfNull(tap);
    var lines = tap.ReplaceLineEndings("\n").Split('\n');
    int? Count(string name) => lines.Select(line => SummaryLine().Match(line)).FirstOrDefault(match => match.Success && match.Groups["name"].Value == name) is { } match
      ? int.Parse(match.Groups["count"].Value, CultureInfo.InvariantCulture) : null;
    if (Count("tests") is not { } total)
      return null;

    var failures = new List<TestFailure>();
    for (var index = 0; index < lines.Length; ++index) {
      var failed = FailedLine().Match(lines[index]);
      if (!failed.Success)
        continue;

      var message = "";
      for (var next = index + 1; next < lines.Length && (lines[next].StartsWith(' ') || lines[next].Length == 0); ++next) {
        var error = ErrorLine().Match(lines[next]);
        if (!error.Success)
          continue;

        var value = error.Groups["value"].Value.Trim();
        message = value is "|-" or "|" or ">-" or ">" ? (next + 1 < lines.Length && lines[next + 1].StartsWith(' ') ? lines[next + 1].Trim() : "") : value.Trim('\'', '"');
        break;
      }

      failures.Add(new(failed.Groups["name"].Value.Trim(), message));
    }

    return new(total, Count("pass") ?? 0, Count("fail") ?? 0, (Count("skipped") ?? 0) + (Count("todo") ?? 0), failures);
  }

  [GeneratedRegex(@"^# (?<name>tests|pass|fail|skipped|todo|cancelled) (?<count>\d+)$", RegexOptions.CultureInvariant)]
  private static partial Regex SummaryLine();

  [GeneratedRegex(@"^not ok \d+ - (?<name>.*?)(?: # .*)?$", RegexOptions.CultureInvariant)]
  private static partial Regex FailedLine();

  [GeneratedRegex(@"^\s+error: (?<value>.*)$", RegexOptions.CultureInvariant)]
  private static partial Regex ErrorLine();

}
