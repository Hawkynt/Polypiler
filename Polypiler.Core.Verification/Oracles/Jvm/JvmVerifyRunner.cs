using System;
using System.Collections.Generic;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Core.Verification.Oracles.Jvm;

/// <summary>What the JVM said when it loaded a class under full verification.</summary>
/// <param name="Accepted">Whether the class loaded and linked.</param>
/// <param name="ErrorClass">The binary name of the <c>LinkageError</c> that rejected it, such as <c>java.lang.VerifyError</c>; <see langword="null"/> when accepted.</param>
/// <param name="Message">The first line of the error's message; <see langword="null"/> when accepted.</param>
public sealed record JvmVerifyReport(bool Accepted, string? ErrorClass, string? Message) {

  /// <summary><c>PLY3192</c> for a rejected class; none for an accepted one.</summary>
  /// <param name="className">The class's binary name in the message.</param>
  public IReadOnlyList<Diagnostic> Diagnostics(string className)
    => this.Accepted ? [] : [Diagnostic.Create(JvmOracleDiagnostics.Rejected, null, className, this.ErrorClass ?? "", this.Message ?? "")];

}

/// <summary>
/// Loads a class on the JVM of the pinned <c>jdk</c> under <c>-Xverify:all</c> without invoking anything
/// in it (#843): the harness of the JVM oracle loads the class without initialising it and links it, and
/// linking verifies it (JVMS §5.4.1). A <c>VerifyError</c>, <c>ClassFormatError</c> or any other
/// <c>LinkageError</c> rejects the class; a run that ends otherwise than with a verdict is never "accepted".
/// </summary>
public static class JvmVerifyRunner {

  /// <summary>Verifies a class.</summary>
  /// <param name="runner">Runs the plans; its resolver resolves <see cref="JvmOracle.Toolchain"/> and <c>java</c>.</param>
  /// <param name="classes">The class files by their path in the class path, <c>pkg/Name.class</c>, the class and what it needs.</param>
  /// <param name="className">The binary name of the class to load, such as <c>fixtures.Adler32</c>.</param>
  /// <returns>The report.</returns>
  /// <exception cref="JvmOracleException"><c>PLY3190</c>: the run ended without a verdict; the runner's own diagnostic, such as <c>PLY0021</c>, alone: it was not started.</exception>
  public static JvmVerifyReport Verify(ICrossLanguageRunner runner, IReadOnlyDictionary<string, ReadOnlyMemory<byte>> classes, string className)
    => Verify(runner, classes, className, null, null);

  /// <summary>Verifies a class with limits and variables of its own.</summary>
  /// <param name="runner">Runs the plans; its resolver resolves <see cref="JvmOracle.Toolchain"/> and <c>java</c>.</param>
  /// <param name="classes">The class files by their path in the class path, <c>pkg/Name.class</c>.</param>
  /// <param name="className">The binary name of the class to load.</param>
  /// <param name="limits">The limits of the build and of the load; the runner's defaults when <see langword="null"/>.</param>
  /// <param name="environment">Further variables of every step, such as <c>JAVA_HOME</c>.</param>
  /// <returns>The report.</returns>
  /// <exception cref="JvmOracleException"><c>PLY3190</c>: the run ended without a verdict; the runner's own diagnostic, such as <c>PLY0021</c>, alone: it was not started.</exception>
  public static JvmVerifyReport Verify(ICrossLanguageRunner runner, IReadOnlyDictionary<string, ReadOnlyMemory<byte>> classes, string className,
      RunLimits? limits, IReadOnlyDictionary<string, string>? environment) {
    ArgumentNullException.ThrowIfNull(runner);
    ArgumentNullException.ThrowIfNull(classes);
    ArgumentException.ThrowIfNullOrWhiteSpace(className);
    var variables = JvmOracle.Withhold(environment);
    var harness = JvmOracle.BuildHarness(runner, limits ?? RunLimits.Default, variables, className);
    var plan = JvmOracle.HarnessPlan(harness, classes, ["load", className], ReadOnlyMemory<byte>.Empty, limits ?? RunLimits.Default, TrustLevel.Trusted, variables);
    var result = runner.RunAsync(plan).GetAwaiter().GetResult();
    if (result.Outcome == RunOutcome.Refused)
      throw new JvmOracleException("the JVM was not started", result.Diagnostics);
    if (result.Outcome != RunOutcome.Completed)
      throw Failure(result, className, JvmOracle.Cause(result));

    return Read(JvmOracle.Text(result.Stdout), JvmOracle.Text(result.Stderr), result.ExitCode)
      ?? throw Failure(result, className, $"the load ended with exit code {result.ExitCode} and no verdict: {JvmOracle.Text(result.Stderr).Trim()}");
  }

  /// <summary>
  /// The report in the harness's output, or <see langword="null"/> when it holds no verdict: <c>accepted</c>
  /// with exit code 0, or <c>rejected &lt;error class&gt; &lt;message&gt;</c> on standard error with exit code 4.
  /// </summary>
  /// <param name="stdout">Standard output.</param>
  /// <param name="stderr">Standard error.</param>
  /// <param name="exitCode">The exit code.</param>
  public static JvmVerifyReport? Read(string stdout, string stderr, int exitCode) {
    ArgumentNullException.ThrowIfNull(stdout);
    ArgumentNullException.ThrowIfNull(stderr);
    if (exitCode == 0 && stdout.Trim() == "accepted")
      return new(true, null, null);

    var line = stderr.Trim();
    if (exitCode != JvmOracle.RejectedExitCode || !line.StartsWith("rejected ", StringComparison.Ordinal))
      return null;

    var words = line.Split(' ', 3);
    return words.Length < 2 || words[1].Length == 0 ? null : new(false, words[1], words.Length == 3 ? words[2] : "");
  }

  private static JvmOracleException Failure(RunResult result, string className, string cause)
    => new($"the JVM gave no verdict on '{className}'", [.. result.Diagnostics, Diagnostic.Create(JvmOracleDiagnostics.Failed, null, className, cause)]);

}
