using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Polypiler.Tooling.Ci;

/// <summary>The covered and the valid lines and branches of one or more coverage reports.</summary>
/// <param name="LinesCovered">The lines some test ran.</param>
/// <param name="LinesValid">The lines the collector instruments.</param>
/// <param name="BranchesCovered">The branches some test took.</param>
/// <param name="BranchesValid">The branches the collector instruments.</param>
public sealed record CoverageTotals(int LinesCovered, int LinesValid, int BranchesCovered, int BranchesValid) {

  /// <summary>Whether a covered count is at least a percentage of a valid one; nothing valid is fully covered.</summary>
  /// <param name="covered">The covered count.</param>
  /// <param name="valid">The valid count.</param>
  /// <param name="minimum">The percentage, 0 to 100.</param>
  /// <returns><see langword="true"/> when the rate reaches the minimum, exactly.</returns>
  public static bool Reaches(int covered, int valid, decimal minimum) => valid == 0 || covered * 100m >= minimum * valid;

  /// <summary>A rate in percent, cut (not rounded) to two places, so that a rate below a minimum never prints as the minimum.</summary>
  /// <param name="covered">The covered count.</param>
  /// <param name="valid">The valid count.</param>
  /// <returns>The rate, such as <c>95.00</c>.</returns>
  public static string Percent(int covered, int valid)
    => (valid == 0 ? 100m : Math.Floor(covered * 10000m / valid) / 100m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

}

/// <summary>
/// Merges the coverage reports of the shards of the coverage gate (#1779): coverlet's JSON reports, one
/// per shard, each of the whole build. A line counts as covered when a test of any shard ran it, and a
/// branch when a test of any shard took it, exactly as one run of every shard's tests counts them:
/// lines and branches are matched by module, file, class, method and, for a branch, its line, offsets,
/// path and ordinal. Cobertura cannot be merged that way, as it keeps a line's share of branches taken
/// and not which ones.
/// </summary>
public static class CoverageMerge {

  /// <summary>The file name coverlet gives its JSON report.</summary>
  public const string ReportName = "coverage.json";

  /// <summary>The coverlet JSON reports below a directory, in a stable order.</summary>
  /// <param name="directory">The directory searched, with every directory below it.</param>
  /// <returns>The paths of the reports.</returns>
  public static string[] Find(string directory)
    => Directory.Exists(directory) ? [.. Directory.EnumerateFiles(directory, ReportName, SearchOption.AllDirectories).Order(StringComparer.Ordinal)] : [];

  /// <summary>Merges reports read from text.</summary>
  /// <param name="reports">The reports: each a name for messages and its JSON text.</param>
  /// <returns>The totals of the merge.</returns>
  /// <exception cref="CiEnvironmentException">A report is no coverlet JSON report (<c>PLY0004</c>).</exception>
  public static CoverageTotals Merge(IEnumerable<(string Name, string Json)> reports) {
    ArgumentNullException.ThrowIfNull(reports);
    var lines = new Dictionary<string, bool>(StringComparer.Ordinal);
    var branches = new Dictionary<string, bool>(StringComparer.Ordinal);
    foreach (var (name, json) in reports)
      Add(name, json, lines, branches);

    return new(lines.Values.Count(hit => hit), lines.Count, branches.Values.Count(hit => hit), branches.Count);
  }

  private static void Add(string name, string json, Dictionary<string, bool> lines, Dictionary<string, bool> branches) {
    JsonDocument document;
    try {
      document = JsonDocument.Parse(json);
    } catch (JsonException) {
      throw Unusable(name, "not valid JSON");
    }

    using (document) {
      if (document.RootElement.ValueKind != JsonValueKind.Object)
        throw Unusable(name, "not a coverlet JSON report");

      // module -> file -> class -> method -> { Lines: { line: hits }, Branches: [ { Line, Offset, EndOffset, Path, Ordinal, Hits } ] }
      foreach (var module in document.RootElement.EnumerateObject())
        foreach (var file in Mapping(name, module.Value))
          foreach (var type in Mapping(name, file.Value))
            foreach (var method in Mapping(name, type.Value)) {
              var key = $"{module.Name}\0{file.Name}\0{type.Name}\0{method.Name}";
              if (method.Value.ValueKind != JsonValueKind.Object
                || !method.Value.TryGetProperty("Lines", out var methodLines) || methodLines.ValueKind != JsonValueKind.Object
                || !method.Value.TryGetProperty("Branches", out var methodBranches) || methodBranches.ValueKind != JsonValueKind.Array)
                throw Unusable(name, "not a coverlet JSON report");

              foreach (var line in methodLines.EnumerateObject())
                Count(lines, $"{key}\0{line.Name}", Hits(name, line.Value));
              foreach (var branch in methodBranches.EnumerateArray()) {
                if (branch.ValueKind != JsonValueKind.Object || !branch.TryGetProperty("Hits", out var hits))
                  throw Unusable(name, "not a coverlet JSON report");

                var place = string.Join('\0', new[] { "Line", "Offset", "EndOffset", "Path", "Ordinal" }.Select(property => branch.TryGetProperty(property, out var value) ? value.GetRawText() : ""));
                Count(branches, $"{key}\0{place}", Hits(name, hits));
              }
            }
    }
  }

  private static JsonElement.ObjectEnumerator Mapping(string name, JsonElement element)
    => element.ValueKind == JsonValueKind.Object ? element.EnumerateObject() : throw Unusable(name, "not a coverlet JSON report");

  private static bool Hits(string name, JsonElement element)
    => element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var hits) ? hits > 0 : throw Unusable(name, "not a coverlet JSON report");

  private static void Count(Dictionary<string, bool> places, string key, bool hit)
    => places[key] = hit || places.GetValueOrDefault(key);

  private static CiEnvironmentException Unusable(string name, string reason) => new(CiDiagnostics.Unreadable(name, reason));

}
