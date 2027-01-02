using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// An expression that runs statements and then yields a value (#1994): a step of a variable used as a
/// value, Python's <c>:=</c>, the comma operator, a block that ends in a value. <see cref="Body"/> runs
/// where the expression is evaluated, and only there - under <c>&amp;&amp;</c>, <c>||</c> or <c>?:</c>
/// only when the source evaluates that operand - then <see cref="Value"/> is evaluated in the scope of
/// the body's declarations and is the value of the expression. The body leaves only by its end or by an
/// exception: it holds no <see cref="IrReturn"/>, no yield and no <see cref="IrBreak"/> or
/// <see cref="IrContinue"/> of a loop outside it.
/// </summary>
/// <param name="Body">The statements, run first.</param>
/// <param name="Value">The value, evaluated after them.</param>
public sealed record IrBlockValue(IrBlock Body, IrExpr Value) : IrExpr(Value.Type) {

  /// <summary>
  /// Whether a statement leaves a block value's body other than by its end: a return, a yield, or a
  /// break or continue of no loop or switch inside the statement. A lambda in it is no part of it.
  /// </summary>
  /// <param name="statement">A statement of the body.</param>
  /// <returns><see langword="true"/> when the body may not hold it.</returns>
  public static bool Leaves(IrStmt statement) => Leaves(statement, false, false);

  private static bool Leaves(IrStmt statement, bool inLoop, bool inBreakable) => statement switch {
    IrReturn or IrYield or IrYieldBreak or IrYieldFrom => true,
    IrBreak => !inBreakable,
    IrContinue => !inLoop,
    IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence => IrTree.Blocks(statement).Any(block => block.Statements.Any(inner => Leaves(inner, true, true))),
    IrSwitch => IrTree.Blocks(statement).Any(block => block.Statements.Any(inner => Leaves(inner, inLoop, true))),
    _ => IrTree.Blocks(statement).Any(block => block.Statements.Any(inner => Leaves(inner, inLoop, inBreakable)))
  };
}
