using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

public static partial class JvmEmitter {

  /// <summary>
  /// The module with every statement inside an expression in front of its statement or in a lambda called where it
  /// stands. A function that awaits in such a statement keeps it, as no lambda may await, and is refused for it (<c>PLY0102</c>).
  /// </summary>
  private static IrModule LowerBlockValues(IrModule module) => module with {
    Functions = [.. module.Functions.Select(function => {
      var front = IrBlockValues.Lower(function, IrBlockValueForms.None);
      return IrTree.Nodes(front.Body).OfType<IrBlockValue>().Any(block => IrTree.Nodes(block).OfType<IrAwait>().Any())
        ? front
        : IrBlockValues.Lower(function, IrBlockValueForms.Lambda);
    })]
  };

  /// <summary>
  /// Whether the call of a lambda is written in place (#2953), its statements in the method that holds the call:
  /// a lambda without parameters called where it is made, which ends only at the end of its body. Legalization
  /// makes one of every statement inside an expression that does not run first (<see cref="IrBlockValues"/>).
  /// </summary>
  private static bool RunsInPlace(IrInvoke invoke) {
    if (invoke.Callee is not IrLambda { Parameters.Count: 0 } lambda)
      return false;

    var statements = lambda.Body.Statements;
    var ends = statements is [.., IrReturn];
    return (ends || lambda.ReturnType.Representation == IrType.Void) && !statements.SkipLast(ends ? 1 : 0).Any(Leaves);
  }

  /// <summary>Whether a statement ends the function it stands in, or yields for it.</summary>
  private static bool Leaves(IrStmt statement) => statement is IrReturn or IrYield or IrYieldBreak or IrYieldFrom || Nested(statement).Any(Leaves);

  /// <summary>
  /// Whether operands must not wait on the operand stack while a statement runs: a handler starts with an empty
  /// stack (JVMS 2.10), and HotSpot replaces a running loop by compiled code only where the stack is empty.
  /// </summary>
  private static bool NeedsEmptyStack(IrStmt statement)
    => statement is IrTry or IrUsing or IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence || Nested(statement).Any(NeedsEmptyStack);

  internal static IEnumerable<IrStmt> Nested(IrStmt statement)
    => statement is IrBlock block ? block.Statements : IrTree.Blocks(statement).SelectMany(nested => nested.Statements);

  /// <summary>What the lambdas written in place bring into the method that holds them.</summary>
  private sealed class MethodVariables {

    /// <summary>The locals those lambdas declare, which take slots of the method.</summary>
    public List<IrLocal> InPlace { get; } = [];

    /// <summary>The variables a closure of the method captures, which live in cells; what only a lambda in place names does not.</summary>
    public HashSet<IrLocal> Captured { get; } = [];

    public MethodVariables(IrStmt body) => this.Visit(body);

    private void Visit(IrStmt statement) {
      foreach (var expression in IrTree.Expressions(statement))
        this.Visit(expression);
      foreach (var inner in Nested(statement))
        this.Visit(inner);
    }

    private void Visit(IrExpr expression) {
      switch (expression) {
        case IrInvoke { Callee: IrLambda lambda } invoke when RunsInPlace(invoke):
          this.InPlace.AddRange(lambda.Locals);
          this.Visit(lambda.Body);
          break;
        case IrLambda lambda:
          this.Captured.UnionWith(lambda.Captures);
          break;
        default:
          foreach (var operand in IrTree.Operands(expression))
            this.Visit(operand);
          break;
      }
    }

  }

  private sealed partial class ModuleEmitter {

    private sealed partial class MethodContext {

      /// <summary>Writes the body of a lambda where it is called; its value, if it has one, is on top of what waited before.</summary>
      private void EmitInPlace(IrLambda lambda) {
        var waiting = NeedsEmptyStack(lambda.Body) ? this.Code.SpillStack() : [];
        var result = (lambda.Body.Statements is [.., IrReturn last] ? last : null)?.Value;
        foreach (var statement in lambda.Body.Statements)
          if (statement is not IrReturn)
            this.EmitStmt(statement);

        if (!this.Code.IsReachable)
          return;

        if (result is not null) {
          this.EmitExpr(result);
          this.Code.CoerceStackTop(this.VTypeOf(lambda.ReturnType));
        }

        if (waiting.Count == 0)
          return;

        if (result is null) {
          this.Code.RestoreStack(waiting);
          return;
        }

        var type = this.VTypeOf(lambda.ReturnType);
        var slot = this.Code.AllocateLocal(type);
        this.Code.EmitStore(slot, type);
        this.Code.RestoreStack(waiting);
        this.Code.EmitLoad(slot, type);
      }

    }

  }

}
