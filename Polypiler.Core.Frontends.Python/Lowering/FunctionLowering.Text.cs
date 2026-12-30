using System.Globalization;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Semantics;
using Polypiler.Core.Frontends.Python.Typing;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// Values as text (#1747): <c>str(x)</c>, <c>repr(x)</c> and the f-string, of an <c>int</c>, a <c>bool</c>,
/// a <c>float</c>, a <c>str</c>, <c>None</c> and a value of several of them, each the text CPython 3.14 writes.
/// </summary>
internal sealed partial class FunctionLowering {

  /// <summary><c>str(x)</c> or <c>repr(x)</c> of an argument; <c>None</c> is its own text.</summary>
  private (IrExpr, PyType) Text(PyNode call, PyNode argument, bool repr)
    => IsNone(argument) ? (new IrStrConst("None"), PyType.Str) : (this.Text(call, this.Value(argument), repr), PyType.Str);

  /// <summary>The text of a value: its <c>repr</c>, or its <c>str</c>, which differs for a <c>str</c> alone.</summary>
  private IrExpr Text(PyNode at, (IrExpr Value, PyType Type) value, bool repr) {
    if (IsVariant(value))
      return this.Helper(repr ? PyHelpers.Repr : PyHelpers.Str, IrType.String, value.Value);

    switch (value.Type.Kind) {
      case PyKind.Str:
        return repr ? this.Helper(PyHelpers.StrRepr, IrType.String, value.Value) : value.Value;
      case PyKind.Class:
        return value.Value;
      case PyKind.Bool:
        return value.Value is IrConst constant ? new IrStrConst(constant.Value != 0 ? "True" : "False") : Choose(value.Value, new IrStrConst("True"), new IrStrConst("False"));
      case PyKind.Int:
        return this.IntText(value.Value);
      case PyKind.Float:
        return this.Helper(PyHelpers.FloatRepr, IrType.String, value.Value);
      case PyKind.Optional when value.Type.Element!.Kind is PyKind.Int or PyKind.Float or PyKind.Bool or PyKind.Str:
        return this.OptionalText(at, value, repr: repr);
      // An OS exception as CPython's OSError_str and BaseException_repr write it (#2097).
      case PyKind.Object when Files.IsOsError(value.Type):
        return this.Effect(this.Helpers.OsErrorText(value.Value, repr));
      case PyKind.Object when value.Type.Class is { IsException: false, IsRecord: true } type:
        return this.Effect(this.ObjectText(at, value.Value, type, repr));
      case PyKind.List:
        // A list holds its items as its element type does; each is the repr of that type, refused by name where that is (#2134).
        return this.Effect(this.Helpers.ListText(value.Value, item => this.Text(at, Exactly((item, value.Type.Element!)), true)));
      case PyKind.StructTime:
        return this.StructTimeText(value);
      case PyKind.Range:
        return this.RangeText(at, value);
      case PyKind.TupleOf when value.Type.Element!.Kind is PyKind.Int or PyKind.Float or PyKind.Bool or PyKind.Str:
        return this.Effect(this.TupleOfText(at, value));
      default:
        throw this.Refuse(at, PythonFrontend.UnsupportedStringDescriptor, $"string operation '{(repr ? "repr" : "str")}() of a value of the type {value.Type}' is not supported by the Python frontend");
    }
  }

  /// <summary>
  /// <c>str(x)</c> or <c>repr(x)</c> of an optional <c>int</c>, <c>float</c>, <c>bool</c> or <c>str</c> (#1740, #2011):
  /// <c>None</c>, or the text of the value it holds.
  /// </summary>
  private IrExpr OptionalText(PyNode at, (IrExpr Value, PyType Type) value, string none = "None", bool repr = false)
    => this.Effect(this.Helpers.OptionalText(value.Value, none, held => this.Text(at, Exactly((new IrUnwrap(held), value.Type.Element!)), repr), repr));

  /// <summary>The decimal digits of an <c>int</c>: those of a constant here, those of a fixed width by the IR's own conversion, any other by the helper.</summary>
  /// <summary>The text of a range, its <c>str</c> and its <c>repr</c> alike: <c>range(0, 3)</c>, the step written only where it is not 1.</summary>
  private IrExpr RangeText(PyNode at, (IrExpr Value, PyType Type) value) {
    var range = this.Kept(at, value, this._effects).Value;
    var step = PythonHelpers.RangeStepOf(range);
    return new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [
      new IrStrConst("range("), this.IntText(PythonHelpers.RangeStart(range)), new IrStrConst(", "), this.IntText(PythonHelpers.RangeStop(range)),
      Choose(Equal(step, Big(1)), new IrStrConst(""), new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [new IrStrConst(", "), this.IntText(step)])),
      new IrStrConst(")")]);
  }

  /// <summary>
  /// The text of a tuple of any length of numbers, bools or strs (#780), its <c>str</c> and its <c>repr</c>
  /// alike: the <c>repr</c> of each item between parentheses, <c>()</c> when empty and <c>(1,)</c> with one item.
  /// </summary>
  private IrCall TupleOfText(PyNode at, (IrExpr Value, PyType Type) value) {
    var element = value.Type.Element!;
    var (tuple, item, text, first) = (new IrLocal("tuple", PyTypes.Ir(value.Type)), new IrLocal("item", PyTypes.Ir(element)), new IrLocal("text", IrType.String), new IrLocal("first", IrType.Bool));
    IrExpr Concat(params IrExpr[] parts) => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, parts);
    return this.Made($"PyTupleOfText_{element.Kind}", IrType.String, [tuple], [item, text, first], () => Block(
      new IrDeclare(text, new IrStrConst("(")),
      new IrDeclare(first, Bool(true)),
      new IrForEachSequence(item, new IrSequence(IrSequenceOp.FromList, IrType.Sequence(PyTypes.Ir(element), true), [Ref(tuple)]), Block(
        If(Not(Ref(first)), Assign(text, Concat(Ref(text), new IrStrConst(", ")))),
        Assign(first, Bool(false)),
        Assign(text, Concat(Ref(text), this.Text(at, (Ref(item), element), repr: true))))),
      If(Equal(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [Ref(tuple)]), Int32(1)), Assign(text, Concat(Ref(text), new IrStrConst(",")))),
      Return(Concat(Ref(text), new IrStrConst(")")))), value.Value);
  }

  private IrExpr IntText(IrExpr value) => value switch {
    IrBigConst constant => new IrStrConst(constant.Value.ToString(CultureInfo.InvariantCulture)),
    IrConvert { Type.IsBigInt: true, Operand.Type.IsInteger: true } widened => new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [widened.Operand]),
    _ => this.Helper(PyHelpers.IntText, IrType.String, value)
  };

  /// <summary>An f-string: its literal parts and the text of each field, in the order they are written.</summary>
  private (IrExpr, PyType) JoinedText(PyNode joined) {
    IrExpr[] parts = [.. joined.Nodes("values").Select(part => part.Is("FormattedValue") ? part.Node("format_spec") is { } spec ? this.SpecifiedField(part, spec) : this.Field(part) : this.Lower(part).Value)];
    return (parts.Length switch {
      0 => new IrStrConst(""),
      1 => parts[0],
      _ => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, parts)
    }, PyType.Str);
  }

  /// <summary>A field of an f-string without a format spec: the <c>str</c> of its value, or with <c>!r</c> its <c>repr</c>.</summary>
  private IrExpr Field(PyNode field) {
    var value = field.Node("value")!;
    var repr = field.Number("conversion") == 'r';
    return IsNone(value) ? new IrStrConst("None") : this.Text(field, this.Value(value), repr);
  }

}
