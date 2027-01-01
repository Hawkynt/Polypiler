using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// perl's <c>foreach</c> aliasing (#1997 step 3, ADR 0013): the loop variable is the element itself, so
/// <c>$_ *= 2 for @a</c> doubles the elements of <c>@a</c>. The loop variable becomes a reference local
/// bound to the element at the start of each pass, and every read and write of it goes through the
/// reference. A body that uses the variable in a way a reference has no form for - a step whose value is
/// used, a closure that captures it - keeps the copy written back at the end of the pass.
/// </summary>
internal sealed partial class PerlLowerer {

  /// <summary>The binding of the loop variable to its element and the body through it, or <see langword="null"/> where the body needs the copy.</summary>
  private (IrDeclare Declaration, IrBlock Body)? Aliased(IrLocal variable, IrExpr element, IrBlock body) {
    var reference = new IrLocal(variable.Name, variable.Type) { Mode = IrLocalMode.Ref };
    var rewritten = new Alias(variable, reference).Block(body);
    if (rewritten is null)
      return null;

    var at = this._locals.IndexOf(variable);
    this._locals[at] = reference;
    return (new IrDeclare(reference, new IrRef(element)), rewritten);
  }

  /// <summary>Rewrites the reads and writes of a variable into reads and writes through a reference; <see langword="null"/> where one has no such form.</summary>
  private sealed class Alias(IrLocal variable, IrLocal reference) {

    public IrBlock? Block(IrBlock block) {
      var statements = new List<IrStmt>();
      foreach (var statement in block.Statements) {
        if (this.Statement(statement) is not { } rewritten)
          return null;

        statements.Add(rewritten);
      }

      return new IrBlock(statements);
    }

    private IrStmt? Statement(IrStmt statement) {
      switch (statement) {
        case IrAssign assign when assign.Local == variable:
          return this.Expression(assign.Value) is { } value ? new IrRefStore(reference, value) : null;
        case IrDeclare declare when declare.Local == variable:
          return null;
        case IrExprStmt { Expression: IrStep { Target: IrLocalRef target } step } when target.Local == variable:
          return Stepped(step);
        case IrBlock block:
          return this.Block(block);
      }

      var expressions = new List<IrExpr>();
      foreach (var expression in IrTree.Expressions(statement)) {
        if (this.Expression(expression) is not { } rewritten)
          return null;

        expressions.Add(rewritten);
      }

      var blocks = new List<IrBlock>();
      foreach (var inner in IrTree.Blocks(statement)) {
        if (this.Block(inner) is not { } rewritten)
          return null;

        blocks.Add(rewritten);
      }

      return IrTree.With(statement, expressions, blocks);
    }

    /// <summary>A step of the variable as a statement: the value through the reference plus or minus one, written back through it.</summary>
    private IrStmt? Stepped(IrStep step) {
      var type = variable.Type;
      if (!(type.IsInteger && type.Bits >= 32) && type != IrType.F64)
        return null;

      var op = (step.Increment, step.Trap && type.IsInteger) switch {
        (true, true) => IrBinaryOp.AddChecked,
        (true, false) => IrBinaryOp.Add,
        (false, true) => IrBinaryOp.SubtractChecked,
        _ => IrBinaryOp.Subtract
      };
      return new IrRefStore(reference, new IrBinary(op, new IrRefLoad(reference), new IrConst(type, type.IsInteger ? 1 : System.BitConverter.DoubleToInt64Bits(1.0))));
    }

    private IrExpr? Expression(IrExpr expression) {
      switch (expression) {
        case IrLocalRef local when local.Local == variable:
          return new IrRefLoad(reference);
        case IrStep { Target: IrLocalRef target } when target.Local == variable:
        case IrBind bind when bind.Local == variable:
        case IrLambda lambda when lambda.Captures.Contains(variable):
          return null;
        case IrLambda:
          return expression;
      }

      var operands = IrTree.Operands(expression);
      if (operands.Count == 0)
        return expression;

      var rewritten = new List<IrExpr>();
      foreach (var operand in operands) {
        if (this.Expression(operand) is not { } done)
          return null;

        rewritten.Add(done);
      }

      return IrTree.With(expression, rewritten);
    }

  }

}
