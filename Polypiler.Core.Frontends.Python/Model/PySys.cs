using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Python.Model;

/// <summary>
/// <c>SystemExit</c> (#1740) as the module declares it: an exception that also keeps what
/// <c>sys.exit</c> was given - <c>code</c>, the <c>int</c> or <c>None</c>, and the <c>str</c> a program
/// that exits with a message gave - so that whoever runs the program can end it as CPython's
/// interpreter ends a script: the status of the int, 0 for <c>None</c>, and 1 after writing the
/// <c>str</c> to standard error. It derives from the IR's <c>Exception</c>, as every exception of the
/// IR does; <c>except Exception</c> passes it on by a test (see <see cref="Used"/>).
/// </summary>
internal sealed class PySystemExit {

  /// <summary>The name of the class, Python's.</summary>
  public const string Name = "SystemExit";

  private PySystemExit() {
    this.Type = new IrClassType(Name);
    this.Code = new IrField("code", IrType.Optional(IrType.I64), true);
    this.Text = new IrField("text", IrType.String, true);
    this.Type.Inherit(IrExceptionClass.Exception, []);
    this.Type.Define([this.Code, this.Text]);
    this.Constructor = new IrConstructor($"{Name}.__init__");
    this.Type.DefineMembers([this.Constructor], [], [], []);
  }

  /// <summary>The class every import declares.</summary>
  public static PySystemExit Class { get; } = new();

  /// <summary>The class.</summary>
  public IrClassType Type { get; }

  /// <summary><c>code</c> of an exit with an <c>int</c>; <c>None</c> of one with <c>None</c>, with nothing or with a <c>str</c>.</summary>
  public IrField Code { get; }

  /// <summary>The <c>str</c> of an exit with one, written to standard error where the program ends; <c>null</c> for any other exit.</summary>
  public IrField Text { get; }

  /// <summary>The constructor: the message, <c>str(e)</c>; the code; the text.</summary>
  public IrConstructor Constructor { get; }

  /// <summary>The function of the constructor, which passes the message on to the IR's <c>Exception</c>.</summary>
  public IrFunction ConstructorFunction() {
    var self = new IrLocal("self", IrType.Object(this.Type));
    var message = new IrLocal("message", IrType.String);
    var code = new IrLocal("code", this.Code.Type);
    var text = new IrLocal("text", IrType.String);
    var chained = IrExceptionClass.Constructor(IrExceptionClass.Exception, 1).Function;
    return new IrFunction(this.Constructor.Function, false, IrType.Void, [self, message, code, text], [], new IrBlock([
      new IrExprStmt(new IrCall(chained, IrType.Void, [new IrLocalRef(self), new IrLocalRef(message)])),
      new IrFieldStore(new IrLocalRef(self), this.Code, new IrLocalRef(code)),
      new IrFieldStore(new IrLocalRef(self), this.Text, new IrLocalRef(text))
    ]));
  }

  /// <summary>
  /// Whether an import can raise <c>SystemExit</c>: one of its modules imports <c>sys</c> or names the
  /// class. Only then does <c>except Exception</c> need the test that passes it on.
  /// </summary>
  public static bool Used(IEnumerable<ModuleModel> modules)
    => modules.Any(module => module.Imports.Values.Any(binding => binding.User is null && binding.Module == "sys")
      || Nodes(module.Node).Any(node => node.Is("Name") && node.Text("id") == Name));

  private static IEnumerable<PyNode> Nodes(PyNode node) {
    yield return node;
    foreach (var (_, value) in node.Fields) {
      var children = value switch {
        PyNode child => [child],
        IEnumerable<PyNode?> list => list.OfType<PyNode>(),
        _ => []
      };
      foreach (var child in children)
        foreach (var inner in Nodes(child))
          yield return inner;
    }
  }

}

/// <summary>The values of <c>sys</c> (#1740) that need no host: the platform's names and <c>maxsize</c>.</summary>
internal static class PySys {

  /// <summary><c>sys.maxsize</c> of a 64-bit CPython.</summary>
  public const long MaxSize = long.MaxValue;

  /// <summary>
  /// <c>sys.platform</c> of each of the IR's platforms (ADR 0010): <c>linux</c>, <c>win32</c>,
  /// <c>darwin</c>; any other host keeps the IR's name, where CPython names the system itself.
  /// </summary>
  public static IReadOnlyDictionary<string, string> Platforms { get; } = new Dictionary<string, string> {
    ["linux"] = "linux",
    ["windows"] = "win32",
    ["darwin"] = "darwin",
    ["other"] = "other"
  };

  /// <summary>The type of <c>e.code</c> of a <c>SystemExit</c>: the <c>int</c> or <c>None</c> it holds; <see langword="null"/> for any other attribute.</summary>
  public static PyType? ExitAttribute(PyType type, string name)
    => name == "code" && type is { Kind: PyKind.Object, Class: { Name: PySystemExit.Name, Kind: ClassKind.BuiltinException } } ? PyType.Optional(PyType.Int) : null;

}
