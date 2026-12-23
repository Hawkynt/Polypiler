using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// The calendar of <c>time</c> (#2069): <c>struct_time</c>, <c>gmtime</c>, <c>localtime</c>,
/// <c>mktime</c>, <c>asctime</c>, <c>ctime</c> and <c>strftime</c>, on the helpers of
/// <see cref="PythonHelpers"/>. The zone's DST flag and its name come from the host's zone type record
/// (#2077): <c>tm_isdst</c> and <c>tm_zone</c> of a local time, <c>%Z</c>, <c>mktime</c> of any flag, and
/// <c>tzname</c>, <c>daylight</c>, <c>timezone</c> and <c>altzone</c>.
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
        return (this.TimeTupleOf(call, arguments[0], true), PyType.StructTime(TimeOrigin.Sequence));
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
  /// <c>int</c>s or <c>bool</c>s, whose <c>tm_gmtoff</c> is 0; a local time with its DST flag where that is read (<paramref name="withDst"/>, #2077).
  /// </summary>
  private IrExpr TimeTupleOf(PyNode call, PyNode argument, bool withDst = false) {
    var value = this.Value(argument);
    if (value.Type.Kind == PyKind.StructTime)
      return withDst && value.Type.Origin == TimeOrigin.Local ? this.Effect(this.Helpers.TimeWithDst(value.Value)) : value.Value;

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
      throw this.Refuse(format, PythonFrontend.UnresolvedDescriptor, $"''{refused}' in time.strftime' is neither part of this import nor in the Python call map");

    if (!pieces!.Any(piece => piece is ("Z", true)))
      return this.Effect(this.Helpers.Strftime(this.CheckedTuple(call, time), text, pieces!));

    // %Z writes tm_zone: that of a local time or of gmtime's; a time tuple has none, and glibc writes its tzname[tm_isdst], which each call of localtime sets again.
    (IrExpr Value, PyType Type) given = time.Count == 0 ? (this.Broken(this.Seconds(call, time), true), PyType.StructTime(TimeOrigin.Local)) : this.Value(time[0]);
    if (given.Type is not { Kind: PyKind.StructTime, Origin: TimeOrigin.Local or TimeOrigin.Utc })
      throw this.Refuse(format, PythonFrontend.UnresolvedDescriptor,
        "''%Z' in time.strftime' of a time tuple is neither part of this import nor in the Python call map: glibc names its zone by tzname[tm_isdst], which each call of localtime sets again");

    return this.Effect(this.Helpers.StrftimeZoned(given.Value, text, pieces!, given.Type.Origin == TimeOrigin.Local));
  }

  /// <summary>
  /// <c>mktime(t)</c> of a time tuple of any <c>tm_isdst</c>, settled by the zone's DST flags as glibc
  /// settles it (#2077): a host without the zone's type record (JavaScript) refuses it by name.
  /// </summary>
  private IrExpr Mktime(PyNode call, PyNode argument) {
    if (this._context.MktimeOffset is null) {
      this._context.MktimeOffset = new IrGlobal("PyMktimeOffset", IrType.I64, Int(0));
      this._context.Tables.Add(this._context.MktimeOffset);
    }

    return this.Effect(this.Helpers.Mktime(this.Effect(this.Helpers.TimeTuple(this.TimeTupleOf(call, argument, true))), this._context.MktimeOffset));
  }

  /// <summary>An attribute of a <c>struct_time</c>: a field by its name, <c>tm_gmtoff</c> and <c>tm_zone</c>, that of a local time the abbreviation of its zone type (#2077).</summary>
  private (IrExpr, PyType) StructTimeAttribute(PyNode attribute, string name, (IrExpr Value, PyType Type) owner) {
    return (name, owner.Type.Origin) switch {
      ("tm_gmtoff" or "tm_zone", TimeOrigin.Sequence) => (new IrConst(IrType.Void, 0), PyType.None),
      ("tm_zone", TimeOrigin.Local) => (this.Effect(this.Helpers.TimeZoneOf(owner.Value)), PyType.Str),
      ("tm_isdst", TimeOrigin.Local) => (new IrFieldLoad(this.Effect(this.Helpers.TimeWithDst(owner.Value)), PythonHelpers.StructTime.StructType!.Fields[PyStructTime.IsDst]), PyType.Int),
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

  /// <summary>
  /// A value of <c>time</c> that names the zone (#2077): <c>daylight</c>, <c>timezone</c> and
  /// <c>altzone</c>; <c>tzname</c> is read by a constant index, as a tuple of <c>str</c> is held nowhere.
  /// </summary>
  private (IrExpr, PyType) TimeValue(PyNode at, string name)
    => name == "tzname"
      ? throw this.Refuse(at, PythonFrontend.UnresolvedDescriptor, "'time.tzname' as a value is neither part of this import nor in the Python call map: a tuple of str is held nowhere; tzname[0] and tzname[1] are read")
      : (this.Effect(this.Helpers.TimeZoneValue(name)), PyType.Int);

  /// <summary>Whether an expression is a value of <c>time</c> by its name: <c>time.tzname</c>, or <c>tzname</c> imported from <c>time</c>.</summary>
  private bool IsTimeValue(PyNode node, string name) => node.Kind switch {
    "Attribute" => node.Text("attr") == name && node.Node("value")! is { Kind: "Name" } owner && this.Scope.LibraryModule(owner) == "time",
    "Name" => this.Scope.Resolve(node) == Resolution.Binding.Import && this._module.Imports[node.Text("id")!] is { User: null, Module: "time", Name: { } member } && member == name,
    _ => false
  };

  /// <summary>The text of a <c>struct_time</c>: its nine fields, the DST flag of a local time that of its zone type (#2077).</summary>
  private IrExpr StructTimeText((IrExpr Value, PyType Type) time)
    => this.Effect(this.Helpers.StructTimeText(time.Type.Origin == TimeOrigin.Local ? this.Effect(this.Helpers.TimeWithDst(time.Value)) : time.Value));

}
