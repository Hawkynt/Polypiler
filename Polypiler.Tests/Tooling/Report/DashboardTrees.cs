using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Polypiler.Core.Verification.Gates;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Tooling.Report;

/// <summary>
/// The run trees of <c>tests/fixtures/infra/dashboard/</c> (#637), written in the test set-up: one
/// folder per CI leg with <c>run.json</c>, a copy of the gate fixtures' evidence and <c>gates/</c>,
/// whose records the real <see cref="GateRecorder"/> writes. Beside them the committed capability report
/// <c>capabilities.json</c> of the fixture folder, which declares javascript/node-es2022 to csharp/net9
/// and kotlin/jvm17 to perl/5.36.
/// </summary>
internal static class DashboardTrees {

  /// <summary>The fixture directory, relative to the repository.</summary>
  public const string Folder = "tests/fixtures/infra/dashboard";

  /// <summary>The commit the trees ran.</summary>
  public const string Commit = "1111111111111111111111111111111111111111";

  /// <summary>Another commit.</summary>
  public const string OtherCommit = "2222222222222222222222222222222222222222";

  /// <summary>The run URL of a leg.</summary>
  public static string RunUrl(string leg) => $"https://github.com/Hawkynt/Polypiler/actions/runs/{RunId(leg)}";

  /// <summary>The run ID of a leg.</summary>
  public static string RunId(string leg) => leg == "linux-x64" ? "100" : "200";

  /// <summary>javascript/node-es2022 to csharp/net9.</summary>
  public static readonly PairKey JavaScriptToCSharp = new("javascript", "csharp", "node-es2022", "net9");

  /// <summary>powerbasic/pbdos35 to csharp/net9.</summary>
  public static readonly PairKey PowerBasicToCSharp = new("powerbasic", "csharp", "pbdos35", "net9");

  /// <summary>csharp/net9 to rust/edition2021.</summary>
  public static readonly PairKey CSharpToRust = new("csharp", "rust", "net9", "edition2021");

  /// <summary>The names of the trees.</summary>
  public static readonly string[] Names = ["all-verified", "mixed", "stale", "no-run-json", "tampered", "empty"];

  /// <summary>The committed capability report of the fixture folder.</summary>
  public static string Capabilities => Path.Combine(PrototypeFixture.RepositoryRoot, Folder, "capabilities.json");

