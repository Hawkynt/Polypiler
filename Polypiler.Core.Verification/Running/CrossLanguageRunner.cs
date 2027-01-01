using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Polypiler.Core.Verification.Running;

/// <summary>Builds and executes a plan: the one way generated or foreign code is compiled and run (PRD §7.2).</summary>
public interface ICrossLanguageRunner {

  /// <summary>Runs a plan to its end.</summary>
  /// <param name="plan">The plan.</param>
  /// <param name="cancellationToken">Ends the run; its processes are killed and its directory removed before the exception is thrown.</param>
  /// <returns>How the run ended and what it produced.</returns>
  /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
  Task<RunResult> RunAsync(RunPlan plan, CancellationToken cancellationToken = default);

}

/// <summary>
/// The runner: refuses an untrusted plan on a host that cannot isolate it, resolves every toolchain
/// before anything starts, writes the files into a fresh directory, runs the build steps in order and
/// the execute step after them, each in the sandbox under the plan's limits, hands back the files the
/// plan collects, and removes the directory again however the run ends.
/// </summary>
/// <param name="sandbox">The sandbox every step runs in.</param>
/// <param name="toolchains">Finds the executables of the toolchains the steps name.</param>
public sealed class CrossLanguageRunner(ISandbox sandbox, IToolchainResolver toolchains) : ICrossLanguageRunner {

  /// <inheritdoc />
  public async Task<RunResult> RunAsync(RunPlan plan, CancellationToken cancellationToken = default) {
    ArgumentNullException.ThrowIfNull(plan);
    cancellationToken.ThrowIfCancellationRequested();
    if (plan.Trust == TrustLevel.Untrusted && sandbox.Isolation == IsolationLevel.Limited)
      return this.Refused([Diagnostic.Create(RunnerDiagnostics.IsolationUnavailable, null)]);

    var executables = new Dictionary<string, ToolchainResolution>(StringComparer.Ordinal);
    var problems = new List<Diagnostic>();
    foreach (var key in plan.Steps.Where(step => step.BuiltProgram is null).Select(step => step.Toolchain).Distinct(StringComparer.Ordinal)) {
      var resolution = toolchains.Resolve(key);
      if (resolution.Executable != null)
        executables[key] = resolution;
      else
        problems.Add(resolution.Problem!);
    }

    if (problems.Count > 0)
      return this.Refused(problems);

    var directory = RunDirectory.Create(plan.Files);
    foreach (var step in plan.Steps)
      if (step.BuiltProgram is { } program) {
        var path = Path.GetFullPath(Path.Combine(directory, program));
        MakeExecutable(path);
        executables[step.Toolchain] = ToolchainResolution.Found(path);
      }

    try {
      var buildTime = TimeSpan.Zero;
      foreach (var build in plan.Build) {
        var step = await StepLauncher.RunAsync(sandbox, executables[build.Toolchain], build, directory, plan.Limits, cancellationToken).ConfigureAwait(false);
        buildTime += step.WallTime;
        if (step.End != StepEnd.Exited)
          return this.Violated(step, plan, directory) with { BuildTime = buildTime };

        if (step.ExitCode != 0) {
          var failure = Diagnostic.Create(RunnerDiagnostics.BuildFailed, null, build, step.ExitCode) with { Cause = Cause(step) };
          return this.Result(RunOutcome.BuildFailed, -1, step with { Stdout = [], Stderr = [] }, [failure], plan, directory) with { BuildTime = buildTime };
        }
      }

      var run = await StepLauncher.RunAsync(sandbox, executables[plan.Execute.Toolchain], plan.Execute, directory, plan.Limits, cancellationToken).ConfigureAwait(false);
      var result = run.End == StepEnd.Exited ? this.Result(RunOutcome.Completed, run.ExitCode, run, [], plan, directory) : this.Violated(run, plan, directory);
      return result with { BuildTime = buildTime };
    } finally {
      RunDirectory.Delete(directory);
    }
  }

