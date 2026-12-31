using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;

namespace Polypiler.Tooling.Toolchains;

/// <summary>What a process printed and how it ended.</summary>
/// <param name="ExitCode">The exit code; -1 when the process timed out.</param>
/// <param name="StandardOutput">Everything written to standard output.</param>
/// <param name="StandardError">Everything written to standard error.</param>
/// <param name="TimedOut">Whether the process was killed because it outlived its time.</param>
/// <param name="Limit">Which limit killed it; <see cref="ProcessLimit.None"/> when it ended by itself.</param>
public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError, bool TimedOut, ProcessLimit Limit = ProcessLimit.None);

/// <summary>The limit a process was killed at (#3786).</summary>
public enum ProcessLimit {

  /// <summary>It ended by itself.</summary>
  None,

  /// <summary>It used up its processor time, user plus system.</summary>
  Cpu,

  /// <summary>It outlived its wall-clock time.</summary>
  Wall

}

/// <summary>Starts a process and waits for it; the seam the probe tests replace.</summary>
public interface IProcessRunner {

  /// <summary>Runs a command line to its end or until it times out.</summary>
  /// <param name="argv">The executable, then its arguments, passed as they are.</param>
  /// <param name="timeout">How long the process may run before it and its children are killed.</param>
  /// <exception cref="System.ComponentModel.Win32Exception">The executable cannot be started.</exception>
  ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout);

  /// <summary>
  /// Runs a command line to its end, until it has used <paramref name="cpuBudget"/> of processor time, or until
  /// <paramref name="wallCeiling"/> has passed, the guard against a child that hangs without computing (#3786). A runner
  /// that cannot read the processor time - a stand-in of the tests - runs it to the wall ceiling alone.
  /// </summary>
  /// <param name="argv">The executable, then its arguments, passed as they are.</param>
  /// <param name="cpuBudget">The processor time of the process, user plus system, after which it and its children are killed.</param>
  /// <param name="wallCeiling">The wall-clock time after which it and its children are killed.</param>
  /// <exception cref="System.ComponentModel.Win32Exception">The executable cannot be started.</exception>
  ProcessResult Run(IReadOnlyList<string> argv, TimeSpan cpuBudget, TimeSpan wallCeiling) => this.Run(argv, wallCeiling);

}

/// <summary>Runs real processes, with nothing on standard input and both outputs captured.</summary>
public sealed class ProcessRunner : IProcessRunner {

  /// <summary>How often the processor time of a process under a budget is read.</summary>
  public static readonly TimeSpan Sampling = TimeSpan.FromMilliseconds(250);

  /// <inheritdoc />
  public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) => Run(argv, null, timeout);

  /// <inheritdoc />
  public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan cpuBudget, TimeSpan wallCeiling) => Run(argv, (TimeSpan?)cpuBudget, wallCeiling);

  private static ProcessResult Run(IReadOnlyList<string> argv, TimeSpan? cpuBudget, TimeSpan wallCeiling) {
    var info = new ProcessStartInfo(argv[0]) {
      RedirectStandardInput = true,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
      CreateNoWindow = true
    };
    for (var index = 1; index < argv.Count; ++index)
      info.ArgumentList.Add(argv[index]);

    using var process = Process.Start(info)!;
    process.StandardInput.Close();
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    if (Watch(process, cpuBudget, wallCeiling) is var limit and not ProcessLimit.None) {
      process.Kill(true);
      process.WaitForExit();
      return new(-1, "", "", true, limit);
    }

    process.WaitForExit();
    return new(process.ExitCode, output.Result, error.Result, false);
  }

  /// <summary>Waits for the process; the limit it passed first, or <see cref="ProcessLimit.None"/> when it ended.</summary>
  private static ProcessLimit Watch(Process process, TimeSpan? cpuBudget, TimeSpan wallCeiling) {
    if (cpuBudget is not { } budget)
      return process.WaitForExit(wallCeiling) ? ProcessLimit.None : ProcessLimit.Wall;

    var clock = Stopwatch.StartNew();
    return Watch(process.WaitForExit, () => Used(process), () => clock.Elapsed, budget, wallCeiling);
  }

  /// <summary>
  /// The loop of a budget: waits a sampling interval at a time, at most to the wall ceiling, and reads the processor time
  /// between the waits; a reading of <see langword="null"/> - the process ended after the wait - waits again.
  /// </summary>
  /// <param name="wait">Waits up to the time given; whether the process ended.</param>
  /// <param name="used">The processor time used so far, or <see langword="null"/> once the process has ended.</param>
  /// <param name="elapsed">The wall-clock time since the start.</param>
  /// <param name="budget">The processor time allowed.</param>
  /// <param name="ceiling">The wall-clock time allowed.</param>
  /// <returns>The limit passed first, or <see cref="ProcessLimit.None"/> when the process ended.</returns>
  public static ProcessLimit Watch(Func<TimeSpan, bool> wait, Func<TimeSpan?> used, Func<TimeSpan> elapsed, TimeSpan budget, TimeSpan ceiling) {
    ArgumentNullException.ThrowIfNull(wait);
    ArgumentNullException.ThrowIfNull(used);
    ArgumentNullException.ThrowIfNull(elapsed);
    while (true) {
      var left = ceiling - elapsed();
      if (left <= TimeSpan.Zero)
        return ProcessLimit.Wall;
      if (wait(left < Sampling ? left : Sampling))
        return ProcessLimit.None;
      if (used() >= budget)
        return ProcessLimit.Cpu;
    }
  }

  /// <summary>The processor time a process used, user plus system; <see langword="null"/> once it has ended between the wait and the read.</summary>
  /// <param name="process">The process.</param>
  /// <returns>The processor time, or <see langword="null"/>.</returns>
  public static TimeSpan? Used(Process process) {
    ArgumentNullException.ThrowIfNull(process);
    return Reading(() => process.TotalProcessorTime, () => process.WaitForExit(Sampling));
  }

  /// <summary>
  /// A reading of the processor time that may meet the end of the process: Linux answers it with a
  /// <see cref="Win32Exception"/>, no such process, where .NET has not noted the end yet (#4224).
  /// </summary>
  /// <param name="read">Reads the processor time.</param>
  /// <param name="ended">Whether the process has ended, asked where the system refused the reading.</param>
  /// <returns>The processor time, or <see langword="null"/> once the process has ended.</returns>
  /// <exception cref="Win32Exception">The system refuses the time of a process that still runs.</exception>
  public static TimeSpan? Reading(Func<TimeSpan> read, Func<bool> ended) {
    ArgumentNullException.ThrowIfNull(read);
    ArgumentNullException.ThrowIfNull(ended);
    try {
      return read();
    } catch (InvalidOperationException) {
      return null;
    } catch (Win32Exception) when (ended()) {
      return null;
    }
  }

}
