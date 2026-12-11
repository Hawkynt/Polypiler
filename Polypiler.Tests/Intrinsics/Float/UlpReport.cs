using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Polypiler.Tests.Intrinsics.Float;

/// <summary>A special record whose result an implementation got wrong.</summary>
/// <param name="Record">The record.</param>
/// <param name="Actual">The bits the implementation returned.</param>
internal sealed record SpecialFailure(VectorRecord Record, ulong Actual) {

  /// <summary>The failure as a message shows it.</summary>
  public override string ToString()
    => $"{this.Record}: expected 0x{this.Record.Result.ToString("X", CultureInfo.InvariantCulture)} ({this.Record.Class}), got 0x{this.Actual.ToString("X", CultureInfo.InvariantCulture)}";

}

/// <summary>What <see cref="UlpHarness.Measure(VectorFile, System.Func{ulong[], ulong})"/> found for one implementation on one vector file.</summary>
/// <param name="File">The file name, such as <c>sin.f64.txt</c>.</param>
/// <param name="Count">The records measured.</param>
/// <param name="MaxErrorUlp">The largest reference error over the inexact records, in ULP; infinite for a NaN or an infinity where a finite value is exact.</param>
/// <param name="WorstInput">The record of that error, or <see langword="null"/> when no inexact record was measured.</param>
/// <param name="WorstActual">The bits the implementation returned there.</param>
/// <param name="MisroundedCount">The inexact records whose result is not the correctly rounded one.</param>
/// <param name="SpecialFailures">The special records, compared by bits, whose result differs.</param>
/// <param name="Groups">The records per class of input: core, domain, special, edge, reduction, worst.</param>
internal sealed record UlpReport(
  string File,
  int Count,
  double MaxErrorUlp,
  VectorRecord? WorstInput,
  ulong WorstActual,
  int MisroundedCount,
  IReadOnlyList<SpecialFailure> SpecialFailures,
  IReadOnlyDictionary<string, int> Groups) {

  /// <summary>Whether a special record of the first operand <paramref name="input"/> failed.</summary>
  public bool HasSpecialFailure(ulong input) => this.SpecialFailures.Any(failure => failure.Record.Operands[0] == input);

  /// <summary>The report in one line, as the PR and a failure message show it.</summary>
  public override string ToString() {
    var worst = this.WorstInput is { } record ? $" at {record.Input} (got 0x{this.WorstActual.ToString("X", CultureInfo.InvariantCulture)})" : string.Empty;
    return $"{this.File}: {this.Count} records, max {this.MaxErrorUlp.ToString("G6", CultureInfo.InvariantCulture)} ULP{worst}, {this.MisroundedCount} misrounded, {this.SpecialFailures.Count} special failures";
  }

}
