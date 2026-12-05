using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// <c>iter</c> and <c>next</c> (#1870). An iterator <c>iter(x)</c> makes is the IR's cursor: it stays
/// where the last step left it, also after a <c>for</c> over it that breaks, as Python's iterator does.
/// </summary>
internal sealed partial class FunctionLowering {

  /// <summary><c>iter(x)</c>: a cursor before the first value of an iterable; of an iterator, the iterator itself.</summary>
  private (IrExpr, PyType) Iter(PyNode call) {
    var argument = call.Nodes("args")[0];
    if (this.TypeOf(argument).Kind == PyKind.Cursor)
      return this.Value(argument);

    var (sequence, element) = this.Elements(argument);
    return (this.Effect(IrCursors.Of(IrCursorOp.Open, sequence)), PyType.Cursor(element));
  }

  /// <summary>
  /// <c>next(it)</c>: the next value of an iterator, <c>StopIteration</c> at its end;
  /// <c>next(it, default)</c>: the default there. A generator, <c>map</c>, <c>reversed</c> and their kin are stepped through their one cursor.
  /// </summary>
  private (IrExpr, PyType) Next(PyNode call) {
    var arguments = call.Nodes("args");
    var source = this.Value(arguments[0]);
    var cursor = source.Type.Kind switch {
      PyKind.Cursor => source.Value,
      // A range is iterable, no iterator: next() of it raises TypeError.
      PyKind.Iterator when this.BuiltinCall(arguments[0]) != "range" => IrCursors.Of(IrCursorOp.Open, source.Value),
      _ => throw this.Unsupported(call, $"next of a value of the type {source.Type}, which is no iterator; iter(x) makes one of it, and")
    };
    var element = source.Type.Element!;
    if (arguments.Count == 1)
      return (this.Effect(this.Helpers.CursorNext(cursor, IrType.Cursor(PyTypes.Ir(element)), this.NewDeclared("StopIteration", ""))), element);

    var fallback = this.Value(arguments[1], element);
    if (PyTypes.Join(fallback.Type, element) != element)
      throw this.Unsupported(call, $"next with a default of the type {fallback.Type} from an iterator of {element}, whose value would be of either type,");

    return (this.Effect(IrCursors.Of(IrCursorOp.NextOr, cursor, this.Coerce(fallback, element, arguments[1]))), element);
  }

}
