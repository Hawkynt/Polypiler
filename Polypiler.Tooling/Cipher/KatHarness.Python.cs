using System.Collections.Generic;
using System.IO;

namespace Polypiler.Tooling.Cipher;

public sealed partial class KatHarness {

  /// <summary>
  /// Writes the driver and the vectors beside the translation to Python (<see cref="KatPython"/>), runs
  /// the driver on the pinned CPython and reads which vectors passed (#2433). A translation that does not
  /// load names Python's error; after a timeout the vectors done before it keep their outcome.
  /// </summary>
  private KatTargetResult RunPython(string folder, KatTarget target, IReadOnlyList<(KatAlgorithm Algorithm, KatVector Vector)> checkable) {
    var ids = KatPython.Write(folder, checkable);
    var run = runner.Run([KatPython.Executable, "-I", "-X", "utf8", "-B", Path.Combine(folder, KatPython.Driver)], TestTimeout);
    var results = Path.Combine(folder, KatPython.Results);
    var outcomes = KatPython.ReadResults(File.Exists(results) ? File.ReadAllText(results) : "");
    if (outcomes.Count == 0)
      return new(target.Name, KatStage.BuildFailed, run.TimedOut ? "the tests timed out" : KatPython.FirstError(run.StandardError + "\n" + run.StandardOutput), 0, []);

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
