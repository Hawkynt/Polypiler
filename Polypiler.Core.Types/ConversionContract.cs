namespace Polypiler.Core.Types;

/// <summary>How much of a value a conversion keeps.</summary>
public enum Exactness {

  /// <summary>Every value converts to the one value it equals.</summary>
  Exact,

  /// <summary>Every value converts, to a nearest value under a rounding rule.</summary>
  Rounded,

  /// <summary>Every value converts, but distinct values may become one (truncation, wrapping).</summary>
  Lossy,

  /// <summary>Some values have no image: the conversion traps or is undefined on them.</summary>
  Partial

}

/// <summary>
/// A registered conversion between two types (#133). No conversion exists between two types unless a
/// contract says so: equal storage sizes never imply one.
/// </summary>
/// <param name="From">The type converted from.</param>
/// <param name="To">The type converted to.</param>
/// <param name="Exactness">How much of a value it keeps.</param>
/// <param name="Opcode">The operation that performs it, such as <c>ZeroExtend</c>.</param>
public sealed record ConversionContract(TypeId From, TypeId To, Exactness Exactness, string Opcode);
