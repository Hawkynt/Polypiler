using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Core.Verification.Runners;

/// <summary>One of the two builds of every compiler of the C++ runner.</summary>
public enum CppConfiguration {

  /// <summary>
  /// <c>-O1 -g -fno-omit-frame-pointer -fsanitize=address,undefined,float-cast-overflow -fno-sanitize-recover=all</c>:
  /// undefined behaviour and memory errors end the driver with a report.
  /// </summary>
  Sanitize,

  /// <summary><c>-O2</c>.</summary>
  Release

}

/// <summary>
/// How the C++ runner (#412) builds and runs a unit, filled from the profile a
/// <see cref="RunnerInput"/> names (<see cref="ForProfile"/>).
/// </summary>
/// <param name="Standard">The language standard: <c>cpp17</c>, <c>cpp20</c> or <c>cpp23</c>.</param>
/// <param name="CharSigned">Whether a plain <c>char</c> is signed: <c>-fsigned-char</c>, else <c>-funsigned-char</c>.</param>
/// <param name="Compilers">The compilers every call runs on, by their key in <c>tooling/toolchains.lock</c>; the first one's outcomes are the ones returned.</param>
/// <param name="Configurations">The builds of every compiler; the first one's outcomes are the ones returned.</param>
/// <param name="WarningsAsErrors">Whether <c>-Wall -Wextra -Werror</c> are passed: what a backend asks for its own output.</param>
/// <param name="AllowUndefinedBehaviour">
/// Whether a call may end in a sanitizer report: a fixture's vectors may record where its source is
/// undefined. Without it, every such outcome fails the operation with <c>PLY1497</c>.
/// </param>
/// <param name="SystemIncludeDirectories">Directories passed with <c>-isystem</c>, relative to the unit, so that the warnings of third-party headers do not fail a <c>-Werror</c> build.</param>
/// <param name="DriverLimits">The limits of one run of a driver.</param>
public sealed record CppRunnerOptions(
  string Standard,
  bool CharSigned,
  IReadOnlyList<string> Compilers,
  IReadOnlyList<CppConfiguration> Configurations,
  bool WarningsAsErrors,
  bool AllowUndefinedBehaviour,
  IReadOnlyList<string> SystemIncludeDirectories,
  RunLimits DriverLimits
) {

  /// <summary>The standards and their switches.</summary>
  private static readonly Dictionary<string, string> _standards = new(StringComparer.Ordinal) {
    ["cpp17"] = "-std=c++17",
    ["cpp20"] = "-std=c++20",
    ["cpp23"] = "-std=c++23"
  };

  /// <summary>The options of a fixture: C++20, a signed <c>char</c>, <c>gcc</c> and <c>clang</c>, both builds, no <c>-Werror</c>, undefined behaviour recorded, the default limits.</summary>
  public static CppRunnerOptions Default { get; } = new("cpp20", true, [CppRunner.Gcc, CppRunner.Clang], [CppConfiguration.Sanitize, CppConfiguration.Release], false, true, [], RunLimits.Default);

  /// <summary>
  /// The compilers for which a build may not use the sanitizers, from the platform's row of
  /// <c>tooling/ci/layers/native.sanitizers.yaml</c>: a <see cref="CppConfiguration.Sanitize"/> build
  /// of one of them is skipped, and the compile result carries a note naming it.
  /// </summary>
  public IReadOnlySet<string> WithoutSanitizers { get; init; } = new HashSet<string>(StringComparer.Ordinal);

  /// <summary>
  /// The kinds the codes of <c>ply_trap &lt;code&gt;</c> stand for, as the status table of a generated
  /// package names them (<c>DivideByZero</c>, <c>Overflow</c>, <c>IndexOutOfRange</c>, …). Empty unless given.
  /// </summary>
  public IReadOnlyDictionary<int, string> TrapCodes { get; init; } = new Dictionary<int, string>();

  /// <summary>The switch of <see cref="Standard"/>.</summary>
  /// <exception cref="ArgumentException">The standard is none of <c>cpp17</c>, <c>cpp20</c>, <c>cpp23</c>.</exception>
  public string StandardSwitch => _standards.TryGetValue(this.Standard, out var value) ? value : throw new ArgumentException($"'{this.Standard}' is not a C++ standard: cpp17, cpp20 or cpp23", nameof(this.Standard));

  /// <summary>
  /// The options of a profile, on top of these: each <c>/</c>-separated part of the profile that is a
  /// standard (<c>cpp17</c>, <c>cpp20</c>, <c>cpp23</c>) or <c>signed-char</c> / <c>unsigned-char</c>
  /// sets it; every other part (<c>cpp</c>, a host name) is ignored.
  /// </summary>
  /// <param name="profile">The profile, such as <c>cpp/cpp17/unsigned-char</c>.</param>
  /// <returns>The options.</returns>
  public CppRunnerOptions ForProfile(string profile) {
    ArgumentNullException.ThrowIfNull(profile);
    var options = this;
    foreach (var part in profile.Split('/', StringSplitOptions.RemoveEmptyEntries))
      if (_standards.ContainsKey(part))
        options = options with { Standard = part };
      else if (part == "signed-char")
        options = options with { CharSigned = true };
      else if (part == "unsigned-char")
        options = options with { CharSigned = false };

    return options;
  }

  /// <summary>The builds that run: every compiler with every configuration, in order, a sanitizing build of a compiler <see cref="WithoutSanitizers"/> left out.</summary>
  public IReadOnlyList<(string Compiler, CppConfiguration Configuration)> Builds
    => [.. this.Compilers.SelectMany(compiler => this.Configurations.Select(configuration => (compiler, configuration)))
      .Where(build => build.configuration != CppConfiguration.Sanitize || !this.WithoutSanitizers.Contains(build.compiler))];

  /// <summary>The builds left out for want of sanitizers.</summary>
  public IReadOnlyList<(string Compiler, CppConfiguration Configuration)> Skipped
    => [.. this.Compilers.Where(this.WithoutSanitizers.Contains).Where(_ => this.Configurations.Contains(CppConfiguration.Sanitize)).Select(compiler => (compiler, CppConfiguration.Sanitize))];

  /// <summary>
  /// The switches of a build, before the sources: the C++ driver mode of <c>clang</c>, the standard,
  /// <c>-pedantic-errors -ffp-contract=off</c>, the signedness of <c>char</c>, the warnings where asked,
  /// the configuration's switches, the unit as an include directory and the system include directories.
  /// No switch changes what the program means: no <c>-ffast-math</c>, <c>-fwrapv</c> or <c>-fno-strict-aliasing</c>.
  /// </summary>
  /// <param name="compiler">The compiler's key.</param>
  /// <param name="configuration">The build.</param>
  /// <returns>The switches.</returns>
  public IReadOnlyList<string> Switches(string compiler, CppConfiguration configuration) {
    ArgumentNullException.ThrowIfNull(compiler);
    var switches = new List<string>();
    if (compiler == CppRunner.Clang)
      switches.Add("--driver-mode=g++");

    switches.AddRange([this.StandardSwitch, "-pedantic-errors", "-ffp-contract=off", this.CharSigned ? "-fsigned-char" : "-funsigned-char"]);
    if (this.WarningsAsErrors)
      switches.AddRange(["-Wall", "-Wextra", "-Werror"]);

    switches.AddRange(configuration == CppConfiguration.Sanitize
      ? ["-O1", "-g", "-fno-omit-frame-pointer", "-fsanitize=address,undefined,float-cast-overflow", "-fno-sanitize-recover=all"]
      : ["-O2"]);
    switches.AddRange(["-I", ".", "-I", "include"]);
    foreach (var directory in this.SystemIncludeDirectories)
      switches.AddRange(["-isystem", directory]);

    return switches;
  }

  /// <summary>The switches after the sources: the C++ library, which <c>gcc</c>, started as the C driver the lock names, does not link by itself.</summary>
  /// <param name="compiler">The compiler's key.</param>
  /// <returns>The switches.</returns>
  public static IReadOnlyList<string> Libraries(string compiler) => compiler == CppRunner.Gcc ? ["-lstdc++", "-lm"] : [];

  /// <summary>The name of a build's program: <c>driver-&lt;compiler&gt;-&lt;configuration&gt;</c>, with <c>.exe</c> on Windows.</summary>
  /// <param name="compiler">The compiler's key.</param>
  /// <param name="configuration">The build.</param>
  /// <returns>The name.</returns>
  public static string Program(string compiler, CppConfiguration configuration)
    => $"driver-{compiler}-{(configuration == CppConfiguration.Sanitize ? "sanitize" : "release")}{(OperatingSystem.IsWindows() ? ".exe" : "")}";

}
