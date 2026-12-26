using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Verification.Oracles.Msil;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Verification.Running.Support;

namespace Polypiler.Tests.Acceptance.Support.Msil;

/// <summary>
/// Builds the fixture assemblies of <c>tests/fixtures/formats/msil/src</c> (#867) with the pinned
/// <c>dotnet-sdk</c> in the sandbox, each once per test run: <c>&lt;name&gt;.cs</c> becomes the class
/// library <c>&lt;name&gt;.dll</c> (<c>Deterministic</c>, <c>Optimize</c>, no debug information).
/// </summary>
public static class MsilFixtureBuilder {

  /// <summary>The fixture sources.</summary>
  public static string Sources { get; } = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "formats", "msil", "src");

  /// <summary>The vector files of the fixtures.</summary>
  public static string Vectors { get; } = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "formats", "msil", "oracle");

  private static readonly ConcurrentDictionary<string, Lazy<ClrBuild>> _built = new(StringComparer.Ordinal);

  /// <summary>The runner of the fixtures: the sandbox of this host, vouched for as isolating, and the toolchains of the lock; every build is timed.</summary>
  public static ICrossLanguageRunner Runner { get; } = new TimedBuilds(new CrossLanguageRunner(new FixtureSandbox(RunnerTesting.Host), RunnerTesting.Toolchains));

  /// <summary>
  /// Logs every run with build steps - the <c>dotnet build</c> of a fixture or of the oracle's harness - with how long it took, how it
  /// ended and how many other builds were running when it started and when it ended (#3548): the line that tells a build which is slow
  /// from one that waits on the builds beside it, where Windows runners hit the 60 s limit.
  /// </summary>
  internal sealed class TimedBuilds(ICrossLanguageRunner inner) : ICrossLanguageRunner {

    private static int _running;

    private static readonly ConcurrentQueue<string> _lines = new();

    /// <summary>The timing lines of the builds so far.</summary>
    public static IReadOnlyCollection<string> Lines => _lines;

    public async Task<RunResult> RunAsync(RunPlan plan, CancellationToken cancellationToken = default) {
      if (plan.Build.Count == 0)
        return await inner.RunAsync(plan, cancellationToken);

      var project = plan.Build.SelectMany(step => step.Arguments).FirstOrDefault(argument => argument.EndsWith("proj", StringComparison.Ordinal)) ?? plan.Build[0].Toolchain;
      var before = Interlocked.Increment(ref _running) - 1;
      var clock = Stopwatch.StartNew();
      try {
        var result = await inner.RunAsync(plan, cancellationToken);
        var line = $"clr build {project}: ran {clock.ElapsedMilliseconds} ms, {result.Outcome}; {before} other builds running at its start, {Volatile.Read(ref _running) - 1} at its end; limit {(long)plan.Limits.WallTime.TotalMilliseconds} ms";
        _lines.Enqueue(line);
        TestContext.Progress.WriteLine(line);
        return result;
      } finally {
        Interlocked.Decrement(ref _running);
      }
    }

  }

  /// <summary>
  /// The sandbox of this host, vouched for as isolating. The oracle runs its calls as untrusted, which a
  /// host without isolation such as Windows refuses with <c>PLY0034</c>; the fixtures here are this
  /// repository's own, so they run there all the same.
  /// </summary>
  private sealed class FixtureSandbox(ISandbox inner) : ISandbox {

    public IsolationLevel Isolation => IsolationLevel.Isolated;

    public IReadOnlyList<string> CommandLine(SandboxCommand command) => inner.CommandLine(command);

    public IProcessTreeMonitor Watch(Process process, RunLimits limits) => inner.Watch(process, limits);

  }

  /// <summary>The assembly of a fixture source.</summary>
  /// <param name="name">The source's file name without <c>.cs</c>, such as <c>Adler32</c>.</param>
  /// <returns>The assembly's bytes.</returns>
  /// <exception cref="ClrOracleException">The fixture does not build.</exception>
  public static ReadOnlyMemory<byte> Build(string name) {
    var build = _built.GetOrAdd(name, key => new(() => Build(key, File.ReadAllText(Path.Combine(Sources, key + ".cs"))))).Value;
    return build.Succeeded ? build.Assembly : throw new ClrOracleException($"the fixture {name} does not build", build.Diagnostics);
  }

  /// <summary>Builds an assembly from one source, not cached: the build of a source that is no fixture.</summary>
  /// <param name="name">The assembly's name.</param>
  /// <param name="source">The C# source.</param>
  /// <param name="limits">The build's limits; the runner's defaults when <see langword="null"/>.</param>
  public static ClrBuild Build(string name, string source, RunLimits? limits = null)
    => ClrOracle.Build(Runner, new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [name + ".cs"] = Encoding.UTF8.GetBytes(source) }, name, limits);

}
