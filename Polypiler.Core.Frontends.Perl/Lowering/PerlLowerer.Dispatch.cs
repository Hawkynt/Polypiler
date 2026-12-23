using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// A method call on a scalar of any kind (#1889), as perl resolves it at run time: the class of the object
/// the scalar holds picks the method, among the classes of the file (a closed world). An object of a class
/// without the method, or a value that is no object, dies with perl's message.
/// </summary>
internal sealed partial class PerlLowerer {

  /// <summary>
  /// <c>$v-&gt;m(ARGS)</c> on a scalar of any kind: the call of a function of the module, one per method name
  /// and argument count, that tests the object's class, most derived first, and calls the method of the
  /// class it finds. Refused where no class of the file has the method.
  /// </summary>
  private IrExpr DispatchOnVariant(string methodName, IrExpr receiver, IReadOnlyList<PerlExpr> argOps) {
    var classes = this._classesByPkg.Values.OrderByDescending(info => info.IrClass.Lineage.Count()).ThenBy(info => info.Package, System.StringComparer.Ordinal).ToList();
    if (!classes.Any(info => this.Answers(info.IrClass, methodName, argOps.Count)))
      throw this.Fail(PerlFrontend.ObjectSystemUnsupported, $"->{methodName}", cause: "OBJ-CLASSES");
    var arguments = argOps.Select(argument => this.Boxed(this.LiftExpr(argument, PerlWant.List))).ToList();
    var name = $"PerlMethod_{methodName}_{arguments.Count}";
    return this.CallGenerated(name, () => {
      var self = new IrLocal("self", IrType.Variant);
      var parameters = arguments.Select((_, index) => new IrLocal($"a{index}", IrType.Variant)).ToList();
      var body = new List<IrStmt>();
      var held = new IrVariantValue(new IrLocalRef(self), IrVariantTag.Object);
      var arms = new List<IrStmt>();
      foreach (var info in classes) {
        var type = IrType.Object(info.IrClass);
        var typed = new IrCast(type, held);
        var arm = this.Answers(info.IrClass, methodName, arguments.Count)
          ? this.CallOn(info.IrClass, typed, methodName, parameters)
          : [Die($"Can't locate object method \"{methodName}\" via package \"{info.Package}\"")];
        arms.Add(new IrIf(new IrTypeTest(held, type), new IrBlock(arm), null));
      }
      var tag = new IrVariantTagOf(new IrLocalRef(self));
      body.Add(new IrIf(new IrBinary(IrBinaryOp.Equal, tag, new IrConst(IrType.I32, (int)IrVariantTag.Object)), new IrBlock(arms), null));
      IrExpr Is(IrVariantTag expected) => new IrBinary(IrBinaryOp.Equal, tag, new IrConst(IrType.I32, (int)expected));
      body.Add(new IrIf(Is(IrVariantTag.Undefined), new IrBlock([Die($"Can't call method \"{methodName}\" on an undefined value")]), null));
      var reference = new IrBinary(IrBinaryOp.LogicalOr, Is(IrVariantTag.Sequence), new IrBinary(IrBinaryOp.LogicalOr, Is(IrVariantTag.Map), Is(IrVariantTag.Function)));
      body.Add(new IrIf(reference, new IrBlock([Die($"Can't call method \"{methodName}\" on unblessed reference")]), null));
      // Any other value names a package, which the file does not define (the subset takes no class by name).
      var text = this.ToStringExpr(new IrLocalRef(self));
      IrExpr Concat(params IrExpr[] parts) => parts.Aggregate((left, right) => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [left, right]));
      var empty = new IrBinary(IrBinaryOp.Equal, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [text]), new IrConst(IrType.I32, 0));
      body.Add(new IrIf(empty, new IrBlock([Die($"Can't call method \"{methodName}\" without a package or object reference")]), null));
      body.Add(new IrThrow(Exception(Concat(new IrStrConst($"Can't locate object method \"{methodName}\" via package \""), text,
        new IrStrConst("\" (perhaps you forgot to load \""), text, new IrStrConst("\"?)")))));
      return new IrFunction(name, false, IrType.Variant, [self, .. parameters], [], new IrBlock(body));
    }, [receiver, .. arguments]);
  }

  /// <summary>Whether a class has a method of a name, or a Moose reader (no argument) or writer (one) of it.</summary>
  private bool Answers(IrClassType type, string methodName, int arguments)
    => FindMethodInLineage(type, methodName) is not null
      || arguments == 0 && this.FindMooseReader(type, methodName) is not null
      || arguments == 1 && this.FindMooseWriter(type, methodName) is not null;

  /// <summary>The statements that call a method of a class on an object of it and return its result as a scalar of any kind.</summary>
  private List<IrStmt> CallOn(IrClassType type, IrExpr receiver, string methodName, List<IrLocal> parameters) {
    if (FindMethodInLineage(type, methodName) is { } method) {
      var (result, signature) = this._classMemberSigs[method.Function];
      var call = new IrMethodCall(result, method, receiver, [.. parameters.Select((parameter, index) => this.ToType(new IrLocalRef(parameter), signature[index + 1]))]) {
        Kind = method.IsVirtual ? IrMethodCallKind.Virtual : IrMethodCallKind.Direct
      };
      return result == IrType.Void ? [new IrExprStmt(call), new IrReturn(Undefined())] : [new IrReturn(this.Boxed(call))];
    }
    if (parameters.Count == 0)
      return [new IrReturn(this.Boxed(new IrFieldLoad(receiver, this.FindMooseReader(type, methodName)!)))];
    var field = this.FindMooseWriter(type, methodName)!;
    return [new IrFieldStore(receiver, field, this.ToType(new IrLocalRef(parameters[0]), field.Type)), new IrReturn(new IrLocalRef(parameters[0]))];
  }

  /// <summary>perl's death with a message, as <c>die</c> raises it.</summary>
  private static IrThrow Die(string message) => new(Exception(new IrStrConst(message)));

  /// <summary>The exception <c>die</c> raises with a message.</summary>
  private static IrNew Exception(IrExpr message)
    => new(IrType.Object(IrExceptionClass.Exception), IrExceptionClass.Constructor(IrExceptionClass.Exception, 1), [message]);

}
