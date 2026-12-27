using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Polypiler.Tooling.Cipher;

public sealed partial class KatHarness {

  /// <summary>
  /// Writes the Rust test crate around the translation (<see cref="KatRustCrate"/>), runs
  /// <c>cargo test</c> on it offline, one vector at a time, and reads which vectors passed. A translation the tests cannot
  /// reach - no registry, no name of an algorithm, a file the reader does not take - is translated and
  /// not run; a test crate that does not build names the compiler's first error.
  /// </summary>
  private KatTargetResult RunRust(string folder, KatTarget target, IReadOnlyList<(KatAlgorithm Algorithm, KatVector Vector)> checkable) {
    IReadOnlyList<string> ids;
    try {
      ids = KatRustCrate.Write(folder, checkable);
    } catch (Exception exception) when (exception is KatRustException or IOException or FormatException or UnauthorizedAccessException) {
      return new(target.Name, KatStage.Translated, $"the tests cannot reach the translation: {exception.Message}", 0, []);
    }

    // A translation with module state of the process, as .NET's is, runs one vector after the other as node does: two at once
    // would share a scratch buffer, A2_BUF of kdf/argon2.js (#2811). Any other runs its vectors side by side, which the
    // arbitrary-precision vectors of hash/kangaroo.js need to finish in time.
    string[] serial = SharesState(Path.Combine(folder, KatRustCrate.Translation)) ? ["--", "--test-threads=1"] : [];
    var run = runner.Run(["cargo", "test", "--offline", "--no-fail-fast", "--manifest-path", Path.Combine(folder, "Cargo.toml"), "--test", "kat", .. serial], TestTimeout);
    var outcomes = KatRustCrate.ReadTests(run.StandardOutput);
    if (outcomes.Count == 0)
      return new(target.Name, KatStage.BuildFailed, run.TimedOut ? "the build and the tests timed out" : KatRustCrate.FirstError(run.StandardError + "\n" + run.StandardOutput), 0, []);

    var passed = 0;
    var failures = new List<string>();
    foreach (var (id, index) in ids.Select((id, index) => (id, index))) {
      if (!outcomes.TryGetValue(KatRustCrate.TestName(index), out var outcome))
        failures.Add($"{id}: did not run");
      else if (outcome.Passed)
        ++passed;
      else
        failures.Add($"{id}: {outcome.Message}");
    }

    var result = new KatTargetResult(target.Name, KatStage.Ran, null, passed, failures);
    return result.AllPassed ? result with { Lint = this.LintRust(folder) } : result;
  }

  /// <summary>
  /// Runs <c>cargo clippy -- -D warnings</c> and <c>cargo fmt --check</c> on the translated crate of a test crate whose
  /// every vector passed, and names what they find (#2897).
  /// </summary>
  private string? LintRust(string folder) {
    var manifest = Path.Combine(folder, KatRustCrate.Translation, "Cargo.toml");
    var clippy = runner.Run(["cargo", "clippy", "--offline", "--quiet", "--message-format", "json", "--manifest-path", manifest,
      "--target-dir", Path.Combine(folder, "target"), "--", "-D", "warnings"], TestTimeout);
    var fmt = runner.Run(["cargo", "fmt", "--check", "--manifest-path", manifest], TestTimeout);
    return KatRustCrate.Lint(clippy, fmt);
  }

  /// <summary>
  /// Whether a translated crate holds module state every thread shares: a <c>static</c> of the crate behind a <c>Mutex</c>,
  /// an atomic or a <c>LazyLock</c>, which a vector writes. A table of constants is shared too, and nobody writes it.
  /// </summary>
  internal static bool SharesState(string crate)
    => Directory.EnumerateFiles(crate, "*.rs", SearchOption.AllDirectories)
      .Any(file => Regex.IsMatch(File.ReadAllText(file), @"^(pub )?static \w+: (Mutex|Atomic|LazyLock)", RegexOptions.Multiline));

}
