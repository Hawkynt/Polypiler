using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Resolution;
using Polypiler.Core.Frontends.Python.Typing;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// <c>sys</c> and <c>print()</c> on the host process of the IR (#1740, ADR 0010): <c>sys.argv</c>, the
/// program's name before the host's arguments; <c>sys.platform</c>; <c>sys.maxsize</c>;
/// <c>sys.version_info</c> of the Python the source is written for; <c>sys.stdout.write</c> and
/// <c>sys.stderr.write</c>; <c>sys.exit</c>, which raises <c>SystemExit</c>; and <c>print</c> with
/// <c>sep</c>, <c>end</c>, <c>file</c> and <c>flush</c>.
/// </summary>
internal sealed partial class FunctionLowering {

  /// <summary><c>sys.argv</c>, <c>sys.platform</c>, <c>sys.maxsize</c> or <c>sys.version_info</c>.</summary>
  private (IrExpr, PyType) SysValue(PyNode at, string name) {
    switch (name) {
      case "argv":
        if (this._context.Argv is null) {
          // One list for the whole run, as CPython's: what the program does to it, it does to sys.argv.
          this._context.Argv = new IrGlobal("PySysArgvList", IrType.List(IrType.String), this.Helpers.SysArgv(System.IO.Path.GetFileName(this.File.Path)));
          this._context.Tables.Add(this._context.Argv);
        }

        return (new IrGlobalRef(this._context.Argv), PyType.List(PyType.Str));
      case "platform":
        return (this.Effect(this.Helpers.SysPlatform()), PyType.Str);
      case "maxsize":
        return (Big(PySys.MaxSize), PyType.Int);
      default:
        // The version the source is written for, 3.8 to 3.14; its micro version is 0.
        var load = PyAst.Singleton("Load");
        var parts = new List<PyNode?> { Number(3), Number(this._context.Options.Version), Number(0) };
        return this.TupleDisplay(PyAst.Make("Tuple", at.Range, parts, load), null);
    }

    PyNode Number(int value) => PyAst.Make("Constant", at.Range, new BigInteger(value), null);
  }

  /// <summary>
  /// <c>sys.version_info</c> compared with a tuple of <c>int</c> constants on either side,
  /// <c>sys.version_info &gt;= (3, 8)</c>: a constant of the version the source is written for, compared
  /// as Python compares tuples; <see langword="null"/> for any other comparison.
  /// </summary>
  private IrExpr? VersionComparison(PyNode left, string op, PyNode right) {
    var (constant, flipped) = this.IsVersion(left) ? (right, false) : this.IsVersion(right) ? (left, true) : (null, false);
    if (constant is null || !constant.Is("Tuple") || constant.Nodes("elts").Any(item => item is not { Kind: "Constant", Value: BigInteger }))
      return null;

    BigInteger[] version = [3, this._context.Options.Version, 0];
    var other = constant.Nodes("elts").Select(item => (BigInteger)item.Value!).ToArray();
    var order = version.Zip(other, (a, b) => a.CompareTo(b)).FirstOrDefault(sign => sign != 0);
    if (order == 0)
      order = version.Length.CompareTo(other.Length);

    bool? holds = (flipped ? -order : order, op) switch {
      (var sign, "Eq") => sign == 0,
      (var sign, "NotEq") => sign != 0,
      (var sign, "Lt") => sign < 0,
      (var sign, "LtE") => sign <= 0,
      (var sign, "Gt") => sign > 0,
      (var sign, "GtE") => sign >= 0,
      _ => null
    };
    return holds is { } truth ? Bool(truth) : null;
  }

  /// <summary>Whether an expression reads <c>sys.version_info</c>, as an attribute of <c>sys</c> or by the name its import binds.</summary>
  private bool IsVersion(PyNode node)
    => node.Is("Attribute") ? node.Text("attr") == "version_info" && this.Scope.LibraryModule(node.Node("value")!) == "sys"
      : node.Is("Name") && this.Scope.Resolve(node) == Binding.Import && this._module.Imports[node.Text("id")!] is { User: null, Module: "sys", Name: "version_info" };

