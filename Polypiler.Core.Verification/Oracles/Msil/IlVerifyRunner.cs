using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Core.Verification.Oracles.Msil;

/// <summary>One finding of <c>ilverify</c>: the method, the IL offset and the message.</summary>
/// <param name="Method">The method as <c>ilverify</c> names it, such as <c>Hand.T::F()</c>.</param>
/// <param name="IlOffset">The IL offset of the finding.</param>
/// <param name="Message">The error kind and text, such as <c>StackUnderflow: Stack underflow.</c></param>
public sealed record IlVerifyFinding(string Method, int IlOffset, string Message);

/// <summary>What <c>ilverify</c> said about an assembly.</summary>
/// <param name="Verifiable">Whether it verified every method without a finding.</param>
/// <param name="Findings">The findings, in the order <c>ilverify</c> printed them.</param>
public sealed record IlVerifyReport(bool Verifiable, IReadOnlyList<IlVerifyFinding> Findings) {

  /// <summary>One <c>PLY3091</c> per finding.</summary>
  /// <param name="assembly">The assembly's name in the messages.</param>
  public IReadOnlyList<Diagnostic> Diagnostics(string assembly)
    => [.. this.Findings.Select(finding => Diagnostic.Create(ClrOracleDiagnostics.Unverifiable, null, assembly, finding.Method, finding.IlOffset, finding.Message))];

}

/// <summary>
/// Runs <c>ilverify</c> (the toolchain <c>ilverify</c> of <c>tooling/toolchains.lock</c>, #867) over an
/// assembly in the sandbox, against the reference assemblies of the running <c>dotnet-sdk</c>
/// (<c>packs/Microsoft.NETCore.App.Ref/&lt;runtime version&gt;</c>), and reads its findings. A run that
/// ends otherwise than with a verdict, a crash of <c>ilverify</c> among them, is never "verifiable".
/// </summary>
public static partial class IlVerifyRunner {

  /// <summary>The key of the toolchain in <c>tooling/toolchains.lock</c>.</summary>
  public const string Toolchain = "ilverify";

  private const string AssemblyFile = "assembly.dll";

  /// <summary>
  /// Verifies an assembly.
  /// </summary>
  /// <param name="runner">Runs the plan.</param>
  /// <param name="assembly">The assembly's bytes.</param>
  /// <returns>The report.</returns>
  /// <exception cref="ClrOracleException"><c>PLY3090</c>: <c>ilverify</c> did not end with a verdict.</exception>
  public static IlVerifyReport Verify(ICrossLanguageRunner runner, ReadOnlyMemory<byte> assembly)
    => Verify(runner, assembly, ReferenceDirectory());

  /// <summary>Verifies an assembly against the reference assemblies of a directory.</summary>
  /// <param name="runner">Runs the plan.</param>
  /// <param name="assembly">The assembly's bytes.</param>
  /// <param name="references">The directory of the reference assemblies.</param>
  /// <returns>The report.</returns>
  /// <exception cref="ClrOracleException"><c>PLY3090</c>: <c>ilverify</c> did not end with a verdict; the runner's own diagnostic, such as <c>PLY0021</c>, alone: it was not started.</exception>
  public static IlVerifyReport Verify(ICrossLanguageRunner runner, ReadOnlyMemory<byte> assembly, string references) {
    ArgumentNullException.ThrowIfNull(runner);
    ArgumentException.ThrowIfNullOrWhiteSpace(references);
    var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { [AssemblyFile] = assembly };
    var step = new ProcessSpec(Toolchain, AssemblyFile, "-r", Path.Combine(references, "*.dll"));
    var result = runner.RunAsync(new RunPlan(files, [], step, RunLimits.Default, TrustLevel.Trusted)).GetAwaiter().GetResult();
    if (result.Outcome == RunOutcome.Refused)
      throw new ClrOracleException("ilverify was not started", result.Diagnostics);
    if (result.Outcome != RunOutcome.Completed)
      throw Failure(result.Diagnostics, $"ilverify ended with {result.Outcome}");

    var output = Encoding.UTF8.GetString(result.Stdout.Span) + "\n" + Encoding.UTF8.GetString(result.Stderr.Span);
    return Read(output, result.ExitCode) ?? throw Failure(result.Diagnostics, $"ilverify ended with exit code {result.ExitCode} and no verdict: {output.Trim()}");
  }

  /// <summary>
  /// The report in <c>ilverify</c>'s output, or <see langword="null"/> when the output holds no verdict:
  /// <c>All Classes and Methods in … Verified.</c> with exit code 0, or <c>[IL]: Error</c> lines with the
  /// summary <c>&lt;n&gt; Error(s) Verifying …</c> and a non-zero exit code.
  /// </summary>
  /// <param name="output">Standard output and error.</param>
  /// <param name="exitCode">The exit code.</param>
  public static IlVerifyReport? Read(string output, int exitCode) {
    ArgumentNullException.ThrowIfNull(output);
    if (exitCode == 0 && output.Contains(" Verified.", StringComparison.Ordinal))
      return new(true, []);

    var summary = Summary().Match(output);
    if (exitCode == 0 || !summary.Success)
      return null;

    var findings = Finding().Matches(output).Select(match => new IlVerifyFinding(match.Groups["method"].Value,
      int.Parse(match.Groups["offset"].Value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture),
      $"{match.Groups["kind"].Value}: {match.Groups["text"].Value.Trim()}")).ToList();
    return findings.Count == int.Parse(summary.Groups["count"].Value, CultureInfo.InvariantCulture) && findings.Count > 0 ? new(false, findings) : null;
  }

  /// <summary>
  /// The reference assemblies of the running .NET: the targeting pack of its version under its install
  /// root, or, when the SDK brought another patch level, the newest pack of the same major and minor version.
  /// </summary>
  public static string ReferenceDirectory() {
    var runtime = Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory());
    var packs = Path.GetFullPath(Path.Combine(runtime, "..", "..", "..", "packs", "Microsoft.NETCore.App.Ref"));
    var version = Environment.Version;
    var framework = Path.Combine("ref", $"net{version.Major}.{version.Minor}");
    var exact = Path.Combine(packs, Path.GetFileName(runtime), framework);
    if (Directory.Exists(exact) || !Directory.Exists(packs))
      return exact;

    var newest = Directory.EnumerateDirectories(packs)
      .Select(directory => (Directory: directory, Version: System.Version.TryParse(Path.GetFileName(directory).Split('-')[0], out var parsed) ? parsed : null))
      .Where(pack => pack.Version is { } parsed && parsed.Major == version.Major && parsed.Minor == version.Minor && Directory.Exists(Path.Combine(pack.Directory, framework)))
      .OrderByDescending(pack => pack.Version)
      .Select(pack => pack.Directory)
      .FirstOrDefault();
    return newest is null ? exact : Path.Combine(newest, framework);
  }

  private static ClrOracleException Failure(IReadOnlyList<Diagnostic> diagnostics, string cause)
    => new("ilverify gave no verdict", [.. diagnostics, Diagnostic.Create(ClrOracleDiagnostics.Failed, null, Toolchain, cause)]);

  [GeneratedRegex(@"^\[IL\]: Error \[(?<kind>[A-Za-z]+)\]: \[[^\r\n]*? : (?<method>[^\]\r\n]+)\]\[offset 0x(?<offset>[0-9A-Fa-f]+)\](?<text>[^\r\n]*)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
  private static partial Regex Finding();

  [GeneratedRegex(@"^(?<count>\d+) Error\(s\) Verifying ", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
  private static partial Regex Summary();

}
