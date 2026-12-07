using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// The calendar of <c>time</c> (#2069): <c>struct_time</c>, <c>gmtime</c>, <c>localtime</c>,
/// <c>mktime</c>, <c>asctime</c>, <c>ctime</c> and <c>strftime</c>, on the helpers of
/// <see cref="PythonHelpers"/>. What needs the zone's DST flag or its name - <c>tm_isdst</c> and
/// <c>tm_zone</c> of a local time, the whole of one, <c>%Z</c>, <c>mktime</c> of a flag other than -1 -
/// is refused by name (#2077).
/// </summary>
internal sealed partial class FunctionLowering {

  /// <summary>A function of the calendar of <c>time</c>; a keyword or a count of arguments CPython refuses is refused here with its <c>TypeError</c>.</summary>
  private (IrExpr, PyType) Calendar(PyNode call, string name) {
    var arguments = call.Nodes("args");
    var (fewest, most) = name switch {
      "struct_time" or "mktime" => (1, 1),
      "strftime" => (1, 2),
      _ => (0, 1)
    };
    if (call.Nodes("keywords").Count > 0 || arguments.Count < fewest || arguments.Count > most)
      throw this.Unsupported(call, $"{this.Quote(call)}, which raises TypeError,");

    switch (name) {
      case "gmtime" or "localtime":
        return (this.Broken(this.Seconds(call, arguments), name == "localtime"), PyType.StructTime(name == "gmtime" ? TimeOrigin.Utc : TimeOrigin.Local));
      case "ctime":
        return (this.Effect(this.Helpers.Asctime(this.Effect(this.Helpers.TimeTuple(this.Broken(this.Seconds(call, arguments), true))))), PyType.Str);
      case "asctime":
        return (this.Effect(this.Helpers.Asctime(this.CheckedTuple(call, arguments))), PyType.Str);
      case "strftime":
        return (this.Strftime(call, arguments[0], arguments.Skip(1).ToList()), PyType.Str);
      case "mktime":
        return (this.Mktime(call, arguments[0]), PyType.Float);
      default:
        return (this.TimeTupleOf(call, arguments[0]), PyType.StructTime(TimeOrigin.Sequence));
    }
  }

  /// <summary>The seconds of <c>gmtime</c>, <c>localtime</c> and <c>ctime</c>: an <c>int</c>, a <c>bool</c> or a <c>float</c>, floored; none or <c>None</c> is the clock's.</summary>
  private IrExpr Seconds(PyNode call, System.Collections.Generic.IReadOnlyList<PyNode> arguments) {
    if (arguments.Count == 0 || IsNone(arguments[0]))
      return FloorSeconds(this.Effect(IrHost.Of(IrHostOp.WallClock)));

    var value = this.Value(arguments[0]);
    return value.Type.Kind switch {
      PyKind.Float => this.Effect(this.Helpers.TimeOfFloat(value.Value)),
      PyKind.Int or PyKind.Bool => this.Effect(this.Helpers.TimeOfInt(this.Integer(value).Item1)),
      _ => throw this.Unsupported(call, $"{this.Quote(call)} of a value of the type {value.Type}, which raises TypeError,")
    };
  }

  private static IrExpr FloorSeconds(IrExpr nanoseconds) => Intrinsic(IrIntrinsicOp.DivFloor, IrType.I64, nanoseconds, Int(1_000_000_000));

  /// <summary>An instant broken down in UTC, or at the offset of the zone.</summary>
  private IrExpr Broken(IrExpr seconds, bool local)
    => this.Effect(local ? this.Helpers.Localtime(seconds) : this.Helpers.TimeBroken(seconds, Int(0), Int(0)));

  /// <summary>
  /// A time tuple as CPython's <c>gettmarg</c> takes it: a <c>struct_time</c>, or a tuple of nine
  /// <c>int</c>s or <c>bool</c>s, whose <c>tm_gmtoff</c> is 0.
  /// </summary>
  private IrExpr TimeTupleOf(PyNode call, PyNode argument) {
    var value = this.Value(argument);
    if (value.Type.Kind == PyKind.StructTime)
      return value.Value;

    return PyStructTime.IsTuple(value.Type) ? this.Effect(this.Helpers.TimeOfTuple(value.Value, value.Type.Items.Select(item => item.Kind == PyKind.Bool).ToList()))
      : throw this.Unsupported(call, $"{this.Quote(call)} of a value of the type {value.Type}, which raises TypeError,");
  }

  /// <summary>The time tuple of <c>asctime</c> and <c>strftime</c>, taken and checked as C's <c>struct tm</c>; none is the local time of the clock.</summary>
  private IrExpr CheckedTuple(PyNode call, System.Collections.Generic.IReadOnlyList<PyNode> arguments)
    => arguments.Count == 0
      ? this.Effect(this.Helpers.TimeTuple(this.Broken(this.Seconds(call, arguments), true)))
      : this.Effect(this.Helpers.TimeChecked(this.Effect(this.Helpers.TimeTuple(this.TimeTupleOf(call, arguments[0])))));

