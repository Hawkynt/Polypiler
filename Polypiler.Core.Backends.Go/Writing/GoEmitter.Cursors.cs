using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Cursors (#1870): Python's iter and next. A cursor is a *plyCursor[T], which steps a coroutine of the package iter,
  // or an index of a slice; it keeps the value of the last step. Sequence fusion has made functions of the module of the
  // other steps. A generator object that a function steps and loops over is held as its cursor, so that a step costs no
  // coroutine of its own; a loop over it closes it, as one over any generator object does.
  private sealed partial class Writer {

    /// <summary>The generator objects of the function being written that are held as cursors.</summary>
    private readonly HashSet<IrLocal> _stepped = [];

    /// <summary>The variables of a function that hold a generator object a cursor is opened on. A parameter keeps the type its callers give it.</summary>
    private static IEnumerable<IrLocal> Stepped(IrFunction function)
      => IrTree.Nodes(function.Body).OfType<IrCursor>()
        .Where(operation => operation is { Op: IrCursorOp.Open, Arguments: [IrLocalRef { Type.Restartable: false }] })
        .Select(operation => ((IrLocalRef)operation.Arguments[0]).Local)
        .Where(function.Locals.Contains);

    /// <summary>A value as a variable takes it: the cursor on it where the variable holds one.</summary>
    private IrExpr Opened(IrLocal local, IrExpr value) => !this._stepped.Contains(local) ? value
      : value is IrConditional choice ? choice with { Type = this.PlaceType(local), WhenTrue = this.Opened(local, choice.WhenTrue), WhenFalse = this.Opened(local, choice.WhenFalse) }
      : IrCursors.Of(IrCursorOp.Open, value);

    /// <summary>An operation on a cursor: it is opened, stepped, or gives the value it reached.</summary>
    private GoExpr Cursor(IrCursor operation) {
      var subject = operation.Arguments[0];
      if (operation.Op != IrCursorOp.Open) {
        var cursor = this.Expression(subject);
        return operation.Op == IrCursorOp.Current ? new GoSelector(cursor, "current") { Type = operation.Type } : new GoCall(new GoSelector(cursor, "moveNext"), []) { Type = operation.Type };
      }

      if (subject is IrLocalRef { Local: var held } && this._stepped.Contains(held))
        return Name(this.LocalName(held)) with { Type = operation.Type };

      this.Helper(GoHelpers.Cursor);
      if (subject is IrArraySequence { Array: var array })
        return this.CallHelper(GoHelpers.OpenSlice, operation.Type, this.SliceOf(array));

      return this.Has(GoCapabilities.RangeOverFunc) ? this.CallHelper(GoHelpers.OpenCursor, operation.Type, this.LoopedOver(subject)) : this.Inexpressible("a stateful iterator of a sequence that is no array");
    }

  }

}
