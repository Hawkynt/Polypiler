using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// <c>print(*objects, sep=' ', end='\n', file=None, flush=False)</c> (#1843): the <c>str()</c> of each
/// object, a separator between them and the end after them, written to standard output.
/// </summary>
internal sealed partial class FunctionLowering {

  /// <summary>
  /// <c>print(…)</c>: CPython evaluates every argument, then writes. The text of the objects cannot
  /// raise for the types <c>str()</c> is imported for, so the pieces are written as one text; where a
  /// separator, an end or <c>flush</c> has to be evaluated, the objects before it are held first.
  /// </summary>
  private (IrExpr, PyType) Print(PyNode call) {
    var arguments = call.Nodes("args");
    var keywords = call.Nodes("keywords");
    foreach (var keyword in keywords)
      if (keyword.Text("arg") is not ("sep" or "end" or "file" or "flush"))
        throw this.Unsupported(keyword, $"print() with the keyword argument {keyword.Text("arg")}, which raises TypeError,");
      else if (keyword.Text("arg") == "file" && !IsNone(keyword.Node("value")!))
        throw this.Unsupported(keyword, $"print() with file={this.Quote(keyword.Node("value")!)}");

    // A keyword that has to be evaluated runs after the objects and before any of them is written.
    var holding = keywords.Any(keyword => keyword.Node("value") is { } value && !IsNone(value) && !value.Is("Constant"));
    var objects = arguments.Select(argument => this.Printed(argument, holding)).ToList();
    var (separator, end) = ((IrExpr)new IrStrConst(" "), (IrExpr)new IrStrConst("\n"));
    foreach (var keyword in keywords) {
      var value = keyword.Node("value")!;
      if (keyword.Text("arg") == "flush") {
        if (!value.Is("Constant"))
          this.Kept(value, this.Lower(value), this._effects);
      } else if (keyword.Text("arg") is "sep" or "end" && !IsNone(value)) {
        var text = this.Lower(value);
        if (text.Type.Kind != PyKind.Str)
          throw this.Unsupported(keyword, $"print() with {keyword.Text("arg")} of the type {text.Type}, which raises TypeError,");

        var kept = this.Kept(value, text, this._effects).Value;
        if (keyword.Text("arg") == "sep")
          separator = kept;
        else
          end = kept;
      }
    }

    var pieces = new List<IrExpr>();
    foreach (var printed in objects) {
      if (pieces.Count > 0)
        pieces.Add(separator);

      pieces.Add(printed);
    }

    pieces.Add(end);
    IrExpr line = pieces.Count == 1 ? pieces[0] : new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [.. pieces]);
    return (this.Effect(IrHost.Of(IrHostOp.WriteOutput, line)), PyType.None);
  }

  /// <summary>The text of one object of <c>print</c>, held in a temporary where a keyword is evaluated after it.</summary>
  private IrExpr Printed(PyNode argument, bool holding) {
    if (IsNone(argument))
      return new IrStrConst("None");

    var value = this.Value(argument);
    return this.StrOf(argument, holding ? this.Kept(argument, value, this._effects) : value);
  }

  /// <summary><c>str(x)</c> of a value: a <c>str</c> itself, the message of an exception, else its text.</summary>
  private IrExpr StrOf(PyNode at, (IrExpr Value, PyType Type) value) => value.Type switch {
    { Kind: PyKind.Str } => value.Value,
    // The str of an exception made with one argument is its message.
    { Kind: PyKind.Object, Class.IsException: true } => new IrFieldLoad(value.Value, IrExceptionClass.Message),
    { Kind: PyKind.Optional, Element: { Kind: PyKind.Object, Class.IsException: true } } => this.Effect(this.Helpers.OptionalExceptionText(value.Value)),
    _ => this.Text(at, value, false)
  };

}
