using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Batch;

public static partial class DosBatchEmitter {

  private sealed partial class Writer {

    // === Lambdas called where they are made ===
    //
    // A lambda without parameters that is called at once, and whose body only declares and assigns
    // variables before it returns a value - the form legalization gives a step of a variable - is
    // written in place: its variables are the function's, the ones it captures are read and written
    // where they are, and no closure is made in memory.

    /// <summary>The lambda an invocation calls in place, or <see langword="null"/>.</summary>
    private static IrLambda? InlineLambda(IrInvoke invoke)
      => invoke is { Callee: IrLambda { Parameters.Count: 0 } lambda, Arguments.Count: 0 }
        && lambda.Body.Statements.Count > 0
        && lambda.Body.Statements[^1] is IrReturn { Value: not null }
        && lambda.Body.Statements.SkipLast(1).All(statement => statement is IrDeclare { Initializer: not null } or IrAssign)
        && !lambda.Body.Statements.SelectMany(IrTree.Nodes).Any(node => node is IrLambda)
          ? lambda
          : null;

    /// <summary>The lambdas of a body that are called in place.</summary>
    private static HashSet<IrLambda> InlineLambdas(IrBlock body)
      => new(body.Statements.SelectMany(IrTree.Nodes).OfType<IrInvoke>().Select(InlineLambda).OfType<IrLambda>(), ReferenceEqualityComparer.Instance);

    private sealed partial class FnEmitContext {

      /// <summary>The body of a lambda called in place, its value the one it returns.</summary>
      private SlotRef EmitInlineLambda(IrLambda lambda, int slot) {
        // Its variables live in temporaries above the slot of the result, its expressions above them.
        var next = slot + 1;
        foreach (var local in lambda.Locals) {
          var held = this.GetTemp(next, local.Type.Integral.IsLong);
          this._locals[local] = held;
          next += held.Is64 ? 2 : 1;
        }

        foreach (var statement in lambda.Body.Statements.SkipLast(1)) {
          var (local, value) = statement switch {
            IrDeclare declaration => (declaration.Local, declaration.Initializer!),
            _ => (((IrAssign)statement).Local, ((IrAssign)statement).Value)
          };
          this.EmitWriteLocal(local, this.EmitExpr(value, next));
        }

        var result = this.EmitExpr(((IrReturn)lambda.Body.Statements[^1]).Value!, next);
        var copy = this.GetTemp(slot, result.Is64);
        this._w.EmitCopyValue(copy, result);
        return copy;
      }

    }

  }

}