  /// <summary><c>sys.exit(…)</c>, <c>sys.stdout.write(s)</c>, <c>sys.stderr.write(s)</c> and their <c>flush()</c>, which does nothing.</summary>
  private (IrExpr, PyType) Sys(PyNode call, string module, string name) {
    var arguments = call.Nodes("args");
    if (LibraryCallMap.HostResult(module, name) is null || call.Nodes("keywords").Count > 0)
      throw this.Refuse(call, PythonFrontend.UnresolvedDescriptor, $"'{module}.{name}' is neither part of this import nor in the Python call map");

    var limit = name switch { "exit" => 1, "write" => 1, _ => 0 };
    if (arguments.Count > limit || (name == "write" && arguments.Count == 0))
      throw this.Unsupported(call, $"{this.Quote(call)}, which raises TypeError,");

    switch (name) {
      case "exit":
        return (this.Effect(this.Helpers.SysExit(this.SystemExitOf(arguments.Count == 0 ? null : arguments[0], true))), PyType.None);
      case "flush":
        // The streams of a translation are written as print and write are called.
        return (Bool(false), PyType.None);
    }

    var text = this.Value(arguments[0]);
    if (text.Type.Kind != PyKind.Str)
      throw this.Unsupported(call, $"{module}.write of a {text.Type}, which raises TypeError,");

    return (this.Effect(this.Helpers.SysWrite(text.Value, module == "sys.stderr")), PyType.Int);
  }

  /// <summary>
  /// A <c>SystemExit</c> of a code: none (<c>str(e)</c> empty), <c>None</c>, an <c>int</c> or a
  /// <c>bool</c>, an optional <c>int</c>, or a <c>str</c>, which is also its text; <c>code</c> is the
  /// int or <c>None</c>. <c>sys.exit(None)</c> raises it without arguments, so its <c>str</c> is empty
  /// where that of <c>SystemExit(None)</c> is <c>None</c>.
  /// </summary>
  private IrExpr SystemExitOf(PyNode? argument, bool exiting) {
    this.DeclaredException(PySystemExit.Name);
    var none = new IrNone(PySystemExit.Class.Code.Type);
    var noText = new IrNull(IrType.String);
    if (argument is null)
      return NewSystemExit(new IrStrConst(""), none, noText);

    if (IsNone(argument))
      return NewSystemExit(new IrStrConst(exiting ? "" : "None"), none, noText);

    var before = this._effects;
    var value = this.Value(argument);
    var kind = ExpressionTypes.Value(value.Type).Kind;
    if (kind is not (PyKind.Int or PyKind.Bool or PyKind.Str) && value.Type is not { Kind: PyKind.Optional, Element.Kind: PyKind.Int })
      throw this.Unsupported(argument, $"SystemExit of a value of the type {value.Type}");

    var held = this.Kept(argument, value, before);
    var message = held.Type.Kind == PyKind.Optional ? this.OptionalText(argument, held, exiting ? "" : "None") : this.Text(argument, held, false);
    if (kind == PyKind.Str)
      return NewSystemExit(message, none, held.Value);

    var code = held.Type.Kind == PyKind.Optional ? held.Value : new IrSome(Fit(this.Integer(held).Item1, IrType.I64));
    return NewSystemExit(message, code, noText);
  }

  private static IrNew NewSystemExit(IrExpr message, IrExpr code, IrExpr text)
    => new(IrType.Object(PySystemExit.Class.Type), PySystemExit.Class.Constructor, [message, code, text]);

  /// <summary><c>print(…)</c>: a write of the host (ADR 0010), as every target that has standard output writes it.</summary>
  private IrExpr Printed(PyNode call) {
    var (line, end, target) = this.PrintParts(call);
    return this.Write(line, end, target);
  }

  private IrExpr Write(IrExpr line, IrExpr end, (IrExpr Value, PyType Type)? target) {
    IrExpr text = end is IrStrConst { Value: "" } ? line : Intrinsic(IrIntrinsicOp.StrConcat, IrType.String, line, end);
    return target switch {
      null => IrHost.Of(IrHostOp.WriteOutput, text),
      { Type.Kind: PyKind.None } => IrHost.Of(IrHostOp.WriteError, text),
      { } file => this.Effect(this.Helpers.FileWrite(file.Value, text, this.FileClass(file.Type)))
    };
  }

