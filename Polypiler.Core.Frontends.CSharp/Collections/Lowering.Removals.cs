using System.Collections.Generic;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>list.Remove(item)</c> (#4900): the search of <c>IndexOf</c>, then <c>RemoveAt</c> where it found one. As a
/// statement both stand where the call does; a call whose value is used is one of a function of the module, since
/// no expression of the IR removes an element.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Whether a call is <c>list.Remove(item)</c>, with its parts.</summary>
  private bool IsRemoval(InvocationExpressionSyntax invocation, out ExpressionSyntax list, out ExpressionSyntax item, out IrType type) {
    (list, item, type) = (invocation, invocation, IrType.Void);
    if (invocation is not { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Remove" } member, ArgumentList.Arguments: [{ Expression: var removed }] }
        || this.CollectionOf(member.Expression) is not { IsList: true } owner)
      return false;

    this.RefuseComparison(owner.Element!, invocation, "Remove of");
    (list, item, type) = (member.Expression, removed, owner);
    return true;
  }

  /// <summary>Lowers <c>list.Remove(item)</c> as a statement; <see langword="false"/> for any other call.</summary>
  private bool Removal(InvocationExpressionSyntax invocation, List<IrStmt> into) {
    if (!this.IsRemoval(invocation, out var owner, out var item, out var type))
      return false;

    // C# evaluates the list first, so a variable the item assigns is copied.
    var outer = this._moving;
    this._moving = this.EffectsOf(item).Variables;
    var list = this.Once(this.Read(owner), into);
    this._moving = outer;
    var at = this.Local($"$t{this._localBase + this._locals.Count}", IrType.I32);
    into.Add(new IrDeclare(at, CollectionOp(IrCollectionOp.ListIndexOfEquals, type, list, this.Value(item))));
    into.Add(new IrIf(new IrBinary(IrBinaryOp.GreaterOrEqual, new IrLocalRef(at), Zero(IrType.I32)), new IrBlock([RemoveAt(type, list, at)]), null));
    return true;
  }

  /// <summary><c>list.Remove(item)</c> as a truth value, or <see langword="null"/> for any other call.</summary>
  private IrCall? RemovalValue(InvocationExpressionSyntax invocation) {
    if (!this.IsRemoval(invocation, out var owner, out var item, out var type))
      return null;

    var key = $"RemoveItem {type}";
    if (!this._added.TryGetValue(key, out var function))
      this._added[key] = function = RemoveItem(this.Unused("RemoveItem"), type);

    return new(function.Name, IrType.Bool, [this.Read(owner), this.Value(item)]);
  }

  /// <summary>The function that removes the first element equal to a value and says whether there was one.</summary>
  private static IrFunction RemoveItem(string name, IrType type) {
    var (items, item, at) = (new IrLocal("items", type), new IrLocal("item", type.Element!), new IrLocal("at", IrType.I32));
    var list = new IrLocalRef(items);
    return new(name, false, IrType.Bool, [items, item], [at], new IrBlock([
      new IrDeclare(at, CollectionOp(IrCollectionOp.ListIndexOfEquals, type, list, new IrLocalRef(item))),
      new IrIf(new IrBinary(IrBinaryOp.Less, new IrLocalRef(at), Zero(IrType.I32)), new IrBlock([new IrReturn(new IrConst(IrType.Bool, 0))]), null),
      RemoveAt(type, list, at),
      new IrReturn(new IrConst(IrType.Bool, 1))
    ]));
  }

  private static IrExprStmt RemoveAt(IrType type, IrExpr list, IrLocal at) => new(CollectionOp(IrCollectionOp.ListRemoveAt, type, list, new IrLocalRef(at)));

}
