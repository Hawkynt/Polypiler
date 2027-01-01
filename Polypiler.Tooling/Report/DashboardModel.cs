using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Polypiler.Core.Verification.Capabilities;
using Polypiler.Core.Verification.Manifests;

namespace Polypiler.Tooling.Report;

/// <summary>One cell of the dashboard: a pair on one CI leg.</summary>
/// <param name="State">The pair state the leg's gate records prove - of a corpus run the highest its entries reached -, or <see cref="StatePalette.NotRun"/> when the leg has no record of the pair.</param>
/// <param name="Fixtures">The fixtures of the leg's record of the pair; 0 when it did not run the pair.</param>
/// <param name="RunUrl">The leg's workflow run.</param>
/// <param name="Toolchains">The toolchains the manifests among the pair's evidence name, with their versions, sorted by key.</param>
public sealed record DashboardCell(string State, int Fixtures, string RunUrl, IReadOnlyList<KeyValuePair<string, string>> Toolchains) {

  /// <summary>How the entries fared where the record is of a corpus run (#4575); <see langword="null"/> otherwise.</summary>
  public CapabilityCorpus? Corpus { get; init; }

}

/// <summary>One row of the dashboard: a pair of a source and a target profile with its cell per leg.</summary>
/// <param name="From">The source language.</param>
/// <param name="To">The target language.</param>
/// <param name="SourceProfile">The source profile.</param>
/// <param name="TargetProfile">The target profile.</param>
/// <param name="Summary">The lowest state among the legs that ran the pair; <c>planned</c> when none did.</param>
/// <param name="Cells">The cell of every leg, in the order of the legs.</param>
public sealed record DashboardPair(string From, string To, string SourceProfile, string TargetProfile, string Summary, IReadOnlyList<KeyValuePair<string, DashboardCell>> Cells);

/// <summary>
/// The compatibility dashboard of one commit (#637): the CI legs that ran it and every pair, declared or
/// recorded, with its state per leg and its summary. <see cref="ToJson"/> writes <c>dashboard.json</c>
/// (<c>spec/schemas/dashboard.schema.json</c>): canonical order, two-space indent, LF, no wall-clock time
/// — the only times are the legs' own <c>finishedAt</c>.
/// </summary>
/// <param name="Commit">The commit every leg ran.</param>
/// <param name="Legs">The legs, sorted by name.</param>
/// <param name="Pairs">The pairs, sorted by source language, target language, source profile and target profile.</param>
public sealed record DashboardModel(string Commit, IReadOnlyList<RunDescription> Legs, IReadOnlyList<DashboardPair> Pairs) {

  /// <summary>The version <c>dashboard.json</c> carries.</summary>
  public const int SchemaVersion = 1;

  /// <summary>The name of the JSON file.</summary>
  public const string JsonFile = "dashboard.json";

  /// <summary>The text of <c>dashboard.json</c>, ending in a line break.</summary>
  /// <returns>The text.</returns>
  public string ToJson() {
    var root = new JsonObject {
      ["schemaVersion"] = SchemaVersion,
      ["commit"] = this.Commit,
      ["generatedFrom"] = new JsonArray([.. this.Legs.Select(leg => (JsonNode)new JsonObject {
        ["leg"] = leg.Leg,
        ["runId"] = leg.RunId,
        ["runUrl"] = leg.RunUrl,
        ["finishedAt"] = leg.FinishedAt,
        ["toolchains"] = Map(leg.Toolchains)
      })]),
      ["pairs"] = new JsonArray([.. this.Pairs.Select(pair => (JsonNode)new JsonObject {
        ["from"] = pair.From,
        ["to"] = pair.To,
        ["sourceProfile"] = pair.SourceProfile,
        ["targetProfile"] = pair.TargetProfile,
        ["summary"] = pair.Summary,
        ["cells"] = new JsonObject(pair.Cells.Select(cell => KeyValuePair.Create(cell.Key, (JsonNode?)Json(cell.Value))))
      })])
    };
    return CanonicalJson.Serialize(root) + "\n";
  }

  private static JsonObject Json(DashboardCell cell) {
    var json = new JsonObject {
      ["state"] = cell.State,
      ["fixtures"] = cell.Fixtures,
      ["runUrl"] = cell.RunUrl
    };
    if (cell.Corpus is { } corpus)
      json["corpus"] = new JsonObject {
        ["entries"] = corpus.Entries,
        ["passed"] = corpus.Passed,
        ["refused"] = corpus.Refused
      };
    return json;
  }

  private static JsonObject Map(IEnumerable<KeyValuePair<string, string>> entries)
    => new(entries.Select(entry => KeyValuePair.Create(entry.Key, (JsonNode?)entry.Value)));

}
