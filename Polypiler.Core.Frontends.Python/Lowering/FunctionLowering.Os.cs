using System.Collections.Generic;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// <c>os</c> on the host process of the IR (#1931): <c>os.name</c>, <c>os.sep</c>, <c>os.pathsep</c>,
/// <c>os.altsep</c>, <c>os.linesep</c> and <c>os.devnull</c> as the host's platform has them where
/// they are read, never where the program was translated; <c>os.curdir</c> and <c>os.pardir</c>;
/// the host's environment through <c>os.environ[k]</c>, <c>os.environ.get</c>, <c>in</c> and
/// <c>os.getenv</c>; and <c>os.fspath</c>.
/// </summary>
internal sealed partial class FunctionLowering {

  /// <summary>A constant of <c>os</c>: <c>curdir</c> and <c>pardir</c> are the same on every platform, the rest the host's platform answers.</summary>
  private IrExpr OsValue(string name) => name switch {
    "curdir" => new IrStrConst("."),
    "pardir" => new IrStrConst(".."),
    _ => this.Effect(this.Helpers.OsConstant(name))
  };

  /// <summary>The name of a variable of the environment: a <c>str</c>, as <c>os.environ</c> encodes no other key.</summary>
  private IrExpr EnvironmentKey(PyNode key) {
    var value = this.Value(key);
    return value.Type.Kind == PyKind.Str ? value.Value : throw this.Unsupported(key, $"a key of the type {value.Type} of os.environ, which raises TypeError,");
  }

  /// <summary><c>os.environ.get(k[, default])</c> and <c>os.getenv(k[, default])</c>: the value, <c>None</c> or a <c>str</c> default where the variable is not set.</summary>
  private (IrExpr, PyType) Environment(PyNode call, IReadOnlyList<PyNode> arguments) {
    if (arguments.Count is 0 or > 2)
      throw this.Unsupported(call, $"{this.Quote(call)}, which raises TypeError,");

    var key = this.EnvironmentKey(arguments[0]);
    if (arguments.Count == 1 || IsNone(arguments[1]))
      return (this.Effect(this.Helpers.OsEnviron(key)), PyType.Optional(PyType.Str));

    var otherwise = this.Value(arguments[1]);
    return otherwise.Type.Kind == PyKind.Str ? (this.Effect(this.Helpers.OsEnvironOr(key, otherwise.Value)), PyType.Str)
      : throw this.Unsupported(arguments[1], $"a default of the type {otherwise.Type} of {this.Quote(call)}");
  }

  /// <summary><c>os.fspath(p)</c> of a <c>str</c> or <c>bytes</c>: <c>p</c> itself.</summary>
  private (IrExpr, PyType) FsPath(PyNode call, IReadOnlyList<PyNode> arguments) {
    if (arguments.Count != 1)
      throw this.Unsupported(call, $"{this.Quote(call)}, which raises TypeError,");

    var path = this.Value(arguments[0]);
    return path.Type.Kind is PyKind.Str or PyKind.Bytes ? path : throw this.Unsupported(call, $"os.fspath of a {path.Type}, which raises TypeError,");
  }

}
