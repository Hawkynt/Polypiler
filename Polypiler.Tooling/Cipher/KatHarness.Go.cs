using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Polypiler.Tooling.Cipher;

public sealed partial class KatHarness {

  /// <summary>
  /// Writes the test file and the vectors into the translated package (<see cref="KatGo"/>), runs
  /// <c>go test</c> on it and reads which vectors passed. A package that does not compile names the
  /// compiler's first message; after a timeout or an error Go does not recover from, the vectors done
  /// before it keep their outcome.
  /// </summary>
  private KatTargetResult RunGo(string folder, KatTarget target, IReadOnlyList<(KatAlgorithm Algorithm, KatVector Vector)> checkable) {
    var package = Path.Combine(folder, KatGo.Sources);
    var ids = KatGo.Write(package, checkable);
    // Go ends a test that hangs itself, a minute before the harness kills it, and says where it hung.
    var limit = (TestTimeout - TimeSpan.FromMinutes(1)).TotalSeconds.ToString(CultureInfo.InvariantCulture) + "s";
    var run = runner.Run([KatGo.Executable, "test", "-C", package, "-count=1", "-vet=off", "-timeout=" + limit, "."], TestTimeout);
    var results = Path.Combine(package, KatGo.Results);
    var outcomes = KatGo.ReadResults(File.Exists(results) ? File.ReadAllText(results) : "");
    var output = run.StandardError + "\n" + run.StandardOutput;
    if (outcomes.Count == 0)
      return new(target.Name, KatStage.BuildFailed, run.TimedOut ? "the build and the tests timed out" : KatGo.FirstError(output), 0, []);

    var stopped = run.TimedOut ? ": the tests timed out" : KatGo.Stop(output) is { } stop ? $": {stop}" : "";
    var passed = 0;
    var failures = new List<string>();
    for (var index = 0; index < ids.Count; ++index) {
      if (!outcomes.TryGetValue(index, out var outcome))
        failures.Add($"{ids[index]}: did not run{stopped}");
      else if (outcome.Passed)
        ++passed;
      else
        failures.Add($"{ids[index]}: {outcome.Message}");
    }

    return new(target.Name, KatStage.Ran, null, passed, failures);
  }

}
