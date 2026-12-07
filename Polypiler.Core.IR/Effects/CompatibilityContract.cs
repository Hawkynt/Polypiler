using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>One kind of observable behaviour a translation may keep (PRD §17.2, ADR 0014).</summary>
public enum CompatibilityDimension {

  /// <summary>The return values and the output of the program.</summary>
  Results,

  /// <summary>The exceptions and traps the language defines: their kind and their order.</summary>
  Traps,

  /// <summary>The contents of memory where an effect can observe them: a call, a host operation, a trap.</summary>
  MemoryAtEffects,

  /// <summary>The effects on the world outside the program (ADR 0012's resources) and their order.</summary>
  ExternalEffects,

  /// <summary>The width of every memory access: a byte store stays a byte store, two of them are not merged into one.</summary>
  AccessWidths,

  /// <summary>The timing of the instructions.</summary>
  Timing,

  /// <summary>Floating-point results, within the tolerance ADR 0005 grants an operation.</summary>
  FloatingPoint

}

/// <summary>How much of the observable behaviour a translation keeps (ADR 0014).</summary>
public enum CompatibilityLevel {

  /// <summary>What the source language defines: results, traps, memory at effect points, external effects, floating point.</summary>
  Semantic,

  /// <summary>The semantic dimensions, and the width of every memory access.</summary>
  Hardware,

  /// <summary>The hardware dimensions, and the timing of the instructions; reserved.</summary>
  Timing

}

/// <summary>
/// Which observable behaviour a translation keeps (PRD §17.1, ADR 0014): the dimensions a level keeps,
/// which a rewrite that changes one of them consults before it applies.
/// </summary>
/// <param name="Level">The level.</param>
public sealed record CompatibilityContract(CompatibilityLevel Level) {

  /// <summary>The source language's behaviour, the default.</summary>
  public static CompatibilityContract Semantic { get; } = new(CompatibilityLevel.Semantic);

  /// <summary>The source language's behaviour and the width of every memory access.</summary>
  public static CompatibilityContract Hardware { get; } = new(CompatibilityLevel.Hardware);

  /// <summary>Everything, the timing of the instructions included; reserved.</summary>
  public static CompatibilityContract Timing { get; } = new(CompatibilityLevel.Timing);

  /// <summary>The contract when nothing else is said: <see cref="Semantic"/>.</summary>
  public static CompatibilityContract Default => Semantic;

  /// <summary>The names of the levels, from the loosest to the strictest.</summary>
  public static IReadOnlyList<string> Names { get; } = [.. Enum.GetValues<CompatibilityLevel>().Select(level => Of(level).Name)];

  /// <summary>The contract of a level.</summary>
  /// <param name="level">The level.</param>
  /// <returns>Its contract.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The level is none of <see cref="CompatibilityLevel"/>.</exception>
  public static CompatibilityContract Of(CompatibilityLevel level) => level switch {
    CompatibilityLevel.Semantic => Semantic,
    CompatibilityLevel.Hardware => Hardware,
    CompatibilityLevel.Timing => Timing,
    _ => throw new ArgumentOutOfRangeException(nameof(level), level, "no compatibility level")
  };

  /// <summary>The contract of a level by its name.</summary>
  /// <param name="name">The name, in lower case: <c>semantic</c>, <c>hardware</c> or <c>timing</c>.</param>
  /// <returns>The contract, or <see langword="null"/> for a name of no level.</returns>
  public static CompatibilityContract? Named(string name) => Enum.GetValues<CompatibilityLevel>().Select(Of).FirstOrDefault(contract => contract.Name == name);

  /// <summary>What a dimension keeps, in words, as a note of a refused rewrite says it.</summary>
  /// <param name="dimension">The dimension.</param>
  /// <returns>The words.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The dimension is none of <see cref="CompatibilityDimension"/>.</exception>
  public static string Describe(CompatibilityDimension dimension) => dimension switch {
    CompatibilityDimension.Results => "the return values and the output",
    CompatibilityDimension.Traps => "the kind and the order of every trap",
    CompatibilityDimension.MemoryAtEffects => "the contents of memory at every effect",
    CompatibilityDimension.ExternalEffects => "every external effect and its order",
    CompatibilityDimension.AccessWidths => "the width of every memory access",
    CompatibilityDimension.Timing => "the timing of every instruction",
    CompatibilityDimension.FloatingPoint => "floating-point results within their tolerance",
    _ => throw new ArgumentOutOfRangeException(nameof(dimension), dimension, "no compatibility dimension")
  };

  /// <summary>The name of a dimension, as the manifest records it: the dimension in camel case.</summary>
  /// <param name="dimension">The dimension.</param>
  /// <returns>Its name.</returns>
  public static string NameOf(CompatibilityDimension dimension) {
    var name = dimension.ToString();
    return char.ToLowerInvariant(name[0]) + name[1..];
  }

  /// <summary>
  /// The floating-point profile of ADR 0005 that <see cref="CompatibilityDimension.FloatingPoint"/> keeps
  /// results to: <see cref="FloatMode.Accurate"/> unless said, <see cref="FloatMode.Strict"/> bit for bit.
  /// </summary>
  public FloatMode Float { get; init; } = FloatMode.Accurate;

  /// <summary>The name of the level, as <c>--compat</c> takes it.</summary>
  public string Name => this.Level.ToString().ToLowerInvariant();

  /// <summary>Whether the level is named but not yet available: no part of the pipeline can keep the timing of instructions.</summary>
  public bool IsReserved => this.Level == CompatibilityLevel.Timing;

  /// <summary>Whether the contract keeps a dimension: a rewrite that changes it does not apply.</summary>
  /// <param name="dimension">The dimension.</param>
  /// <returns><see langword="true"/> when the dimension is kept.</returns>
  public bool Keeps(CompatibilityDimension dimension) => dimension switch {
    CompatibilityDimension.AccessWidths => this.Level >= CompatibilityLevel.Hardware,
    CompatibilityDimension.Timing => this.Level >= CompatibilityLevel.Timing,
    _ => true
  };

  /// <summary>The dimensions the contract keeps, in their order.</summary>
  public IReadOnlyList<CompatibilityDimension> Kept => [.. Enum.GetValues<CompatibilityDimension>().Where(this.Keeps)];

  /// <inheritdoc/>
  public override string ToString() => this.Name;

}
