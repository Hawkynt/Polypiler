using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Verification.Running;
using Polypiler.Tests.Acceptance.Infra.Ci;
using static Polypiler.Tests.Verification.Running.Support.RunnerTesting;

namespace Polypiler.Tests.Acceptance.Kotlin;

/// <summary>What a compilation of Kotlin gave.</summary>
/// <param name="Jar">The jar, or <see langword="null"/> where the compiler rejected the sources.</param>
/// <param name="Messages">What the runner says of a rejection, the compiler's messages included; empty where there is a jar.</param>
/// <param name="Fallback">Why the command-line compiler ran instead of the warm one, or <see langword="null"/> where it did not.</param>
internal sealed record KotlincBuild(ReadOnlyMemory<byte>? Jar, string Messages, string? Fallback);

/// <summary>
/// The pinned Kotlin compiler in a JVM that stays alive (#3799): a <c>kotlinc</c> of its own computes for most of its time to start,
/// so the compilations of the same options go one after the other to one <see cref="JvmWorker"/>, which makes a new compiler for each.
/// The worker stands in a folder of its own, which holds the sources of one compilation and is emptied after it: the command line,
/// the relative paths in the messages and every class file are those of the command-line compiler. Options that set state of the
/// whole compiler, such as the JVM target, have a worker of their own. Where a worker does not start, or ends before it has answered,
/// the command-line compiler compiles, and the output of the test says why.
/// </summary>
/// <param name="start">Starts a worker in a folder.</param>
internal sealed class WarmKotlinc(Func<string, JvmWorker> start) : IDisposable {

  /// <summary>How long a compilation may take, as that of the command-line compiler.</summary>
  private static readonly TimeSpan _limit = TimeSpan.FromMinutes(10);

  /// <summary>The memory of a command-line compiler: its heap of 512 MiB and what the JVM needs beside it came to more than the default of 1 GiB in the larger builds.</summary>
  private const long _memory = 2L << 30;

  /// <summary>The compilers by the options they compile with.</summary>
  private static readonly ConcurrentDictionary<string, WarmKotlinc> _compilers = new(StringComparer.Ordinal);

  private static readonly ConcurrentQueue<string> _fallbacks = new();

  private readonly SemaphoreSlim _turn = new(1);
  private JvmWorker? _worker;
  private string? _directory;

  /// <summary>Why no worker starts, once one did not: no other is tried.</summary>
  private string? _unavailable;

  /// <summary>The process of the worker, or <see langword="null"/> where none runs.</summary>
  public int? ProcessId => this._worker?.ProcessId;

  /// <summary>Compiles sources into a runnable jar, warnings as errors, in the worker of the options.</summary>
  /// <param name="files">The sources by their paths.</param>
  /// <param name="options">Further options of <c>kotlinc</c>.</param>
  public static async Task<KotlincBuild> CompileAsync(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files, IReadOnlyList<string> options) {
    var build = await _compilers.GetOrAdd(string.Join('\0', options), _ => new WarmKotlinc(StartWorker)).BuildAsync(files, options);
    if (build.Fallback is { } reason)
      _fallbacks.Enqueue(reason);

    return build;
  }

  /// <summary>Why builds of <see cref="CompileAsync"/> ran on the command line so far; empty where the warm compiler made all of them.</summary>
  public static IReadOnlyCollection<string> Fallbacks => _fallbacks;

  /// <summary>
  /// Stops the workers of <see cref="CompileAsync"/> and removes their folders, at the end of the test run: the exit of the process
  /// is too late, as it does not wait for a worker to end.
  /// </summary>
  public static void StopWorkers() {
    foreach (var options in _compilers.Keys)
      if (_compilers.TryRemove(options, out var compiler))
        compiler.Dispose();
  }

  /// <summary>As <see cref="CompileAsync"/>, in the worker of this compiler.</summary>
  /// <inheritdoc cref="CompileAsync"/>
  public async Task<KotlincBuild> BuildAsync(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files, IReadOnlyList<string> options) {
    string reason;
    await this._turn.WaitAsync();
    try {
      return await Task.Run(() => this.Compile(files, options));
    } catch (JvmWorkerFailure failure) {
      reason = failure.Message;
      this.Stop();
    } finally {
      this._turn.Release();
    }

    await TestContext.Progress.WriteLineAsync($"the command-line kotlinc compiles, as the warm one failed: {reason}");
    return await ColdAsync(files, options) with { Fallback = reason };
  }

  /// <summary>Compiles with a <c>kotlinc</c> process of its own, through the cross-language runner.</summary>
  /// <inheritdoc cref="CompileAsync"/>
  public static async Task<KotlincBuild> ColdAsync(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files, IReadOnlyList<string> options) {
    var compile = Command(files, options);
    if (KotlinDriver.Commands.JdkHome is { } home)
      compile = compile with { Environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["JAVA_HOME"] = home } };

