using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Passes;

/// <summary>
/// Takes the steps of variables out of the statement they stand in (#3537): <c>b[o++] = a[i++]</c> is the
/// store at <c>o</c> of the element at <c>i</c>, then a step of each, which Visual Basic .NET writes as
/// <c>o += 1</c> where a step inside an expression needs a helper. The reads and steps of a variable are
/// followed in the order they are evaluated: each read is of the variable plus what the steps before it
/// have added, and one step after the statement adds the sum. A step the statement begins with stands in
/// front of it. It is done only where nothing can see the difference.
/// </summary>
internal static class VisualBasicSplitSteps {

  /// <summary>The module with those steps taken out; a function without one is as it was.</summary>
  /// <param name="module">The module, legalized.</param>
  /// <returns>The module.</returns>
  public static IrModule Run(IrModule module)
    => module.Functions.Any(Holds) ? module with { Functions = [.. module.Functions.Select(function => Holds(function) ? Split(function) : function)] } : module;

  /// <summary>Whether a function steps a variable and has no handler that could read it after its statement threw.</summary>
  private static bool Holds(IrFunction function)
    => IrTree.Nodes(function.Body).Any(node => node is IrStep { Target: IrLocalRef }) && !IrBodies.Statements(function.Body).Any(statement => statement is IrTry or IrUsing);

  private static IrFunction Split(IrFunction function) => function with { Body = Block(function.Body, IrClosures.Captured(function.Body)) };

  private static IrBlock Block(IrBlock block, IReadOnlySet<IrLocal> captured) {
    var statements = new List<IrStmt>();
    foreach (var statement in block.Statements)
      if (statement is IrBlock inner)
        statements.Add(Block(inner, captured));
      else
        Statement(IrTree.With(statement, IrTree.Expressions(statement), [.. IrTree.Blocks(statement).Select(nested => Block(nested, captured))]), captured, statements);

    return block with { Statements = statements };
  }

  private static void Statement(IrStmt statement, IReadOnlySet<IrLocal> captured, List<IrStmt> into) {
    var after = new List<IrStmt>();
    if (Takes(statement))
      foreach (var local in IrTree.Expressions(statement).SelectMany(IrTree.Nodes).OfType<IrStep>().Select(step => step.Target).OfType<IrLocalRef>().Select(target => target.Local).Distinct().ToList()) {
        if (local.IsReference || captured.Contains(local) || Written(statement) == local)
          continue;

        var steps = new Steps(local);
        var expressions = IrTree.Expressions(statement).Select(expression => steps.Visit(expression, true)).ToList();
        // The branches and sections of a statement run after its expression, before anything that follows it.
        if (steps.Failed || steps.Sum != 0 && statement is IrIf or IrSwitch)
          continue;

        if (steps.Lead is { } lead)
          into.Add(new IrExprStmt(lead));
        if (steps.Sum != 0 && statement is not (IrReturn or IrThrow))
          after.Add(Step(local, steps.Sum));
        statement = IrTree.With(statement, expressions, IrTree.Blocks(statement));
      }

    into.Add(statement);
    into.AddRange(after);
  }

  /// <summary>Whether steps may leave a statement: one that evaluates its expressions once, and is not a step itself.</summary>
  private static bool Takes(IrStmt statement) => statement switch {
    IrExprStmt { Expression: IrStep { Target: IrLocalRef } } => false,
    IrDeclare or IrAssign or IrGlobalAssign or IrStore or IrFieldStore or IrExprStmt or IrWriteLine or IrReturn or IrThrow or IrIf or IrSwitch => true,
    _ => false
  };

  /// <summary>The variable a statement writes besides the steps in it.</summary>
  private static IrLocal? Written(IrStmt statement) => statement switch {
    IrDeclare declare => declare.Local,
    IrAssign assign => assign.Local,
    _ => null
  };

  private static IrStmt Step(IrLocal local, int sum) => sum is 1 or -1
    ? new IrExprStmt(new IrStep(new IrLocalRef(local), sum > 0, true, false))
    : new IrAssign(local, Moved(local, sum));

  private static IrBinary Moved(IrLocal local, int by) => new(by > 0 ? IrBinaryOp.Add : IrBinaryOp.Subtract, new IrLocalRef(local), new IrConst(local.Type, by > 0 ? by : -by));

  /// <summary>
  /// The reads and steps of one variable in a statement, met in the order they are evaluated. No lambda
  /// names the variable, as none captures it, and a reference to it is nothing Visual Basic can express.
  /// </summary>
  private sealed class Steps(IrLocal local) {

    private bool _met;

    /// <summary>What the steps met so far have added, without <see cref="Lead"/>.</summary>
    public int Sum { get; private set; }

    /// <summary>The step to run before the statement: the first the statement evaluates of the variable, when it gives the new value.</summary>
    public IrStep? Lead { get; private set; }

    /// <summary>Whether a step has to stay: it is not always evaluated, it traps, or something reads the variable another way.</summary>
    public bool Failed { get; private set; }

    public IrExpr Visit(IrExpr expression, bool isAlways) {
      switch (expression) {
        case IrLocalRef reference when reference.Local == local:
          return this.Read(reference);
        case IrStep { Target: IrLocalRef target } step when target.Local == local:
          return this.Stepped(step, target, isAlways);
        case IrBind bind when bind.Local == local:
          this.Failed = true;
          return expression;
        case IrConditional choice:
          return IrTree.With(choice, [this.Visit(choice.Condition, isAlways), this.Visit(choice.WhenTrue, false), this.Visit(choice.WhenFalse, false)]);
        case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } binary:
          return IrTree.With(binary, [this.Visit(binary.Left, isAlways), this.Visit(binary.Right, false)]);
        case IrCoalesce coalesce:
          return IrTree.With(coalesce, [this.Visit(coalesce.Value, isAlways), this.Visit(coalesce.Fallback, false)]);
        default:
          var operands = IrTree.Operands(expression);
          return operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(operand => this.Visit(operand, isAlways))]);
      }
    }

    /// <summary>A read: of the variable, and of what the steps before it have added, which is an operation of the integers of 32 and 64 bits alone.</summary>
    private IrExpr Read(IrLocalRef reference) {
      this._met = true;
      if (this.Sum == 0)
        return reference;

      this.Failed |= local.Type.Kind is not (IrTypeKind.I32 or IrTypeKind.U32 or IrTypeKind.I64 or IrTypeKind.U64);
      return Moved(local, this.Sum);
    }

    private IrExpr Stepped(IrStep step, IrLocalRef target, bool isAlways) {
      this.Failed |= !isAlways || step.Trap;
      if (!this._met && !step.Postfix) {
        this._met = true;
        this.Lead = step;
        return target;
      }

      if (step.Postfix) {
        var before = this.Read(target);
        this.Sum += step.Increment ? 1 : -1;
        return before;
      }

      this.Sum += step.Increment ? 1 : -1;
      return this.Read(target);
    }

  }

}
