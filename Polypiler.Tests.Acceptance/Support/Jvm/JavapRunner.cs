using System;
using System.Collections.Generic;
using System.Text;
using Polypiler.Core;
using Polypiler.Core.Verification.Oracles.Jvm;
using Polypiler.Core.Verification.Running;
using Polypiler.Tests.Acceptance.Infra.Ci;

namespace Polypiler.Tests.Acceptance.Support.Jvm;

/// <summary>
/// Runs the JDK's <c>javap -v -p -c</c> over a class file in the sandbox (#843), its messages in English,
/// and reads the listing: a decoding of the class file that owes nothing to Polypiler.
/// </summary>
public static class JavapRunner {

  private const string ClassFile = "Subject.class";

  /// <summary>The listing of a class file.</summary>
  /// <param name="classFile">The class file's bytes.</param>
  /// <returns>The listing.</returns>
  /// <exception cref="JvmOracleException"><c>PLY3190</c>: <c>javap</c> did not print a listing; the runner's own diagnostic, such as <c>PLY0021</c>, alone: it was not started.</exception>
  public static JavapListing Describe(ReadOnlyMemory<byte> classFile) {
    var text = Text(classFile);
    try {
      return JavapListing.Parse(text);
    } catch (FormatException exception) {
      throw new JvmOracleException("javap printed no listing", [Diagnostic.Create(JvmOracleDiagnostics.Failed, null, ClassFile, exception.Message + ": " + text.Trim())]);
    }
  }

  /// <summary>The text <c>javap -v -p -c</c> prints of a class file.</summary>
  /// <param name="classFile">The class file's bytes.</param>
  /// <exception cref="JvmOracleException"><c>PLY3190</c>: <c>javap</c> failed; the runner's own diagnostic alone: it was not started.</exception>
  public static string Text(ReadOnlyMemory<byte> classFile) {
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [ClassFile] = classFile };
    var step = new ProcessSpec(JvmCommands.Javap, "-J-Duser.language=en", "-J-Duser.country=US", "-v", "-p", "-c", ClassFile) { Environment = JvmFixtureBuilder.Environment };
    var result = JvmFixtureBuilder.Runner.RunAsync(new RunPlan(files, [], step, RunLimits.Default, TrustLevel.Trusted)).GetAwaiter().GetResult();
    if (result.Outcome == RunOutcome.Refused)
      throw new JvmOracleException("javap was not started", result.Diagnostics);
    if (result.Outcome != RunOutcome.Completed || result.ExitCode != 0)
      throw new JvmOracleException("javap failed", [.. result.Diagnostics, Diagnostic.Create(JvmOracleDiagnostics.Failed, null, ClassFile,
        $"javap ended with {result.Outcome} and exit code {result.ExitCode}: {Encoding.UTF8.GetString(result.Stderr.Span).Trim()}")]);

    return Encoding.UTF8.GetString(result.Stdout.Span);
  }

}
