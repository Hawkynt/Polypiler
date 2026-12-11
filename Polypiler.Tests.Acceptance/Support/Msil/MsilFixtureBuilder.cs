using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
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

  /// <summary>The runner of the fixtures: the sandbox of this host, vouched for as isolating, and the toolchains of the lock.</summary>
  public static ICrossLanguageRunner Runner { get; } = new CrossLanguageRunner(new FixtureSandbox(RunnerTesting.Host), RunnerTesting.Toolchains);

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
