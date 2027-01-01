using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Polypiler.Core.Frontends.X86;

/// <summary>
/// The CPU features that decide feature-gated protected32 encodings (#933), named as a manifest's <c>cpuFeatures</c>
/// names them. No feature is assumed: the set of a profile without an entry is <see cref="None"/>.
/// </summary>
[Flags]
public enum X86Features {
  /// <summary>No optional feature.</summary>
  None = 0,

  /// <summary><c>POPCNT</c> (CPUID.01H:ECX.POPCNT).</summary>
  Popcnt = 1,

  /// <summary><c>LZCNT</c> (CPUID.80000001H:ECX.ABM); without it <c>F3 0F BD</c> is <c>BSR</c>.</summary>
  Lzcnt = 2,

  /// <summary>BMI1: <c>TZCNT</c>, <c>ANDN</c>, <c>BEXTR</c>, <c>BLSI</c>, <c>BLSMSK</c>, <c>BLSR</c>; without it <c>F3 0F BC</c> is <c>BSF</c>.</summary>
  Bmi1 = 4,

  /// <summary>BMI2: <c>BZHI</c>, <c>PDEP</c>, <c>PEXT</c>, <c>RORX</c>, <c>SARX</c>, <c>SHLX</c>, <c>SHRX</c>, <c>MULX</c>.</summary>
  Bmi2 = 8,

  /// <summary><c>MOVBE</c>.</summary>
  Movbe = 16
}

/// <summary>A value or the error that prevented it.</summary>
/// <typeparam name="TValue">The value's type.</typeparam>
/// <typeparam name="TError">The error's type.</typeparam>
public readonly record struct Result<TValue, TError> {

  private Result(TValue value, TError? error, bool succeeded) => (this.Value, this.Error, this.Succeeded) = (value, error, succeeded);

  /// <summary>The value; meaningful when <see cref="Succeeded"/>.</summary>
  public TValue Value { get; }

  /// <summary>The error when the operation failed.</summary>
  public TError? Error { get; }

  /// <summary>Whether there is a value.</summary>
  public bool Succeeded { get; }

  /// <summary>A success.</summary>
  public static Result<TValue, TError> Success(TValue value) => new(value, default, true);

  /// <summary>A failure.</summary>
  public static Result<TValue, TError> Failure(TError error) => new(default!, error, false);

}

/// <summary>Reads <see cref="X86Features"/> from feature names.</summary>
public static class X86FeatureNames {

  private static readonly ImmutableArray<(string Name, X86Features Feature)> _names =
    [("popcnt", X86Features.Popcnt), ("lzcnt", X86Features.Lzcnt), ("bmi1", X86Features.Bmi1), ("bmi2", X86Features.Bmi2), ("movbe", X86Features.Movbe)];

  /// <summary>The known names, in the order the diagnostic lists them.</summary>
  public static IReadOnlyList<string> Known { get; } = [.. _names.Select(entry => entry.Name)];

  /// <summary>The name of one feature, as a manifest spells it.</summary>
  /// <param name="feature">A single feature.</param>
  /// <returns>The name, or <see langword="null"/> for <see cref="X86Features.None"/> or a combination.</returns>
  public static string? NameOf(X86Features feature) => _names.FirstOrDefault(entry => entry.Feature == feature).Name;

  extension(X86Features) {

    /// <summary>The feature set of a manifest's <c>cpuFeatures</c> names.</summary>
    /// <param name="names">The names; case-sensitive, as the manifest writes them.</param>
    /// <returns>The set, or <c>PLY3705</c> for the first unknown name.</returns>
    public static Result<X86Features, Diagnostic> Parse(IEnumerable<string> names) {
      ArgumentNullException.ThrowIfNull(names);
      var features = X86Features.None;
      foreach (var name in names) {
        var known = _names.FirstOrDefault(entry => entry.Name == name);
        if (known.Name is null)
          return Result<X86Features, Diagnostic>.Failure(Diagnostic.Create(X86Diagnostics.UnknownFeature, null, name ?? "", string.Join(", ", Known)));
        features |= known.Feature;
      }

      return Result<X86Features, Diagnostic>.Success(features);
    }

  }

}

/// <summary>The kind of repeat prefix of a string instruction.</summary>
public enum RepeatPrefix {
  /// <summary>No repeat prefix, or a prefix byte that does not repeat this instruction.</summary>
  None,

  /// <summary><c>F3</c> on <c>MOVS</c>, <c>STOS</c>, <c>LODS</c>.</summary>
  Rep,

  /// <summary><c>F3</c> on <c>CMPS</c>, <c>SCAS</c>.</summary>
  RepE,

  /// <summary><c>F2</c> on a string instruction.</summary>
  RepNE
}
