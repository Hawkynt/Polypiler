using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The object a function that was a method runs on, where a call may give it none (#4471). C# evaluates the arguments
/// of <c>o.M(ref x)</c>, finds that <c>o</c> is <see langword="null"/> and does nothing of <c>M</c> (ECMA-334, 12.8.10.2);
/// a function starts and traps where it reads the object. The two are alike where that is the first thing it does, as in
/// a range coder; any other function tests the object first.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>What running a part of a function does before the function has read a field of its object.</summary>
  private enum Start {

    /// <summary>Nothing anybody sees, and no field of the object is read yet.</summary>
    Nothing,

    /// <summary>It reads a field of the object, which traps without one, and does nothing anybody sees before.</summary>
    ReadsObject,

    /// <summary>Something else, or it cannot be told.</summary>
    Other
  }

  /// <summary>The function as it is where a missing object traps in front of all it does, else with a test for one.</summary>
  private static IrFunction TrappingForNull(IrFunction function, IrLocal receiver) {
    if (StartOf(function.Body, receiver) == Start.ReadsObject)
      return function;

    var exception = IrExceptionClass.NullReferenceException;
    var thrown = new IrThrow(new IrNew(IrType.Object(exception), IrExceptionClass.Constructor(exception, 0), []));
    var test = new IrIf(new IrReferenceEquals(new IrLocalRef(receiver), new IrNull(receiver.Type)), new IrBlock([thrown]), null);
    return function with { Body = new IrBlock([test, .. function.Body.Statements]) };
  }

  /// <summary>How a statement starts. The rest of a block is looked at as long as what stands before does nothing.</summary>
  private static Start StartOf(IrStmt? statement, IrLocal receiver) => statement switch {
    null => Start.Nothing,
    IrBlock block => block.Statements.Select(inner => StartOf(inner, receiver)).FirstOrDefault(start => start != Start.Nothing),
    IrDeclare declaration => declaration.Initializer is { } initial ? StartOf(initial, receiver) : Start.Nothing,
    IrAssign assignment => StartOf(assignment.Value, receiver),
    IrFieldStore store when IsReceiver(store.Target, receiver) => StartOf(store.Value, receiver) == Start.Other ? Start.Other : Start.ReadsObject,
    IrRefStore store => StartOf(store.Value, receiver) == Start.ReadsObject ? Start.ReadsObject : Start.Other,
    IrExprStmt { Expression: var effect } => StartOf(effect, receiver),
    IrReturn { Value: { } value } => StartOf(value, receiver) == Start.ReadsObject ? Start.ReadsObject : Start.Other,
    IrIf choice => StartOf(choice.Condition, receiver) switch {
      Start.Nothing when StartOf(choice.Then, receiver) is var then && StartOf(choice.Else, receiver) == then => then,
      Start.ReadsObject => Start.ReadsObject,
      _ => Start.Other
    },
    _ => Start.Other
  };

  /// <summary>How an expression starts: its operands in the order they are evaluated, as far as each is evaluated always.</summary>
  private static Start StartOf(IrExpr expression, IrLocal receiver) {
    if (expression is IrRefLoad || IrPurity.IsTrapFree(expression))
      return Start.Nothing;

    // A target may read the place of a reference only where the reference is used.
    if (expression is IrRef)
      return Start.Other;

    var operands = expression is IrConditional or IrCoalesce ? IrPurity.Operands(expression).Take(1) : IrPurity.Operands(expression);
    var start = operands.Select(operand => StartOf(operand, receiver)).FirstOrDefault(found => found != Start.Nothing);
    return start != Start.Nothing ? start
      : expression is IrFieldLoad load && IsReceiver(load.Target, receiver) ? Start.ReadsObject
      : expression is IrBinary or IrUnary or IrConvert && IrPurity.IsTrapFreeNode(expression) ? Start.Nothing
      : Start.Other;
  }

  /// <summary>Whether an expression is the object the function runs on.</summary>
  private static bool IsReceiver(IrExpr expression, IrLocal receiver) => expression is IrLocalRef { Local: var local } && ReferenceEquals(local, receiver);

}
