using System.Collections.Generic;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// <c>distinctBy</c>, and <c>groupBy</c> and <c>associateBy</c> with a key selector and with a transform of the elements after it (#4): a loop
/// over the source that fills a <c>LinkedHashMap</c>, both lambdas inlined. For each element the key is made first
/// and the value second, as the library does; a key met again keeps the place of its first element.
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>
  /// The map <c>xs.groupBy(key, value)</c> or <c>xs.associateBy(key, value)</c> makes of a list, a set, an array, a
  /// string or a range: of each key to the list of its elements in their order, or to the last of them. Without
  /// <paramref name="transform"/> the values are the elements.
  /// </summary>
  private IrExpr Grouping(KMember member, KCall call, KLambda selector, KLambda? transform, IrType? expected) {
    if (member.Safe)
      return this.Safe(member.Receiver, receiver => call with { Callee = member with { Receiver = receiver, Safe = false } }, expected);

    var name = member.Name;
    var (element, isChar) = this.ElementRead(member.Receiver);
    var key = this.InferResult(selector, [element], name, isChar, nullable: true);
    var value = transform is null ? element : this.InferResult(transform, [element], name, isChar, nullable: true);
    var group = name == "groupBy" ? this.Checked(IrType.List(value), call) : null;
    var type = this.Checked(IrType.Map(key, group ?? value, MapOrder.Insertion), call);

    var statements = new List<IrStmt>();
    var saved = new List<IrStmt>(this._pending);
    this._pending.Clear();
    var map = this.NewLocal(group is null ? "associated" : "grouped", type);
    statements.Add(new IrDeclare(map, new IrCollection(IrCollectionOp.MapNew, type, [])));
    this.Each(member.Receiver, statements, (item, _, body) => {
      var held = this.Held(item, isChar);
      IrExpr Made(KLambda lambda, IrType result) {
        var made = Local(this.Inline(lambda, name, [held], result, body)!);
        return this.IsChar(made) ? throw CharElements(lambda) : made;
      }

      var at = Made(selector, key);
      IrExpr Op(IrCollectionOp op, IrType result, params IrExpr[] operands) => new IrCollection(op, result, operands);
      if (group is null) {
        body.Add(new IrExprStmt(Op(IrCollectionOp.MapPut, IrType.Void, Local(map), at, Value())));
        return;
      }

      // The list of the key, made and put before the transform runs, as the library's getOrPut does.
      var list = this.NewLocal("group", group);
      body.Add(new IrDeclare(list, null));
      body.Add(new IrIf(Op(IrCollectionOp.MapContainsKey, IrType.Bool, Local(map), at),
        new IrBlock([new IrAssign(list, Op(IrCollectionOp.MapGet, group, Local(map), at))]),
        new IrBlock([
          new IrAssign(list, Op(IrCollectionOp.ListNew, group)),
          new IrExprStmt(Op(IrCollectionOp.MapPut, IrType.Void, Local(map), at, Local(list)))
        ])));
      body.Add(new IrExprStmt(Op(IrCollectionOp.ListAdd, IrType.Void, Local(list), Value())));

      IrExpr Value() => transform is not null ? Made(transform, value) : isChar ? throw CharElements(call) : held;
    });
    this.Restore(saved, statements);
    return Local(map);
  }

  /// <summary><c>xs.distinctBy { key }</c>: a new list of the first element of each key, in the order of the source, by a set of the keys met.</summary>
  private IrExpr DistinctBy(KMember member, KCall call, KLambda selector, IrType? expected) {
    if (member.Safe)
      return this.Safe(member.Receiver, receiver => call with { Callee = member with { Receiver = receiver, Safe = false } }, expected);

    var (element, isChar) = this.ElementRead(member.Receiver);
    if (isChar)
      throw CharElements(call);

    var key = this.InferResult(selector, [element], member.Name, nullable: true);
    var type = this.Checked(IrType.List(element), call);
    var keys = this.Checked(IrType.Set(key, MapOrder.Insertion), call);
    var statements = new List<IrStmt>();
    var saved = new List<IrStmt>(this._pending);
    this._pending.Clear();
    var (list, seen) = (this.NewLocal("distinct", type), this.NewLocal("seen", keys));
    statements.Add(new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, type, [])));
    statements.Add(new IrDeclare(seen, new IrCollection(IrCollectionOp.SetNew, keys, [])));
    this.Each(member.Receiver, statements, (item, _, body) => {
      var held = this.Held(item, false);
      var at = Local(this.Inline(selector, member.Name, [held], key, body)!);
      if (this.IsChar(at))
        throw CharElements(selector);

      body.Add(new IrIf(new IrCollection(IrCollectionOp.SetAdd, IrType.Bool, [Local(seen), at]),
        new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(list), held]))]), null));
    });
    this.Restore(saved, statements);
    return Local(list);
  }

  /// <summary>The type of the elements a loop of the library reads from a source, and whether they are characters.</summary>
  private (IrType Element, bool IsChar) ElementRead(KExpression source) {
    var element = this.ElementOf(source);
    return (element, element == IrType.U16 && this.Probe(() => this.Value(this.Expression(source, null)) is var value && (value.Type.IsString || this.IsChar(value) || this.IsCharArray(value))));
  }

  private static System.Exception CharElements(KNode at)
    => Refuse(KotlinFrontend.Type, at, "a collection of Char is outside the imported subset: its elements would be numbers");

}