  /// <summary>
  /// The parts of a <c>print</c>: the line, the <c>str</c> of each object joined by <c>sep</c> - a
  /// starred <c>list[str]</c> alone joined as its items - its <c>end</c>, and where it goes:
  /// standard output (<see langword="null"/>), standard error (a target of the type <c>None</c>) or a
  /// text file. The objects are evaluated first, then the keywords in the order written.
  /// </summary>
  private (IrExpr Line, IrExpr End, (IrExpr Value, PyType Type)? Target) PrintParts(PyNode call) {
    var arguments = call.Nodes("args");
    IrExpr? spread = null;
    var texts = new List<IrExpr>();
    if (arguments.Any(argument => argument.Is("Starred"))) {
      var items = arguments.Count == 1 ? this.Value(arguments[0].Node("value")!) : (null!, PyType.Unknown);
      if (items.Type is not { Kind: PyKind.List, Element.Kind: PyKind.Str })
        throw this.Unsupported(call, $"{this.Quote(call)}: a starred argument is a list of str, and alone");

      spread = items.Value;
    } else {
      texts.AddRange(arguments.Select(this.Printable));
    }

    IrExpr separator = new IrStrConst(" ");
    IrExpr end = new IrStrConst("\n");
    (IrExpr Value, PyType Type)? target = null;
    foreach (var keyword in call.Nodes("keywords")) {
      var value = keyword.Node("value")!;
      switch (keyword.Text("arg")) {
        case "sep":
          separator = this.PrintText(value, " ");
          break;
        case "end":
          end = this.PrintText(value, "\n");
          break;
        case "file":
          target = this.PrintTarget(value);
          break;
        case "flush" when value.Is("Constant") && value.ConstantKind is "bool" or "none":
          break;
        default:
          throw this.Unsupported(call, $"{this.Quote(call)}, whose keyword {keyword.Text("arg")} print() does not take,");
      }
    }

    var line = spread is not null ? this.Effect(this.Helpers.StrJoin(separator, spread))
      : texts.Count == 0 ? new IrStrConst("")
      : texts.Count == 1 ? texts[0]
      : separator is IrStrConst or IrLocalRef ? Intrinsic(IrIntrinsicOp.StrConcat, IrType.String, [.. texts.SelectMany((text, index) => index == 0 ? [text] : new[] { separator, text })])
      : this.Effect(this.Helpers.StrJoin(separator, this.Effect(this.Helpers.ListOf(texts, IrType.List(IrType.String)))));
    return (line, end, target);
  }

  /// <summary>The <c>str</c> of an object <c>print</c> writes, as <c>str(x)</c> gives it.</summary>
  private IrExpr Printable(PyNode argument) {
    if (IsNone(argument))
      return new IrStrConst("None");

    var value = this.Value(argument);
    return value.Type switch {
      { Kind: PyKind.Str } => value.Value,
      _ when Files.IsOsError(value.Type) => this.Effect(this.Helpers.OsErrorText(value.Value, false)),
      { Kind: PyKind.Object, Class.IsException: true } => new IrFieldLoad(value.Value, IrExceptionClass.Message),
      _ => this.Text(argument, value, false)
    };
  }

  /// <summary><c>sep</c> or <c>end</c>: a <c>str</c>, or <c>None</c> for the default.</summary>
  private IrExpr PrintText(PyNode value, string otherwise) {
    if (IsNone(value))
      return new IrStrConst(otherwise);

    var text = this.Value(value);
    return text.Type.Kind == PyKind.Str ? text.Value : throw this.Unsupported(value, $"print() of a {text.Type} as sep or end, which raises TypeError,");
  }

  /// <summary><c>file=</c>: <c>sys.stdout</c> or <c>None</c> (standard output), <c>sys.stderr</c>, or a text file of <c>open()</c>.</summary>
  private (IrExpr Value, PyType Type)? PrintTarget(PyNode value) {
    if (IsNone(value))
      return null;

    if (value.Is("Attribute") && this.Scope.LibraryModule(value) is { } stream and ("sys.stdout" or "sys.stderr"))
      return stream == "sys.stdout" ? null : (Bool(false), PyType.None);

    var file = this.Value(value);
    return file.Type is { Kind: PyKind.File, Element.Kind: PyKind.Str } ? file
      : throw this.Unsupported(value, $"print() to a {file.Type}");
  }

}
