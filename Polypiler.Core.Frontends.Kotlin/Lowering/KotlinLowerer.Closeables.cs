using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// <c>AutoCloseable</c> (#2588): where a class or an interface of the files names it as a supertype and
/// none of them declares it, the module declares <c>interface AutoCloseable { fun close() }</c> itself,
/// as <c>java.lang.AutoCloseable</c> is, so a class implements it and a value of it is passed and closed
/// like any interface's. <c>x.use { … }</c> is Kotlin's <c>use</c> inlined: the block, then
/// <c>close()</c> on every way out of it; where the block throws, an exception of <c>close()</c> is
/// suppressed and the block's leaves.
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>The name of the interface of the library.</summary>
  private const string Closeable = "AutoCloseable";

  /// <summary>The files, the first with the declaration of <c>AutoCloseable</c> where another names it and none declares it.</summary>
  private static IReadOnlyList<KFile> Closeables(IReadOnlyList<KFile> files) {
    if (!files.Any(file => Names(file.Declarations)) || files.Any(file => Declares(file.Declarations)))
      return files;

    var close = new KFunction("close", [], null, null, null) { At = files[0].At };
    var contract = new KClass(Closeable, [], null, [], [close], []) { At = files[0].At, IsInterface = true };
    return [files[0] with { Declarations = [contract, .. files[0].Declarations] }, .. files.Skip(1)];

    static bool Names(IEnumerable<KDeclaration> declarations) => declarations.Any(declaration => declaration switch {
      KClass type => type.Supertypes.Any(IsCloseable) || Names(type.Members),
      KObject value => value.Supertypes.Any(IsCloseable) || Names(value.Members),
      _ => false
    });

    static bool Declares(IEnumerable<KDeclaration> declarations) => declarations.Any(declaration => declaration switch {
      KClass { Name: Closeable } => true,
      KClass type => Declares(type.Members),
      KObject value => Declares(value.Members),
      _ => false
    });

    static bool IsCloseable(KSupertype supertype) => supertype.Type.Name == Closeable;
  }

  /// <summary>
  /// <c>resource.use { r -&gt; … }</c>: the resource evaluated once into a local, the block inlined in a
  /// <c>try</c> whose value is the block's. <c>close()</c> runs in the <c>finally</c> where the block
  /// ended, returned or jumped; where it threw, the handler closes, drops what <c>close()</c> throws and
  /// rethrows the block's exception, as Kotlin's <c>closeFinally</c> adds it as suppressed.
  /// </summary>
  private IrExpr Used(KMember member, KLambda lambda, KCall call) {
    if (member.Safe)
      return this.Safe(member.Receiver, receiver => this.Moved(call, new KCall(member with { Receiver = receiver, Safe = false }, [], lambda) { At = member.At }), null);

    var value = this.Value(this.Expression(member.Receiver, null));
    if (!value.Type.IsObject)
      throw Refuse(KotlinFrontend.Function, member, $"use of {this.An(value)}, which is no AutoCloseable of the module, is outside the imported subset");

    var resource = this.NewLocal("resource", value.Type);
    this._pending.Add(new IrDeclare(resource, value));
    // What the statement needed so far waits outside the probe of the block's type, which flushes.
    var saved = this._pending.ToList();
    this._pending.Clear();
    var type = ReferenceEquals(call, this._discarded) ? IrType.Void : this.InferResult(lambda, [value.Type], "use");

    var statements = new List<IrStmt>();
    var result = type == IrType.Void ? null : this.NewLocal("used", type);
    if (result is not null)
      statements.Add(new IrDeclare(result, null));

    var failed = this.NewLocal("failed", IrType.Bool);
    statements.Add(new IrDeclare(failed, new IrConst(IrType.Bool, 0)));
    var body = new List<IrStmt>();
    var produced = this.Inline(lambda, "use", [new IrLocalRef(resource)], type, body);
    if (result is not null)
      body.Add(new IrAssign(result, new IrLocalRef(produced!)));

    var handler = new List<IrStmt> { new IrAssign(failed, new IrConst(IrType.Bool, 1)) };
    handler.Add(new IrTry(new IrBlock(this.Close(resource, member)), [new IrCatch(IrExceptionClass.Exception, null, null, new IrBlock([]))], null));
    handler.Add(new IrRethrow());
    var closing = new IrIf(new IrUnary(IrUnaryOp.LogicalNot, new IrLocalRef(failed)), new IrBlock(this.Close(resource, member)), null);
    statements.Add(new IrTry(new IrBlock(body), [new IrCatch(IrExceptionClass.Exception, null, null, new IrBlock(handler))], new IrBlock([closing])));

    this.Restore(saved, statements);
    return result is null ? Unit : new IrLocalRef(result);
  }

  /// <summary>The call of <c>close()</c> on the resource, lowered as the source's own call of it would be.</summary>
  private List<IrStmt> Close(IrLocal resource, KMember at) => this.Scoped(() => {
    const string hidden = "use resource";
    this.Scope.Add(hidden, new Variable(resource, false));
    var statements = new List<IrStmt>();
    var call = this.Expression(new KCall(new KMember(new KName(hidden) { At = at.At }, "close", false) { At = at.At }, [], null) { At = at.At }, null);
    this.Flush(statements);
    statements.Add(new IrExprStmt(call));
    return statements;
  });

}
