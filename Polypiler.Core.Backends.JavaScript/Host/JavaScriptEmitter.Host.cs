using Polypiler.Core.Backends.JavaScript.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.JavaScript;

public static partial class JavaScriptEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// A host operation (ADR 0010) on node: <c>process.argv</c> after the script, a write to
    /// <c>process.stdout</c> or <c>process.stderr</c>, <c>process.exit</c>, <c>process.env</c> and
    /// <c>process.platform</c>. A profile without node's process refuses it, once per operation.
    /// </summary>
    private JsExpression Host(IrHost operation) {
      if (!this._capabilities.Has("process", this._profile)) {
        var name = IrHostOperations.Name(operation.Op);
        if (this._refused.Add(name))
          this._problems.Add(InexpressibleDescriptor.At(IrHostOperations.Refusal(operation.Op, this._profile.LevelName)));

        // The operands are written still, so that an operation in one is refused too.
        foreach (var argument in operation.Arguments)
          this.Text(argument);

        return new JsNull();
      }

      return operation.Op switch {
        IrHostOp.Arguments => this.Helper("$hostArgs", (IrExpr[])[]),
        IrHostOp.WriteOutput => this.Helper("$hostWrite", [Dotted("process.stdout"), this.Text(operation.Arguments[0])]),
        IrHostOp.WriteError => this.Helper("$hostWrite", [Dotted("process.stderr"), this.Text(operation.Arguments[0])]),
        IrHostOp.Exit => Invoke("process.exit", this.Text(operation.Arguments[0])),
        IrHostOp.Environment => this.Helper("$hostEnv", [this.Text(operation.Arguments[0])]),
        _ => this.Helper("$hostPlatform", (IrExpr[])[])
      };
    }

  }

}
