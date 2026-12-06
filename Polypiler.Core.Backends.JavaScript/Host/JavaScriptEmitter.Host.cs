using Polypiler.Core.Backends.JavaScript.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.JavaScript;

public static partial class JavaScriptEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// A host operation (ADR 0010) on node: <c>process.argv</c> after the script, a write to
    /// <c>process.stdout</c> or <c>process.stderr</c>, <c>process.exit</c>, <c>process.env</c> and
    /// <c>process.platform</c>, the script's path in <c>process.argv</c>, and the files through node's <c>fs</c> (#1760). A profile without node's
    /// process refuses it, once per operation. Standard input is file descriptor 0 (#1844).
    /// </summary>
    private JsExpression Host(IrHost operation) {
      var clock = IrHostOperations.IsClock(operation.Op);
      if (clock || !this._capabilities.Has(IrHostOperations.IsFile(operation.Op) ? "process.getBuiltinModule" : "process", this._profile)) {
        // A write of the process and one of a file share their name, not their refusal. The clock
        // (#2067) is not written yet in any profile (#2068).
        var refusal = clock ? IrHostOperations.ClockRefusal(operation.Op, "JavaScript") : IrHostOperations.Refusal(operation.Op, this._profile.LevelName);
        if (this._refused.Add(refusal))
          this._problems.Add(InexpressibleDescriptor.At(refusal));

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
        IrHostOp.Platform => this.Helper("$hostPlatform", (IrExpr[])[]),
        IrHostOp.Program => this.Helper("$hostProgram", (IrExpr[])[]),
        IrHostOp.Open => this.Helper("$fileOpen", [
          this.Text(operation.Arguments[0]),
          new JsNumber((int)operation.File!.Mode),
          new JsBoolean(operation.File.Binary),
          new JsNumber((int)(operation.File.Encoding ?? 0)),
          new JsNumber((int)(operation.File.Newline ?? 0))
        ]),
        IrHostOp.Read or IrHostOp.ReadLine => this.Helper("$fileRead", [this.Text(operation.Arguments[0]), new JsBoolean(operation.Op == IrHostOp.ReadLine)]),
        IrHostOp.WriteFile => this.Helper("$fileWrite", operation.Arguments[0], operation.Arguments[1]),
        IrHostOp.Close => this.Helper("$fileClose", operation.Arguments[0]),
        IrHostOp.Exists => this.Helper("$fileExists", operation.Arguments[0]),
        IrHostOp.Input => this.Helper("$fileInput", (IrExpr[])[]),
        _ => this.Helper("$fileRemove", operation.Arguments[0])
      };
    }

  }

}