  /// <summary>
  /// Lets a program the plan's files carry be started: a build collected by an earlier run and staged
  /// again comes back as plain bytes. A program the build steps will write does not exist yet and is
  /// left to them.
  /// </summary>
  private static void MakeExecutable(string path) {
    if (!OperatingSystem.IsWindows() && File.Exists(path))
      File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute);
  }

  /// <summary>The files of <see cref="RunPlan.Collect"/> that exist in the directory, a directory's files included.</summary>
  private static Dictionary<string, ReadOnlyMemory<byte>> Collect(RunPlan plan, string directory) {
    var collected = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
    foreach (var name in plan.Collect) {
      var path = Path.Combine(directory, name);
      var files = Directory.Exists(path) ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories) : File.Exists(path) ? [path] : [];
      foreach (var file in files)
        collected[Path.GetRelativePath(directory, file).Replace('\\', '/')] = File.ReadAllBytes(file);
    }

    return collected;
  }

  /// <summary>The build step's standard error, followed by its standard output: compilers such as the .NET SDK write their errors there.</summary>
  private static string Cause(StepResult step) {
    var text = string.Join('\n', new[] { step.Stderr, step.Stdout }.Select(bytes => Encoding.UTF8.GetString(bytes).Trim()).Where(part => part.Length > 0));
    return text.Length > 0 ? text : SilentCause(step.ExitCode, step.WallTime, step.CpuTime);
  }

  /// <summary>
  /// The cause of a build step that failed without a word: how long it ran, how much of that it
  /// computed, and its exit code, in hexadecimal where it is no small number - a Windows status such as
  /// <c>0xC0000142</c>, a process that could not start, reads as itself. A step that died before it
  /// could print and one that ran its course silently then tell themselves apart (#2075).
  /// </summary>
  /// <param name="exitCode">The step's exit code.</param>
  /// <param name="wallTime">How long it ran.</param>
  /// <param name="cpuTime">The processor time of its tree.</param>
  /// <returns>The cause.</returns>
  public static string SilentCause(int exitCode, TimeSpan wallTime, TimeSpan cpuTime) {
    var code = exitCode is >= 0 and <= 255 ? exitCode.ToString(CultureInfo.InvariantCulture) : $"0x{unchecked((uint)exitCode):X8}";
    return string.Create(CultureInfo.InvariantCulture, $"the step printed nothing; it ran {(long)wallTime.TotalMilliseconds} ms ({(long)cpuTime.TotalMilliseconds} ms of processor time) and exited with {code}");
  }

  private RunResult Violated(StepResult step, RunPlan plan, string directory) {
    var limits = plan.Limits;
    var (outcome, diagnostic) = step.End switch {
      StepEnd.TimedOut => (RunOutcome.TimedOut, Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "time", (long)limits.WallTime.TotalMilliseconds)),
      StepEnd.CpuExceeded => (RunOutcome.TimedOut, Diagnostic.Create(RunnerDiagnostics.TimeLimitExceeded, null, "processor time", (long)limits.CpuTime!.Value.TotalMilliseconds)),
      StepEnd.MemoryExceeded => (RunOutcome.MemoryExceeded, Diagnostic.Create(RunnerDiagnostics.MemoryLimitExceeded, null, limits.MemoryBytes)),
      _ => (RunOutcome.OutputExceeded, Diagnostic.Create(RunnerDiagnostics.OutputLimitExceeded, null, limits.OutputBytes))
    };
    return this.Result(outcome, -1, step, [diagnostic], plan, directory);
  }

  private RunResult Result(RunOutcome outcome, int exitCode, StepResult step, IReadOnlyList<Diagnostic> diagnostics, RunPlan plan, string directory)
    => new(outcome, exitCode, step.Stdout, step.Stderr, step.WallTime, step.CpuTime, step.PeakMemoryBytes, sandbox.Isolation, diagnostics) {
      WorkingDirectory = directory,
      Collected = Collect(plan, directory)
    };

  private RunResult Refused(IReadOnlyList<Diagnostic> diagnostics)
    => new(RunOutcome.Refused, -1, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, TimeSpan.Zero, TimeSpan.Zero, 0, sandbox.Isolation, diagnostics);

}
