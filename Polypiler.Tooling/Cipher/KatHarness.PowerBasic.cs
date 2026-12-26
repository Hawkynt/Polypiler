using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Tooling.Cipher;

public sealed partial class KatHarness {

  /// <summary>
  /// Runs the plans of the PowerBASIC runner: PB-Compiler and DOSBox-X as <c>tooling/toolchains.lock</c> pins
  /// them. <see langword="null"/> leaves the target <c>powerbasic</c> translated but not run.
  /// </summary>
  public Func<ICrossLanguageRunner>? Emulation { get; init; }

  /// <summary>How long one emulator run of every vector of a file may take.</summary>
  public static readonly TimeSpan EmulationTimeout = TimeSpan.FromMinutes(10);

  private static readonly CallSignature _noArguments = new([], null);

  /// <summary>
  /// Builds the translation of the driver (<see cref="KatPowerBasic"/>) with a main part that runs every
  /// vector, with <c>pbc</c>, runs it once in DOSBox-X and reads which vectors passed. A program that does
  /// not build names <c>pbc</c>'s first error; one that prints no outcome names its first line.
  /// </summary>
  private KatTargetResult RunPowerBasic(string folder, KatTarget target, IReadOnlyList<(KatAlgorithm Algorithm, KatVector Vector)> checkable) {
    if (this.Emulation is not { } emulation)
      return new(target.Name, KatStage.Translated, "no emulator to run the program in", 0, []);

    var sources = Path.Combine(folder, "src");
    var files = Directory.Exists(sources) ? Directory.EnumerateFiles(sources, "*.BAS").Order(StringComparer.Ordinal).Select(File.ReadAllText).ToList() : [];
    if (KatPowerBasic.Source(files) is not { } source)
      return new(target.Name, KatStage.BuildFailed, $"the translation declares no SUB {KatPowerBasic.Export}", 0, []);

    var limits = new RunLimits(EmulationTimeout, RunLimits.Default.MemoryBytes, RunLimits.Default.OutputBytes, RunLimits.Default.Processes);
    // A translation with its framework outgrows the one 64 KiB segment PB-Compiler builds without its optimizer (PB-Compiler#891).
    var runner = new PowerBasicRunner(emulation(), Path.Combine(folder, "build"), limits, limits) { Optimize = true };
    var input = new RunnerInput(new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [KatPowerBasic.Program] = Encoding.Latin1.GetBytes(source) }, KatPowerBasic.Export, _noArguments, target.Profile ?? "powerbasic", TrustLevel.Trusted);
    var compiled = runner.Compile(input);
    if (compiled.Outcome != RunOutcome.Completed)
      return new(target.Name, KatStage.BuildFailed, (compiled.Diagnostics.FirstOrDefault(diagnostic => diagnostic.Code == PowerBasicRunnerDiagnostics.Rejected.Code) ?? compiled.Diagnostics.FirstOrDefault())?.Message ?? compiled.Outcome.ToString(), 0, []);

    var run = runner.Execute(compiled, []);
    var output = Encoding.Latin1.GetString(run.Stdout.Span);
    var outcomes = KatPowerBasic.ReadResults(output);
    // What the program printed besides its outcomes: the run-time error that ended it.
    var ended = run.Outcome != RunOutcome.Completed ? $"the program ended with {run.Outcome}"
      : KatPowerBasic.Other(output) is { } line ? line
      : "the program ended";
    if (outcomes.Count == 0)
      return new(target.Name, KatStage.BuildFailed, "no outcome: " + ended, 0, []);

    var passed = 0;
    var failures = new List<string>();
    for (var index = 0; index < checkable.Count; ++index) {
      var (algorithm, vector) = checkable[index];
      var id = $"{algorithm.Name} #{algorithm.Vectors.ToList().IndexOf(vector) + 1}";
      if (!outcomes.TryGetValue(index, out var outcome))
        failures.Add($"{id}: did not run: {ended}");
      else if (outcome.Passed)
        ++passed;
      else
        failures.Add($"{id}: {outcome.Message}");
    }

    return new(target.Name, KatStage.Ran, null, passed, failures);
  }

}
