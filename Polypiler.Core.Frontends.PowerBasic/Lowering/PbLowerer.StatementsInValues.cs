using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// Statements inside a value (#4198): an arm of <c>IF(c, a, b)</c>, and with it the right side of <c>ANDALSO</c>
/// and <c>ORELSE</c>, that passes a temporary by reference needs statements only where the arm is evaluated, after
/// what stands before it in the statement. The lowering writes them as an <see cref="IrBlockValue"/>; when a
/// function is complete they become statements in front of the one that holds them, which every target writes: the
/// choice an <c>IF</c>, each operand evaluated before it a temporary, so that everything runs in the order of the
/// source, as pbc runs it.
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>A value with the statements it needs before it, the value alone when it needs none.</summary>
  private static IrExpr After(List<IrStmt> statements, IrExpr value) => statements.Count == 0 ? value : new IrBlockValue(new IrBlock(statements), value);

  private static bool HoldsStatements(IrExpr expression) => IrTree.Nodes(expression).Any(node => node is IrBlockValue);

  /// <summary>Writes the statements inside the values of a function's body in front of the statements that hold them.</summary>
  private sealed class PbStatementsInValues(PbScope scope) {

    public IrBlock Block(IrBlock block) {
      var into = new List<IrStmt>();
      foreach (var statement in block.Statements)
        this.Statement(statement, into);
      return block with { Statements = into };
    }

    private void Statement(IrStmt statement, List<IrStmt> into) {
      if (statement is IrBlock block) {
        into.Add(this.Block(block));
        return;
      }

      var blocks = IrTree.Blocks(statement).Select(this.Block).ToList();
      var expressions = IrTree.Expressions(statement);
      if (expressions.Any(HoldsStatements))
        switch (statement) {
          case IrWhile loop:
            into.Add(new IrWhile(Truth(true), new IrBlock([.. this.Tested(loop.Condition), .. blocks[0].Statements])));
            return;
          case IrDoWhile loop:
            this.PostTested(loop, blocks[0], into);
            return;
          default:
            expressions = this.InOrder(expressions, into);
            break;
        }

      into.Add(IrTree.With(statement, expressions, blocks));
    }

    /// <summary>A loop's condition evaluated inside it, and the way out where it no longer holds.</summary>
    private List<IrStmt> Tested(IrExpr condition) {
      var test = new List<IrStmt>();
      var holds = this.Value(condition, test);
      test.Add(new IrIf(Not(holds), new IrBlock([new IrBreak()]), null));
      return test;
    }

    /// <summary>
    /// A loop tested after its body. An <c>ITERATE</c> in the body goes to the test, statements included, so a loop
    /// that has one tests at its start, but for the first pass.
    /// </summary>
    private void PostTested(IrDoWhile loop, IrBlock body, List<IrStmt> into) {
      if (!Continues(body)) {
        var after = new List<IrStmt>();
        var condition = this.Value(loop.Condition, after);
        into.Add(new IrDoWhile(new IrBlock([.. body.Statements, .. after]), condition));
        return;
      }

      var started = scope.Temporary(IrType.Bool);
      into.Add(new IrAssign(started, Truth(false)));
      into.Add(new IrWhile(Truth(true), new IrBlock([
        new IrIf(new IrLocalRef(started), new IrBlock(this.Tested(loop.Condition)), null),
        new IrAssign(started, Truth(true)),
        .. body.Statements
      ])));
    }

    private static bool Continues(IrStmt statement)
      => statement is IrContinue || (statement is IrBlock block ? block.Statements : IrTree.Blocks(statement).SelectMany(nested => nested.Statements)).Any(Continues);

    /// <summary>An expression without statements inside it, after those it held.</summary>
    private IrExpr Value(IrExpr expression, List<IrStmt> into) {
      if (!HoldsStatements(expression))
        return expression;

      switch (expression) {
        case IrBlockValue block:
          foreach (var statement in block.Body.Statements)
            this.Statement(statement, into);
          return this.Value(block.Value, into);
        case IrConditional choice when HoldsStatements(choice.WhenTrue) || HoldsStatements(choice.WhenFalse): {
          var condition = this.Value(choice.Condition, into);
          var result = scope.Temporary(choice.Type);
          into.Add(new IrIf(condition, this.Assigned(result, choice.WhenTrue), this.Assigned(result, choice.WhenFalse)));
          return new IrLocalRef(result);
        }

        case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } logical when HoldsStatements(logical.Right): {
          var result = scope.Temporary(IrType.Bool);
          into.Add(new IrAssign(result, this.Value(logical.Left, into)));
          var known = new IrLocalRef(result);
          into.Add(new IrIf(logical.Op == IrBinaryOp.LogicalAnd ? known : Not(known), this.Assigned(result, logical.Right), null));
          return known;
        }

        default:
          return IrTree.With(expression, this.InOrder(IrTree.Operands(expression), into));
      }
    }

    private IrBlock Assigned(IrLocal result, IrExpr value) {
      var into = new List<IrStmt>();
      var assigned = this.Value(value, into);
      into.Add(new IrAssign(result, assigned));
      return new IrBlock(into);
    }

    /// <summary>Operands evaluated in their order: those before the last that needs statements are held in temporaries.</summary>
    private List<IrExpr> InOrder(IReadOnlyList<IrExpr> operands, List<IrStmt> into) {
      var last = operands.Count - 1;
      while (!HoldsStatements(operands[last]))
        --last;
      return [.. operands.Select((operand, index) => index < last ? this.Held(this.Value(operand, into), into) : this.Value(operand, into))];
    }

    /// <summary>
    /// A value as it is now, whatever the statements after it write. An array is one place throughout, and of an
    /// argument passed by reference only the subscript is held.
    /// </summary>
    private IrExpr Held(IrExpr value, List<IrStmt> into) {
      switch (value) {
        case IrConst or IrStrConst:
          return value;
        case IrRef { Place: var place }:
          return new IrRef(IrTree.With(place, [.. IrTree.Operands(place).Select(operand => this.Held(operand, into))]));
        case { Type.IsArray: true }:
          return value;
      }

      var held = scope.Temporary(value.Type);
      into.Add(new IrAssign(held, value));
      return new IrLocalRef(held);
    }
  }
}
