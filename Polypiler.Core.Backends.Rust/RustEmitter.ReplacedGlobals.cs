using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Rust.Emit;
using Polypiler.Core.Backends.Rust.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  private sealed partial class Writer {

    /// <summary>The array globals of the module a statement replaces (#3938), once asked for.</summary>
    private IReadOnlySet<string>? _replaced;

    /// <summary>Whether a statement gives an array global another array (#3938).</summary>
    private bool IsReplaced(IrGlobal global) => global.Type.IsArray && (this._replaced ??= IrReplacedGlobals.Of(this._module)).Contains(global.Name);

    /// <summary>
    /// Refuses an access to a replaced array global whose index or value may run the replacement (#3938): the IR takes the array before
    /// it evaluates them, the lock is taken after them, on the array that is there by then.
    /// </summary>
    private void CheckReplaced(IrGlobal global, params IEnumerable<IrExpr> operands) {
      if (!this.IsReplaced(global))
        return;

      var effects = this._effects ??= IrEffectQuery.Of(this._module);
      var place = new IrPlace(IrPlaceKind.Global, global.Name);
      if (operands.Select(effects.Expression).Any(operand => operand.WritesEverything || operand.Writes.Contains(place)))
        this.Refuse($"the global array '{global.Name}' used with an operand that replaces it");
    }

    /// <summary>
    /// Refuses a global whose first value reads a replaced array global (#3938): Rust makes such a value on first use, when the array may
    /// be another than the one the module started with.
    /// </summary>
    private void CheckFirstValue(IrGlobal global) {
      if (global.Initializer is { } first && IrTree.Nodes(first).OfType<IrGlobalRef>().FirstOrDefault(read => this.IsReplaced(read.Global)) is { } late)
        this.Refuse($"the global '{global.Name}' whose first value holds the global array '{late.Global.Name}', which a statement replaces");
    }

    /// <summary>
    /// The array a statement gives a global (#3938), moved into its vector: one nothing else holds, as a store through another holder
    /// would not reach the vector.
    /// </summary>
    private RsExpression Replacement(IrGlobal global, IrExpr value)
      => this.IsUnshared(this._function, value, []) && (value is not IrLocalRef local || this.IsLastUse(local)) ? this.Vector(value)
        : this.Refuse($"the global array '{global.Name}' given an array another variable, field or function may hold");

    /// <summary>
    /// Whether a value is a new array nothing else holds: one made here, one a function makes and gives back, or that of a local that
    /// only ever holds such arrays and that nothing but this value uses as a whole.
    /// </summary>
    private bool IsUnshared(IrFunction function, IrExpr value, HashSet<string> visited) => value switch {
      IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf or IrIntrinsicOp.ViewToArray or IrIntrinsicOp.StrSplit or IrIntrinsicOp.StrToCodeUnits }
        or IrCollection { Op: IrCollectionOp.ListCopyToArray } => true,
      IrConditional choice => this.IsUnshared(function, choice.WhenTrue, visited) && this.IsUnshared(function, choice.WhenFalse, visited),
      IrCall call => this._module.Functions.FirstOrDefault(callee => callee.Name == call.Function) is { } made && visited.Add(made.Name)
        && ArrayOwnership.Statements(made.Body).OfType<IrReturn>().All(returned => returned.Value is { } given && this.IsUnshared(made, given, visited)),
      IrLocalRef { Local: var local } => !function.Parameters.Contains(local) && Uses(function.Body, local) == 1 && Given(function.Body, local)
        .All(given => given is not IrLocalRef && this.IsUnshared(function, given, visited)),
      _ => false
    };

    /// <summary>The values a body gives a local.</summary>
    private static IEnumerable<IrExpr> Given(IrBlock body, IrLocal local) => IrClosures.Within(body).Select(statement => statement switch {
      IrDeclare { Initializer: { } initial } declare when declare.Local == local => initial,
      IrAssign assign when assign.Local == local => assign.Value,
      _ => null
    }).OfType<IrExpr>().Concat(IrTree.Nodes(body).OfType<IrBind>().Where(bind => bind.Local == local).Select(bind => bind.Value));

    /// <summary>How often a body uses a local array as a whole: every read of it but those of its elements and its length.</summary>
    private static int Uses(IrBlock body, IrLocal local) {
      bool Itself(IrExpr node) => node is IrLocalRef reference && reference.Local == local;
      return IrTree.Nodes(body).Count(Itself) - IrTree.Nodes(body).Count(node => node is IrArrayLoad { Array: var read } && Itself(read) || node is IrArrayLength { Array: var measured } && Itself(measured))
        - IrClosures.Within(body).Count(statement => statement is IrStore store && Itself(store.Array));
    }

  }

}
