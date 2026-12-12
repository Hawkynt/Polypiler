using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Polypiler.Core.Verification.Capabilities;
using Polypiler.Core.Verification.Gates;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Tooling.Report;

/// <summary>
/// The capability reports of <c>tests/fixtures/infra/capmatrix/</c> (#182), built here as the report of
/// #49 holds them and written with its writer; <c>CapabilityMatrixFixtureTests</c> holds the committed
/// files to these builders. Every language has one profile, which is its source and its target profile:
/// csharp/net10, javascript/es2022, kotlin/jvm17 and perl/5.36.
/// </summary>
internal static class CapabilityMatrixFixtures {

  /// <summary>The fixture directory, relative to the repository.</summary>
  public const string Folder = "tests/fixtures/infra/capmatrix";

  /// <summary>The commit every fixture names.</summary>
  public const string Commit = "1234567890abcdef1234567890abcdef12345678";

  /// <summary>The four languages with their one profile.</summary>
  public static readonly (string Language, string Profile)[] FourLanguages = [("csharp", "net10"), ("javascript", "es2022"), ("kotlin", "jvm17"), ("perl", "5.36")];

  /// <summary>The names of the fixtures.</summary>
  public static readonly string[] Names = ["four-languages", "two-profiles", "all-planned", "one-language", "unbacked"];

  /// <summary>A profile pair: planned without evidence, any other state with one fixture and the gate record its key names.</summary>
  public static CapabilityPair Pair(string from, string sourceProfile, string to, string targetProfile, GateState state)
    => state == GateState.Planned
      ? new(from, sourceProfile, to, targetProfile, state, 0, null, [])
      : new(from, sourceProfile, to, targetProfile, state, 1, "artifacts/gates/" + new PairKey(from, to, sourceProfile, targetProfile).FileName, []);

  /// <summary>Every source profile with every target profile, at the state a function gives each.</summary>
  public static List<CapabilityPair> Cross(IEnumerable<(string Language, string Profile)> sources, IEnumerable<(string Language, string Profile)> targets, Func<string, string, string, string, GateState> state)
    => [.. sources.SelectMany(source => targets.Select(target => Pair(source.Language, source.Profile, target.Language, target.Profile, state(source.Language, source.Profile, target.Language, target.Profile))))];

  /// <summary>A report of pairs, counting one gate record per pair with evidence.</summary>
  public static CapabilityReport Report(IEnumerable<CapabilityPair> pairs) {
    var list = pairs.ToList();
    return new(Commit, list.Count(pair => pair.Evidence is not null), list);
  }

  /// <summary>
  /// The report of a fixture: <c>four-languages</c> has csharp/net10 to javascript/es2022 at verified and
  /// javascript/es2022 to csharp/net10 at compiled; <c>two-profiles</c> adds the target javascript/es5,
  /// csharp/net10 to it at emitted; <c>all-planned</c> has no evidence; <c>one-language</c> is csharp
  /// alone; <c>unbacked</c> is <c>four-languages</c> with kotlin to perl claimed at verified without
  /// evidence.
  /// </summary>
  public static CapabilityReport Build(string name) => name switch {
    "four-languages" => Report(Cross(FourLanguages, FourLanguages, FourState)),
    "two-profiles" => Report(Cross(FourLanguages, [.. FourLanguages, ("javascript", "es5")], (from, sourceProfile, to, targetProfile) => targetProfile == "es5" && from == "csharp" ? GateState.Emitted : FourState(from, sourceProfile, to, targetProfile))),
    "all-planned" => Report(Cross(FourLanguages, FourLanguages, (_, _, _, _) => GateState.Planned)),
    "one-language" => Report(Cross(FourLanguages[..1], FourLanguages[..1], (_, _, _, _) => GateState.Planned)),
    "unbacked" => Report(Cross(FourLanguages, FourLanguages, FourState).Select(pair => pair.From == "kotlin" && pair.To == "perl" ? pair with { State = GateState.Verified } : pair)),
    _ => throw new ArgumentOutOfRangeException(nameof(name), name, "no capability matrix fixture")
  };

  /// <summary>The text the report writer of #49 gives a report.</summary>
  public static string Json(CapabilityReport report) {
    using var writer = new StringWriter { NewLine = "\n" };
    report.WriteJson(writer);
    return writer.ToString();
  }

  /// <summary>The committed file of a fixture.</summary>
  public static string PathOf(string name) => Path.Combine(PrototypeFixture.RepositoryRoot, Folder, name + ".capabilities.json");

  private static GateState FourState(string from, string sourceProfile, string to, string targetProfile) => (from, to) switch {
    ("csharp", "javascript") => GateState.Verified,
    ("javascript", "csharp") => GateState.Compiled,
    _ => GateState.Planned
  };

}