    var limits = new RunLimits(_limit, _memory, RunLimits.Default.OutputBytes, RunLimits.Default.Processes);
    var plan = new RunPlan(files, [compile], new ProcessSpec(JvmCommands.Java, "-version"), limits, TrustLevel.Trusted) { Collect = [JvmCommands.Jar] };
    var result = await KotlinDriver.Commands.RunAsync(plan, Host);
    return result.Outcome == RunOutcome.Completed
      ? new(result.Collected[JvmCommands.Jar], "", null)
      : new(null, Text(result.Diagnostics) + "\n" + Encoding.UTF8.GetString(result.Stderr.Span), null);
  }

  private static string Text(IEnumerable<Diagnostic> diagnostics) => string.Join("\n", diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}\n{diagnostic.Cause}"));

  private static ProcessSpec Command(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files, IReadOnlyList<string> options)
    => new(JvmCommands.Kotlinc, [.. files.Keys.Order(StringComparer.Ordinal), "-Werror", "-include-runtime", .. options, "-d", JvmCommands.Jar]);

  private KotlincBuild Compile(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> files, IReadOnlyList<string> options) {
    var directory = this.Ready();
    foreach (var (path, text) in files) {
      var file = Path.Combine(directory, path);
      Directory.CreateDirectory(Path.GetDirectoryName(file)!);
      File.WriteAllBytes(file, text.ToArray());
    }

    var command = Command(files, options);
    var run = this._worker!.CompileKotlin(command.Arguments);
    var jar = Path.Combine(directory, JvmCommands.Jar);
    KotlincBuild build = run.ExitCode == 0
      ? new(File.ReadAllBytes(jar), "", null)
      : new(null, Text([Diagnostic.Create(RunnerDiagnostics.BuildFailed, null, command, run.ExitCode) with { Cause = string.Join('\n', new[] { run.Errors, run.Output }.Select(text => text.Trim()).Where(text => text.Length > 0)) }]) + "\n", null);
    this.Empty(directory);
    return build;
  }

  /// <summary>The empty folder of a worker that runs, a new one where there is none.</summary>
  private string Ready() {
    if (this._worker is { IsAlive: true })
      return this._directory!;

    this.Stop();
    if (this._unavailable is { } reason)
      throw new JvmWorkerFailure(reason);

    this._directory = Directory.CreateTempSubdirectory("polypiler-kotlinc-").FullName;
    try {
      this._worker = start(this._directory);
    } catch (JvmWorkerFailure failure) {
      this._unavailable = failure.Message;
      throw;
    }

    return this._directory;
  }

  /// <summary>Removes the files of a compilation, so that the next sees none; where one is held, the next gets a worker and a folder of its own.</summary>
  private void Empty(string directory) {
    try {
      foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        if (Directory.Exists(entry))
          Directory.Delete(entry, true);
        else
          File.Delete(entry);
    } catch (Exception problem) when (problem is IOException or UnauthorizedAccessException) {
      this.Stop();
    }
  }

  private void Stop() {
    this._worker?.Dispose();
    this._worker = null;
    if (this._directory is not { } directory)
      return;

    this._directory = null;
    try {
      Directory.Delete(directory, true);
    } catch (Exception problem) when (problem is IOException or UnauthorizedAccessException) {
      // The folder is in the temporary one; the next worker has another.
    }
  }

  /// <inheritdoc/>
  public void Dispose() => this.Stop();

  /// <summary>Starts a worker of the pinned compiler on the pinned JDK.</summary>
  /// <param name="directory">The folder it compiles in.</param>
  public static JvmWorker StartWorker(string directory) {
    if (KotlinDriver.Commands.JdkHome is not { } home)
      throw new JvmWorkerFailure("the pinned JDK was not found");

    if (KotlinDriver.Commands.Toolchains.Resolve(JvmCommands.Kotlinc).Executable is not { } kotlinc)
      throw new JvmWorkerFailure("the pinned kotlinc was not found");

    var launcher = File.ResolveLinkTarget(kotlinc, returnFinalTarget: true)?.FullName ?? kotlinc;
    var compiler = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(launcher)!, "..", "lib", "kotlin-compiler.jar"));
    if (!File.Exists(compiler))
      throw new JvmWorkerFailure($"there is no {compiler} beside '{kotlinc}'");

    return JvmWorker.StartKotlinc(Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), compiler, directory, _limit, Options(home));
  }

  /// <summary>
  /// The options of the JVM: those the <c>kotlinc</c> script gives it, which from JDK 24 on are two more that keep its warnings out of
  /// the messages, and twice the memory, as one JVM holds the caches of many compilations.
  /// </summary>
  private static IReadOnlyList<string> Options(string home) {
    var release = Path.Combine(home, "release");
    var version = File.Exists(release) ? File.ReadLines(release).FirstOrDefault(line => line.StartsWith("JAVA_VERSION=", StringComparison.Ordinal)) : null;
    var major = version is null ? "" : new string([.. version["JAVA_VERSION=".Length..].Trim('"').TakeWhile(char.IsAsciiDigit)]);
    string[] quiet = int.TryParse(major, out var number) && number >= 24 ? ["--enable-native-access=ALL-UNNAMED", "--sun-misc-unsafe-memory-access=allow"] : [];
    return [JvmCommands.NoPerfData, "-Xmx1g", "-Xms128m", .. quiet];
  }

}
