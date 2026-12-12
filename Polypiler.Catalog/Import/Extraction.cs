using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Polypiler.Core.Verification.Oracles;
using Polypiler.Core.Verification.Running;

namespace Polypiler.Catalog.Import;

/// <summary>One vector an extractor obtained.</summary>
/// <param name="Export">The export it calls.</param>
/// <param name="Input">The input bytes, exactly as the extractor gave them.</param>
/// <param name="Output">The expected output bytes, exactly as the extractor gave them.</param>
/// <param name="Origin">Where the expected value comes from.</param>
/// <param name="Reference">The run, file position or document it was taken from.</param>
public sealed record ImportedVector(string Export, ImmutableArray<byte> Input, ImmutableArray<byte> Output, VectorOrigin Origin, string Reference) {

  /// <summary>The input as upper-case hex, the key two vectors of one export are compared by.</summary>
  public string InputHex => Convert.ToHexString(this.Input.AsSpan());

  /// <summary>The output as upper-case hex.</summary>
  public string OutputHex => Convert.ToHexString(this.Output.AsSpan());

}

/// <summary>What one block of a descriptor asks an extractor for.</summary>
/// <param name="Entry">The entry.</param>
/// <param name="Block">The block.</param>
/// <param name="SourceFile">The entry's file on disk, read-only.</param>
/// <param name="TreeRoot">The root of the tree the import runs in: where the extractor scripts and <c>{root}</c> are.</param>
/// <param name="Runner">Runs the extractor's processes.</param>
public sealed record ExtractionRequest(FamilyEntry Entry, VectorBlock Block, string SourceFile, string TreeRoot, IExtractorRunner Runner);

/// <summary>The vectors of one block, or why there are none.</summary>
/// <param name="Vectors">The vectors in the order the extractor gave them; empty on failure.</param>
/// <param name="Provenance">How a vector file of these vectors records where they come from.</param>
/// <param name="Failure">Why the extraction failed, the second argument of <c>PLY0903</c>, or <see langword="null"/>.</param>
public sealed record ExtractionResult(ImmutableArray<ImportedVector> Vectors, VectorProvenance? Provenance, string? Failure) {

  /// <summary>A successful extraction.</summary>
  public static ExtractionResult Of(ImmutableArray<ImportedVector> vectors, VectorProvenance provenance) => new(vectors, provenance, null);

  /// <summary>A failed extraction.</summary>
  public static ExtractionResult Failed(string reason) => new([], null, reason);

}

/// <summary>Turns one vector block into vectors (#600).</summary>
public interface IVectorExtractor {

  /// <summary>The extractor's name in a descriptor.</summary>
  string Name { get; }

  /// <summary>Obtains the vectors of a block.</summary>
  /// <param name="request">The block and where it runs.</param>
  /// <returns>The vectors, or why there are none.</returns>
  ExtractionResult Extract(ExtractionRequest request);

}

/// <summary>How an extractor's process ended.</summary>
public enum ExtractorEnd {

  /// <summary>It exited by itself.</summary>
  Exited,

  /// <summary>It ran out of time and was killed.</summary>
  TimedOut,

  /// <summary>It could not run, or broke another limit.</summary>
  Failed

}

/// <summary>What one extractor process did.</summary>
/// <param name="End">How it ended.</param>
/// <param name="ExitCode">Its exit code when it exited.</param>
/// <param name="Stdout">Its standard output, as UTF-8.</param>
/// <param name="Stderr">Its standard error, as UTF-8.</param>
/// <param name="Problem">Why it failed to run, when <see cref="End"/> is <see cref="ExtractorEnd.Failed"/>.</param>
public sealed record ExtractorRun(ExtractorEnd End, int ExitCode, string Stdout, string Stderr, string? Problem = null) {

  /// <summary>The last non-empty line of standard error, or the empty string.</summary>
  public string LastError => this.Stderr.Split('\n').Select(line => line.Trim()).LastOrDefault(line => line.Length > 0) ?? "";

}

/// <summary>Runs the processes of the extractors: out of process, without network, within a time limit.</summary>
public interface IExtractorRunner {

  /// <summary>Runs one process.</summary>
  /// <param name="toolchain">The toolchain key whose executable runs.</param>
  /// <param name="arguments">The arguments.</param>
  /// <param name="timeout">The wall-time limit.</param>
  /// <returns>What it did.</returns>
  ExtractorRun Run(string toolchain, IReadOnlyList<string> arguments, TimeSpan timeout);

}

/// <summary>
/// Runs extractor processes through the cross-language runner of #44 as untrusted code: in the sandbox, which
/// shares no network namespace, with the default resource limits and the given wall time.
/// </summary>
/// <param name="runner">The cross-language runner.</param>
public sealed class SandboxedExtractorRunner(ICrossLanguageRunner runner) : IExtractorRunner {

  private readonly ICrossLanguageRunner _runner = runner ?? throw new ArgumentNullException(nameof(runner));

  /// <inheritdoc/>
  public ExtractorRun Run(string toolchain, IReadOnlyList<string> arguments, TimeSpan timeout) {
    var limits = new RunLimits(timeout, RunLimits.Default.MemoryBytes, RunLimits.Default.OutputBytes, RunLimits.Default.Processes);
    var plan = new RunPlan(new Dictionary<string, ReadOnlyMemory<byte>>(), [], new ProcessSpec(toolchain, arguments), limits, TrustLevel.Untrusted);
    var result = this._runner.RunAsync(plan).GetAwaiter().GetResult();
    var stdout = Encoding.UTF8.GetString(result.Stdout.Span);
    var stderr = Encoding.UTF8.GetString(result.Stderr.Span);
    return result.Outcome switch {
      RunOutcome.Completed => new(ExtractorEnd.Exited, result.ExitCode, stdout, stderr),
      RunOutcome.TimedOut => new(ExtractorEnd.TimedOut, -1, stdout, stderr),
      _ => new(ExtractorEnd.Failed, -1, stdout, stderr, result.Diagnostics.Count > 0 ? string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)) : result.Outcome.ToString())
    };
  }

}

/// <summary>What the extractors share.</summary>
internal static class Extractors {

  /// <summary>The wall-time limit of one extractor process.</summary>
  public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

  /// <summary>Why a process that did not exit with 0 failed, or <see langword="null"/> when it did.</summary>
  public static string? Failure(string name, ExtractorRun run) => run.End switch {
    ExtractorEnd.TimedOut => $"timed out after {(int)Timeout.TotalSeconds} s",
    ExtractorEnd.Failed => $"extractor '{name}' could not run: {run.Problem}",
    _ when run.ExitCode != 0 => $"extractor '{name}' exited with {run.ExitCode}" + (run.LastError.Length > 0 ? $": {run.LastError}" : ""),
    _ => null
  };

  /// <summary>Bytes from hex, or <see langword="null"/> when the text is not hex bytes.</summary>
  public static ImmutableArray<byte>? Hex(string? text) {
    if (text is null || text.Length % 2 != 0 || !text.All(char.IsAsciiHexDigit))
      return null;
    return [.. Convert.FromHexString(text)];
  }

}