  /// <summary>The evidence of the gate fixtures, which every leg copies.</summary>
  public static string Evidence => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "verify", "gates", "evidence");

  /// <summary>
  /// Writes a tree below a directory: <c>all-verified</c> (javascript to csharp verified on both legs),
  /// <c>mixed</c> (powerbasic to csharp verified on linux-x64 and compiled on windows-x64, csharp to rust
  /// executed on linux-x64 only), <c>stale</c> (<c>all-verified</c> with windows-x64 at another commit),
  /// <c>no-run-json</c> (windows-x64 without its description), <c>tampered</c> (<c>all-verified</c> with
  /// the verified manifest of windows-x64 altered after its hash was recorded) and <c>empty</c> (one leg
  /// without records).
  /// </summary>
  /// <param name="directory">The directory the tree's folder is written into.</param>
  /// <param name="name">The tree.</param>
  /// <returns>The tree's folder.</returns>
  public static string Write(string directory, string name) {
    var tree = Path.Combine(directory, name);
    switch (name) {
      case "all-verified":
        Leg(tree, "linux-x64", Commit, (JavaScriptToCSharp, GateState.Verified));
        Leg(tree, "windows-x64", Commit, (JavaScriptToCSharp, GateState.Verified));
        break;
      case "mixed":
        Leg(tree, "linux-x64", Commit, (PowerBasicToCSharp, GateState.Verified), (CSharpToRust, GateState.Executed));
        Leg(tree, "windows-x64", Commit, (PowerBasicToCSharp, GateState.Compiled));
        break;
      case "stale":
        Leg(tree, "linux-x64", Commit, (JavaScriptToCSharp, GateState.Verified));
        Leg(tree, "windows-x64", OtherCommit, (JavaScriptToCSharp, GateState.Verified));
        break;
      case "no-run-json":
        Leg(tree, "linux-x64", Commit, (JavaScriptToCSharp, GateState.Verified));
        File.Delete(Path.Combine(Leg(tree, "windows-x64", Commit, (JavaScriptToCSharp, GateState.Verified)), "run.json"));
        break;
      case "tampered":
        Leg(tree, "linux-x64", Commit, (JavaScriptToCSharp, GateState.Verified));
        File.AppendAllText(Path.Combine(Leg(tree, "windows-x64", Commit, (JavaScriptToCSharp, GateState.Verified)), "evidence", "frontend.log"), "altered\n");
        break;
      case "empty":
        Leg(tree, "linux-x64", Commit);
        break;
      default:
        throw new ArgumentOutOfRangeException(nameof(name), name, "no dashboard run tree");
    }

    return tree;
  }

  /// <summary>Writes one leg: its description, the evidence and a record per pair up to a state.</summary>
  /// <returns>The leg's folder.</returns>
  public static string Leg(string tree, string leg, string commit, params (PairKey Pair, GateState State)[] records) {
    var folder = Path.Combine(tree, leg);
    Copy(Evidence, Path.Combine(folder, "evidence"));
    Directory.CreateDirectory(Path.Combine(folder, "gates"));
    var recorder = new GateRecorder(Path.Combine(folder, "gates"), commit);
    foreach (var (pair, last) in records)
      foreach (var state in GateStates.Evidenced.Where(state => state <= last && (!GateStates.IsOptional(state) || state == last || (last == GateState.Proved && state == GateState.Recognized))))
        recorder.Record(pair, "fixture", recorder.Evidence(state, Path.Combine(recorder.Root, EvidenceOf(state))));

    File.WriteAllText(Path.Combine(folder, "run.json"), Describe(leg, commit));
    return folder;
  }

  /// <summary>The text of a leg's <c>run.json</c>.</summary>
  public static string Describe(string leg, string commit) => $$"""
    {
      "schemaVersion": 1,
      "leg": "{{leg}}",
      "commit": "{{commit}}",
      "runId": "{{RunId(leg)}}",
      "runUrl": "{{RunUrl(leg)}}",
      "os": "{{(leg.StartsWith("linux", StringComparison.Ordinal) ? "Linux" : "Windows")}}",
      "finishedAt": "2026-12-01T02:00:00Z",
      "toolchains": {
        "dotnet-sdk": "10.0.404",
        "node": "24.11.1"
      }
    }

    """;

  /// <summary>Copies the evidence of the gate fixtures.</summary>
  public static void CopyEvidence(string target) => Copy(Evidence, target);

  /// <summary>The evidence file of a state, relative to the folder above the gate directory.</summary>
  public static string EvidenceOf(GateState state) => state switch {
    GateState.Parsed => "evidence/frontend.log",
    GateState.Lifted => "evidence/lifted.ir",
    GateState.Recognized => "evidence/opt-report.txt",
    GateState.Proved => "evidence/proof-report.txt",
    GateState.Legalized => "evidence/legal.ir",
    GateState.Emitted => "evidence/manifests/generated.json",
    GateState.Compiled => "evidence/manifests/built.json",
    GateState.Executed => "evidence/manifests/executed.json",
    GateState.Verified => "evidence/manifests/verified.json",
    _ => "evidence/bench.json"
  };

  private static void Copy(string source, string target) {
    Directory.CreateDirectory(target);
    foreach (var file in Directory.GetFiles(source))
      File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
    foreach (var folder in Directory.GetDirectories(source))
      Copy(folder, Path.Combine(target, Path.GetFileName(folder)));
  }

}
