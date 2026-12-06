using System.Linq;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary><c>sys</c> on the host process of the IR (#1740, ADR 0010): the arguments, the platform, the two streams and <c>SystemExit</c>.</summary>
internal sealed partial class PythonHelpers {

  /// <summary><c>sys.argv</c> as the module starts: the program's name, then the arguments the host gives it.</summary>
  public IrCall SysArgv(string program)
    => this.Call("PySysArgv", IrType.List(IrType.String), [new IrStrConst(program)], made => {
      var (name, argv, given, i) = (Local("program", IrType.String), Local("argv", IrType.List(IrType.String)), Local("given", IrType.List(IrType.String)), Local("i", IrType.I32));
      return Function(made, IrType.List(IrType.String), [name], [argv, given, i],
        new IrDeclare(argv, new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.String), [])),
        new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Ref(argv), Ref(name)])),
        new IrDeclare(given, IrHost.Of(IrHostOp.Arguments)),
        new IrDeclare(i, Int32(0)),
        new IrFor(Binary(IrBinaryOp.Less, Ref(i), new IrCollection(IrCollectionOp.ListCount, IrType.I32, [Ref(given)])),
          Block(new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Ref(argv), new IrCollection(IrCollectionOp.ListGet, IrType.String, [Ref(given), Ref(i)])]))),
          Block(Assign(i, Binary(IrBinaryOp.Add, Ref(i), Int32(1))))),
        Return(Ref(argv)));
    });

  /// <summary><c>sys.platform</c>: the IR's name of the platform, <c>win32</c> for Windows as CPython names it.</summary>
  public IrCall SysPlatform()
    => this.Call("PySysPlatform", IrType.String, [], made => {
      var platform = Local("platform", IrType.String);
      return Function(made, IrType.String, [], [platform],
        new IrDeclare(platform, IrHost.Of(IrHostOp.Platform)),
        If(Intrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, Ref(platform), new IrStrConst("windows")), Return(new IrStrConst(PySys.Platforms["windows"]))),
        Return(Ref(platform)));
    });

  /// <summary>Whether the host is one of some platforms (#2052): <c>hasattr</c> of an attribute CPython has on those only.</summary>
  public IrCall SysPlatformIs(PyPlatforms platforms) {
    var names = new[] { (PyPlatforms.Linux, "linux"), (PyPlatforms.Windows, "windows"), (PyPlatforms.Darwin, "darwin") }.Where(pair => platforms.HasFlag(pair.Item1)).Select(pair => pair.Item2).ToList();
    return this.Call("PySysPlatformIs_" + string.Join("_", names), IrType.Bool, [], made => {
      var platform = Local("platform", IrType.String);
      return Function(made, IrType.Bool, [], [platform],
        new IrDeclare(platform, IrHost.Of(IrHostOp.Platform)),
        Return(names.Select(name => (IrExpr)Intrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, Ref(platform), new IrStrConst(name))).Aggregate((first, second) => Binary(IrBinaryOp.LogicalOr, first, second))));
    });
  }

  /// <summary><c>sys.stdout.write(s)</c> or <c>sys.stderr.write(s)</c>: the text written as it is, and its count of code points.</summary>
  public IrCall SysWrite(IrExpr text, bool error)
    => this.Call(error ? "PySysWriteError" : "PySysWriteOutput", IrType.BigInt, [text], made => {
      var s = Local("s", IrType.String);
      return Function(made, IrType.BigInt, [s], [],
        new IrExprStmt(IrHost.Of(error ? IrHostOp.WriteError : IrHostOp.WriteOutput, Ref(s))),
        Return(Convert(IrType.BigInt, this.CodePointCount(Ref(s)))));
    });

  /// <summary>The raise of a <c>SystemExit</c>, as a call where a value of no type is expected: <c>sys.exit(…)</c>.</summary>
  public IrCall SysExit(IrExpr exit)
    => this.Call("PySysExit", IrType.Void, [exit], made => {
      var e = Local("e", IrType.Object(PySystemExit.Class.Type));
      return Function(made, IrType.Void, [e], [], new IrThrow(Ref(e)));
    });

}
