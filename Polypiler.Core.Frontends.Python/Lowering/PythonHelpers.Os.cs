using Polypiler.Core.Frontends.Python.Semantics;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary><c>os</c> on the host process of the IR (#1931): the constants of the platform the program runs on, and the environment.</summary>
internal sealed partial class PythonHelpers {

  /// <summary>
  /// A constant of <c>os</c> that belongs to the platform (<see cref="LibraryCallMap.PlatformConstants"/>):
  /// the host's platform is asked where it is read, so one translation answers on Windows and elsewhere.
  /// </summary>
  public IrCall OsConstant(string name) {
    var (windows, elsewhere) = LibraryCallMap.PlatformConstants[name];
    // altsep, None but on Windows, is an optional str.
    var type = elsewhere is null ? IrType.Optional(IrType.String) : IrType.String;
    return this.Call("PyOs" + char.ToUpperInvariant(name[0]) + name[1..], type, [], made => Function(made, type, [], [],
      If(Intrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, IrHost.Of(IrHostOp.Platform), new IrStrConst("windows")),
        Return(elsewhere is null ? new IrSome(new IrStrConst(windows)) : new IrStrConst(windows))),
      Return(elsewhere is null ? new IrNone(type) : new IrStrConst(elsewhere))));
  }

  /// <summary><c>os.environ.get(k)</c> and <c>os.getenv(k)</c>: the value of a variable of the host's environment, <c>None</c> where it is not set.</summary>
  public IrCall OsEnviron(IrExpr key)
    => this.Call("PyOsEnviron", IrType.Optional(IrType.String), [key], made => {
      var (k, v) = (Local("k", IrType.String), Local("v", IrType.String));
      return Function(made, IrType.Optional(IrType.String), [k], [v],
        new IrDeclare(v, IrHost.Of(IrHostOp.Environment, Ref(k))),
        If(new IrIsNull(Ref(v)), Return(new IrNone(IrType.Optional(IrType.String)))),
        Return(new IrSome(Ref(v))));
    });

  /// <summary><c>os.environ[k]</c>: the value of a variable of the host's environment; <c>KeyError</c> of the name where it is not set.</summary>
  public IrCall OsEnvironItem(IrExpr key)
    => this.Call("PyOsEnvironItem", IrType.String, [key], made => {
      var (k, v) = (Local("k", IrType.String), Local("v", IrType.String));
      var keyError = IrExceptionClass.KeyNotFoundException;
      return Function(made, IrType.String, [k], [v],
        new IrDeclare(v, IrHost.Of(IrHostOp.Environment, Ref(k))),
        If(new IrIsNull(Ref(v)), new IrThrow(new IrNew(IrType.Object(keyError), IrExceptionClass.Constructor(keyError, 1), [new IrCall(PyHelpers.StrRepr, IrType.String, [Ref(k)])]))),
        Return(Ref(v)));
    });

  /// <summary><c>os.environ.get(k, default)</c> and <c>os.getenv(k, default)</c> of a <c>str</c> default: the value, or the default where the variable is not set.</summary>
  public IrCall OsEnvironOr(IrExpr key, IrExpr otherwise)
    => this.Call("PyOsEnvironOr", IrType.String, [key, otherwise], made => {
      var (k, d, v) = (Local("k", IrType.String), Local("d", IrType.String), Local("v", IrType.String));
      return Function(made, IrType.String, [k, d], [v],
        new IrDeclare(v, IrHost.Of(IrHostOp.Environment, Ref(k))),
        If(new IrIsNull(Ref(v)), Return(Ref(d))),
        Return(Ref(v)));
    });

}
