using Polypiler.Core.IR;

namespace Polypiler.Backends.Testing;

/// <summary>A module with a file and an inner exception (#4657), which no source of C# gives.</summary>
internal static class GoInnerExceptionModules {

  /// <summary>
  /// The function <c>Remove</c> removes a file of a path; <c>Inner</c> tells whether the exception of a failure has an
  /// inner one, <c>Own</c> the same of one the module makes of a class.
  /// </summary>
  public static IrModule Hosted(IrClassType type, IrConstructor constructor) {
    var (path, caught, made) = (new IrLocal("path", IrType.String), new IrLocal("e", IrExceptionClass.Reference), new IrLocal("made", IrType.Object(type)));
    static IrExpr HasInner(IrLocal exception) => new IrUnary(IrUnaryOp.LogicalNot, new IrIsNull(new IrFieldLoad(new IrLocalRef(exception), IrExceptionClass.InnerException)));
    var removed = new IrExprStmt(new IrHost(IrHostOp.Remove, IrType.Void, [new IrLocalRef(path)]));
    return new IrModule("M", [
      new IrFunction("Inner", true, IrType.Bool, [path], [caught], new IrBlock([
        new IrTry(new IrBlock([removed]), [new IrCatch(IrExceptionClass.Exception, caught, null, new IrBlock([new IrReturn(HasInner(caught))]))], null),
        new IrReturn(new IrConst(IrType.Bool, 0))
      ])),
      new IrFunction("Own", true, IrType.Bool, [], [made], new IrBlock([
        new IrDeclare(made, new IrNew(IrType.Object(type), constructor, [new IrStrConst("a"), new IrNew(IrExceptionClass.Reference, IrExceptionClass.Constructor(IrExceptionClass.Exception, 0), [])])),
        new IrReturn(HasInner(made))
      ]))
    ]);
  }

}
