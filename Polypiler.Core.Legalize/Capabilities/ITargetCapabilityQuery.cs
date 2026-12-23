using System.Collections.Generic;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Cost;

namespace Polypiler.Core.Legalize.Capabilities;

/// <summary>
/// The answer of a target profile for one operation at its types (ADR 0302): whether the profile cannot
/// write it in any form, computes it natively, or computes it through a helper or a sequence.
/// </summary>
public enum CapabilityLevel {

  /// <summary>No form of the profile computes the operation: the backend refuses it however it is written.</summary>
  Unrepresentable,

  /// <summary>A form of the target's language or ISA computes the operation directly.</summary>
  Native,

  /// <summary>A helper of the IR library or a sequence of other operations computes the operation.</summary>
  Legalizable

}

/// <summary>
/// The one query a pass asks about what a target profile can do with an operation (ADR 0302): the
/// legality levels Representable, Native, Legalizable and Observable, and Profitable through the
/// profile's cost model. An operation is asked with its operands as the pass has them; an operand that
/// is not a constant counts as a parameter of its type.
/// </summary>
public interface ITargetCapabilityQuery {

  /// <summary>The level of an operation; an expression that is no intrinsic or binary operation is <see cref="CapabilityLevel.Native"/>.</summary>
  /// <param name="operation">The operation.</param>
  /// <returns>Its level.</returns>
  CapabilityLevel Level(IrExpr operation);

  /// <summary>Whether the profile can express the operation in any form.</summary>
  /// <param name="operation">The operation.</param>
  /// <returns><see langword="true"/> unless the level is <see cref="CapabilityLevel.Unrepresentable"/>.</returns>
  bool Representable(IrExpr operation);

  /// <summary>Whether a form of the target's language or ISA computes the operation directly.</summary>
  /// <param name="operation">The operation.</param>
  /// <returns><see langword="true"/> when the level is <see cref="CapabilityLevel.Native"/>.</returns>
  bool Native(IrExpr operation);

  /// <summary>
  /// The helper or the sequence that computes the operation where the profile has no native form: the
  /// name of the helper in its library, or <see cref="Sequence"/>; <see langword="null"/> when the
  /// operation is native or not representable.
  /// </summary>
  /// <param name="operation">The operation.</param>
  /// <returns>The name, or <see langword="null"/>.</returns>
  string? Legalizable(IrExpr operation);

  /// <summary>
  /// Whether the form the profile computes the operation in keeps every effect the compatibility
  /// contract observes: the volatile accesses, the traps and the writes of the operation.
  /// </summary>
  /// <param name="operation">The operation.</param>
  /// <returns><see langword="true"/> when the form keeps them; <see langword="false"/> for an operation that is not representable.</returns>
  bool Observable(IrExpr operation);

  /// <summary>The profile's cost model, which answers Profitable; <see langword="null"/> for a profile without a cost profile.</summary>
  ICostModel? Costs { get; }

  /// <summary>The name <see cref="Legalizable"/> gives an operation that other operations of the IR compute in place.</summary>
  public const string Sequence = "sequence";

}

/// <summary>Profitable, asked through the query: the cost model's decision among proven-equal forms.</summary>
public static class TargetCapabilityQueries {

  /// <summary>The cheapest of several forms under an objective; <see langword="null"/> when the profile has no cost profile.</summary>
  /// <param name="query">The query of the profile.</param>
  /// <param name="alternatives">The forms, at least one, each legal and feasible.</param>
  /// <param name="objective">What to minimise.</param>
  /// <returns>The decision, or <see langword="null"/>.</returns>
  public static Decision? Profitable(this ITargetCapabilityQuery query, IReadOnlyList<Alternative> alternatives, Objective objective)
    => query is null ? throw new System.ArgumentNullException(nameof(query)) : query.Costs?.Choose(alternatives, objective);

}
