using System.Collections.Generic;
using System.IO;

namespace Polypiler.Tooling.Cipher;

public sealed partial class KatHarness {

  /// <summary>
  /// Writes the driver and the vectors beside the translation (<see cref="KatCpp"/>), builds them with
  /// g++, runs the program and reads which vectors passed. A translation that does not compile names the
  /// compiler's first message, one that ends before its first test what ended it; after a timeout or a
  /// signal, the vectors done before it keep their outcome.
  /// </summary>
  private KatTargetResult RunCpp(string folder, KatTarget target, IReadOnlyList<(KatAlgorithm Algorithm, KatVector Vector)> checkable) {
    var ids = KatCpp.Write(folder, checkable);
    var build = runner.Run(KatCpp.Build(folder), TestTimeout);
    if (build.TimedOut || build.ExitCode != 0)
      return new(target.Name, KatStage.BuildFailed, build.TimedOut ? "the build timed out" : KatCpp.FirstError(build.StandardError + "\n" + build.StandardOutput), 0, []);

    var results = Path.Combine(folder, KatCpp.Results);
    var run = runner.Run([Path.Combine(folder, KatCpp.Program), Path.Combine(folder, KatCpp.Vectors), results], TestTimeout);
    var stop = run.TimedOut ? "the tests timed out" : KatCpp.Stop(run.ExitCode, run.StandardError);
    // The driver makes the file before its first test: without it the translation did not load.
    if (!File.Exists(results))
      return new(target.Name, KatStage.BuildFailed, stop ?? "the tests wrote no result", 0, []);

    var outcomes = KatCpp.ReadResults(File.ReadAllText(results));
    var passed = 0;
    var failures = new List<string>();
    for (var index = 0; index < ids.Count; ++index) {
      if (!outcomes.TryGetValue(index, out var outcome))
        failures.Add($"{ids[index]}: did not run{(stop is null ? "" : $": {stop}")}");
      else if (outcome.Passed)
        ++passed;
      else
        failures.Add($"{ids[index]}: {outcome.Message}");
    }

    return new(target.Name, KatStage.Ran, null, passed, failures);
  }

}