  /// <summary><c>strftime(format[, t])</c> of a constant format, each directive the import writes; any other is refused by name.</summary>
  private IrExpr Strftime(PyNode call, PyNode format, System.Collections.Generic.IReadOnlyList<PyNode> time) {
    var text = ConstantText(format)
      ?? throw this.Refuse(format, PythonFrontend.UnresolvedDescriptor, $"'time.strftime' of a format other than a str constant is neither part of this import nor in the Python call map");
    var (pieces, refused) = PythonHelpers.StrftimePieces(text);
    if (refused is not null)
      throw this.Refuse(format, PythonFrontend.UnresolvedDescriptor, refused == "%Z"
        ? "''%Z' in time.strftime' is neither part of this import nor in the Python call map: it names the zone (#2077)"
        : $"''{refused}' in time.strftime' is neither part of this import nor in the Python call map");

    return this.Effect(this.Helpers.Strftime(this.CheckedTuple(call, time), text, pieces!));
  }

  /// <summary><c>mktime(t)</c> of a tuple whose <c>tm_isdst</c> is the constant -1; any other flag needs the zone's (#2077).</summary>
  private IrExpr Mktime(PyNode call, PyNode argument) {
    if (!UnknownDst(argument))
      throw this.Refuse(call, PythonFrontend.UnresolvedDescriptor,
        "'time.mktime' of a tm_isdst other than the constant -1 is neither part of this import nor in the Python call map: it needs the zone's DST flag (#2077)");

    if (this._context.MktimeOffset is null) {
      this._context.MktimeOffset = new IrGlobal("PyMktimeOffset", IrType.I64, Int(0));
      this._context.Tables.Add(this._context.MktimeOffset);
    }

    return this.Effect(this.Helpers.Mktime(this.Effect(this.Helpers.TimeTuple(this.TimeTupleOf(call, argument))), this._context.MktimeOffset));
  }

  /// <summary>Whether an argument of <c>mktime</c> is a tuple display, or <c>struct_time</c> of one, whose <c>tm_isdst</c> is the constant -1.</summary>
  private bool UnknownDst(PyNode argument) {
    if (argument.Is("Call") && argument.Nodes("args") is [var inner] && this.TypeOf(argument).Kind == PyKind.StructTime)
      argument = inner;

    return argument.Is("Tuple") && argument.Nodes("elts") is { Count: 9 } items && Constants.Integer(items[PyStructTime.IsDst]) == -1;
  }

  /// <summary>An attribute of a <c>struct_time</c>: a field by its name, <c>tm_gmtoff</c> and <c>tm_zone</c>; what the zone alone tells of a local time is refused.</summary>
  private (IrExpr, PyType) StructTimeAttribute(PyNode attribute, string name, (IrExpr Value, PyType Type) owner) {
    if (PyStructTime.Unknown(owner.Type, name) is { } unknown)
      throw this.Refuse(attribute, PythonFrontend.UnresolvedDescriptor, $"'{unknown}' is neither part of this import nor in the Python call map: it needs the zone's DST flag and name (#2077)");

    return (name, owner.Type.Origin) switch {
      ("tm_gmtoff" or "tm_zone", TimeOrigin.Sequence) => (new IrConst(IrType.Void, 0), PyType.None),
      ("tm_zone", _) => (new IrStrConst("GMT"), PyType.Str),
      ("tm_gmtoff", _) => (new IrFieldLoad(owner.Value, PythonHelpers.StructTime.StructType!.Fields[PyStructTime.GmtOff]), PyType.Int),
      _ when PyStructTime.Position(name) is >= 0 and var position => (new IrFieldLoad(owner.Value, PythonHelpers.StructTime.StructType!.Fields[position]), PyType.Int),
      _ => throw this.Unsupported(attribute, $"the attribute {name} of a value of the type {owner.Type}, which raises AttributeError,")
    };
  }

  /// <summary><c>t[i]</c> of a <c>struct_time</c>, by a constant within its nine fields.</summary>
  private (IrExpr, PyType) StructTimeItem(PyNode subscript, PyNode index, (IrExpr Value, PyType Type) time) {
    var count = PyStructTime.Fields.Count;
    if (Constants.Integer(index) is not { } position || position < -count || position >= count)
      throw this.Unsupported(subscript, $"the index {this.Quote(index)} of a time.struct_time; a struct_time is indexed by a constant within it");

    var at = (int)(position < 0 ? position + count : position);
    return this.StructTimeAttribute(subscript, PyStructTime.Fields[at], time);
  }

  /// <summary>The text of a <c>struct_time</c>; that of a local time shows its DST flag, which the IR does not know.</summary>
  private IrExpr StructTimeText(PyNode at, (IrExpr Value, PyType Type) time) {
    if (time.Type.Origin == TimeOrigin.Local)
      throw this.Refuse(at, PythonFrontend.UnresolvedDescriptor, "'time.localtime(...).tm_isdst' is neither part of this import nor in the Python call map: it needs the zone's DST flag and name (#2077)");

    return this.Effect(this.Helpers.StructTimeText(time.Value));
  }

}
