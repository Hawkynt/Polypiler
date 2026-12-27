using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Polypiler.Tooling.Cipher;

public sealed partial class KatHarness {

  /// <summary>
  /// Writes the driver and the vectors beside the translated jar (<see cref="KatJvm"/>), runs them on
  /// the JDK and reads which vectors passed. A class the JVM refuses, or one that throws while it is
  /// initialized, is named with the JVM's message; after a timeout the vectors done before it keep
  /// their outcome.
  /// </summary>
  private KatTargetResult RunJvm(string folder, KatTarget target, IReadOnlyList<(KatAlgorithm Algorithm, KatVector Vector)> checkable) {
    var ids = KatJvm.Write(folder, checkable);
    var sources = Path.Combine(folder, KatJvm.Sources);
    var jar = Directory.Exists(sources) ? Directory.EnumerateFiles(sources, "*.jar").Order(StringComparer.Ordinal).FirstOrDefault() : null;
    if (jar is null)
      return new(target.Name, KatStage.BuildFailed, "the translation wrote no jar", 0, []);

    var results = Path.Combine(folder, KatJvm.Results);
    var java = KatJvm.Executable(Environment.GetEnvironmentVariable(KatJvm.HomeVariable));
    var run = runner.Run([java, Path.Combine(folder, KatJvm.Driver), jar, Path.Combine(folder, KatJvm.Vectors), results], TestTimeout);
    var outcomes = KatJvm.ReadResults(File.Exists(results) ? File.ReadAllText(results) : "");
    if (outcomes.Count == 0)
      return new(target.Name, KatStage.BuildFailed, run.TimedOut ? "the build and the tests timed out" : KatJvm.FirstError(run.StandardError + "\n" + run.StandardOutput), 0, []);

    var stopped = run.TimedOut ? ": the tests timed out" : "";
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
