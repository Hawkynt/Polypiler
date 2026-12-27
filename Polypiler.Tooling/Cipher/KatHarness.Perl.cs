using System.Collections.Generic;
using System.IO;

namespace Polypiler.Tooling.Cipher;

public sealed partial class KatHarness {

  /// <summary>
  /// Writes the driver and the vectors beside the translation to Perl (<see cref="KatPerl"/>), runs the
  /// driver on the pinned perl and reads which vectors passed. A translation that does not load names
  /// perl's error; after a timeout the vectors done before it keep their outcome.
  /// </summary>
  private KatTargetResult RunPerl(string folder, KatTarget target, IReadOnlyList<(KatAlgorithm Algorithm, KatVector Vector)> checkable) {
    var ids = KatPerl.Write(folder, checkable);
    var run = runner.Run([KatPerl.Executable, Path.Combine(folder, KatPerl.Driver)], TestTimeout);
    var results = Path.Combine(folder, KatPerl.Results);
    var outcomes = KatPerl.ReadResults(File.Exists(results) ? File.ReadAllText(results) : "");
    if (outcomes.Count == 0)
      return new(target.Name, KatStage.BuildFailed, run.TimedOut ? "the tests timed out" : KatPerl.FirstError(run.StandardError + "\n" + run.StandardOutput), 0, []);

    var passed = 0;
    var failures = new List<string>();
    for (var index = 0; index < ids.Count; ++index) {
      if (!outcomes.TryGetValue(index, out var outcome))
        failures.Add($"{ids[index]}: {(run.TimedOut ? "did not run: the tests timed out" : "did not run")}");
      else if (outcome.Passed)
        ++passed;
      else
        failures.Add($"{ids[index]}: {outcome.Message}");
    }

    return new(target.Name, KatStage.Ran, null, passed, failures);
  }

}
