using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Recognize;

/// <summary>
/// What the flow of a function says of the values at the place a rule looks at. The host answers from its
/// analyses, as this module refers to none; every answer is of the exact value a type reads, and "not known"
/// wherever an analysis has nothing to say.
/// </summary>
public interface IRuleFacts {

  /// <summary>The least and the greatest value an integer can have here.</summary>
  /// <param name="value">The expression, of the statement the rule looks at.</param>
  /// <returns>The bounds, both included; <see langword="null"/> where nothing is known or the place is never reached.</returns>
  (BigInteger Min, BigInteger Max)? Range(IrExpr value);

  /// <summary>Whether an integer is a multiple of a number here, as its type reads it: with its sign, not modulo two to its width.</summary>
  /// <param name="value">The expression, of the statement the rule looks at.</param>
  /// <param name="divisor">The number, above 0.</param>
  /// <returns>Whether every value it can have is one.</returns>
  bool IsMultiple(IrExpr value, BigInteger divisor);

  /// <summary>What a comparison of two integers gives here.</summary>
  /// <param name="comparison">The comparison, of operands of the statement the rule looks at.</param>
  /// <returns>Its value; <see langword="null"/> where it may be either.</returns>
  bool? Decide(IrExpr comparison);

}
