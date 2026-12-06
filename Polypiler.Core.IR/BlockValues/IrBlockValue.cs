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
public sealed record IrBlockValue(IrBlock Body, IrExpr Value) : IrExpr(Value.Type);
