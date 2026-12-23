using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Polypiler.Core.Verification.Oracles.Jvm;
using Polypiler.Core.Verification.Running;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra.Ci;
using Polypiler.Tests.Verification.Running.Support;

namespace Polypiler.Tests.Acceptance.Support.Jvm;

/// <summary>
/// Builds the fixture classes of <c>tests/fixtures/formats/jvm/src</c> (#843) with the pinned <c>jdk</c>
/// in the sandbox, each once per release and test run: <c>&lt;Name&gt;.java</c> becomes
/// <c>fixtures/&lt;Name&gt;.class</c> by <c>javac --release &lt;n&gt; -g:none</c>.
/// </summary>
public static class JvmFixtureBuilder {

  /// <summary>The fixture sources.</summary>
  public static string Sources { get; } = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "formats", "jvm", "src");

  /// <summary>The vector files of the fixtures.</summary>
  public static string Vectors { get; } = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "formats", "jvm", "oracle");

  /// <summary>The hand-made class files that are not what <c>javac</c> writes.</summary>
  public static string Corrupt { get; } = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "formats", "jvm", "corrupt");

  private static readonly JvmCommands _commands = new(RunnerTesting.Toolchains);

  private static readonly ConcurrentDictionary<(string Name, int Release), Lazy<JvmBuild>> _built = new();

  /// <summary>The runner of the fixtures: the sandbox of this host, the toolchains of the lock, <c>java</c> and <c>javap</c> beside the JDK's <c>javac</c>.</summary>
  public static ICrossLanguageRunner Runner { get; } = new CrossLanguageRunner(RunnerTesting.Host, _commands.Toolchains);

  /// <summary>The variables of every step: <c>JAVA_HOME</c> of the pinned JDK, when it resolves.</summary>
  public static IReadOnlyDictionary<string, string> Environment { get; } = _commands.JdkHome is { } home
    ? new Dictionary<string, string>(StringComparer.Ordinal) { ["JAVA_HOME"] = home }
    : new Dictionary<string, string>(StringComparer.Ordinal);

  /// <summary>The classes of a fixture source.</summary>
  /// <param name="name">The source's file name without <c>.java</c>, such as <c>Adler32</c>.</param>
  /// <param name="release">The Java SE release, such as 17 or 21.</param>
  /// <returns>The class files by their path in the class path, <c>fixtures/Adler32.class</c>.</returns>
  /// <exception cref="JvmOracleException">The fixture does not compile.</exception>
  public static IReadOnlyDictionary<string, ReadOnlyMemory<byte>> Build(string name, int release) {
    var build = _built.GetOrAdd((name, release), key => new(() => Build(key.Name + ".java", File.ReadAllText(Path.Combine(Sources, key.Name + ".java")), key.Release))).Value;
    return build.Succeeded ? build.Classes : throw new JvmOracleException($"the fixture {name} does not compile", build.Diagnostics);
  }

  /// <summary>Compiles one source, not cached: the build of a source that is no fixture.</summary>
  /// <param name="file">The source's file name, such as <c>X.java</c>.</param>
  /// <param name="source">The Java source.</param>
  /// <param name="release">The Java SE release.</param>
  /// <param name="limits">The build's limits; the runner's defaults when <see langword="null"/>.</param>
  public static JvmBuild Build(string file, string source, int release, RunLimits? limits = null)
    => JvmOracle.Build(Runner, new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [file] = Encoding.UTF8.GetBytes(source) }, release, limits, Environment);

  /// <summary>The bytes of a hand-made class file: the hexadecimal digits of <c>tests/fixtures/formats/jvm/&lt;path&gt;</c>.</summary>
  /// <param name="path">The file's path under <c>tests/fixtures/formats/jvm</c>, such as <c>corrupt/bad-stack.hex</c>.</param>
  public static byte[] Hex(string path)
    => Convert.FromHexString(string.Concat(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "formats", "jvm", path)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));

}
