using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// <c>delete o.k</c> as a statement (#3834). The field of the key holds undefined from then on, and the field beside it says that
/// the key is gone, which a store gives back: a copy of the keys of the object leaves the key out, as <c>Object.keys</c> does.
/// </summary>
internal sealed partial class Lowering {

  private static IrConst Flag(bool value) => new(IrType.Bool, value ? 1 : 0);

  /// <summary>Lowers <c>delete o.k</c> as a statement; <see langword="false"/> for any other expression.</summary>
  private bool Delete(Expression expression, List<IrStmt> into) {
    if (expression is not UnaryExpression { Operator: Operator.Delete } unary)
      return false;

    if (unary.Argument is not MemberExpression member || Binder.DeletedKey(member) is not { } key)
      throw this.Unsupported(unary, $"delete of {types.Text(unary.Argument)}, which is no key of an object");

    var holder = types.Of(member.Object);
    if (holder is not { Kind: JsKind.Object, Class: { } owner })
      throw this.Unsupported(unary, $"delete of the key {key} of {holder.Describe()}");

    if (owner.IsTypedef)
      throw this.Unsupported(unary, $"delete of the key {key} of an object of the @typedef {owner.Name}");

    if (owner.Frozen is not null || owner.IsValue)
      throw this.Unsupported(unary, $"delete of the key {key} of the frozen object {owner.Name}");

    if (owner.Lineage.Any(type => type.IsLibrary))
      throw this.Unsupported(unary, $"delete of the key {key} of {owner.Name}, a class over one of the library");

    var fields = types.Removable(owner, key);
    if (fields.Count == 0)
      throw this.Unsupported(unary, owner.HasInstanceMember(key) ? $"delete of the method or accessor {key}" : $"delete of the key {key}, which no object of {owner.Name} has");

    if (fields.Any(field => field.IsVirtual))
      throw this.Unsupported(unary, $"delete of the field {key}, which a derived class declares accessors over");

    var target = this.Once(this.Expression(member.Object), into);
    if (owner.Field(key) is { } own) {
      this.Removed(target, own, unary, into);
      return true;
    }

    // A key only classes made below the class have (#1388) is removed from an object of one of them.
    IrStmt? removal = null;
    foreach (var below in types.Shapes.Classes.Below(owner).Where(below => below.OwnField(key) is not null).Reverse()) {
      var statements = new List<IrStmt>();
      this.Removed(new IrCast(IrType.Object(below.Ir), target), below.OwnField(key)!, unary, statements);
      removal = new IrIf(new IrTypeTest(target, IrType.Object(below.Ir)), new IrBlock(statements), removal is null ? null : removal as IrBlock ?? new IrBlock([removal]));
    }

    into.Add(removal!);
    return true;
  }

  /// <summary>Stores undefined into the field and marks the key gone.</summary>
  private void Removed(IrExpr target, ClassField field, Node anchor, List<IrStmt> into) {
    var undefined = new Identifier("undefined") { Range = anchor.Range, Location = anchor.Location };
    into.Add(new IrFieldStore(target, field.Ir!, this.Value(undefined, field.Ir!.Type)));
    into.Add(new IrFieldStore(target, field.Deleted!, Flag(true)));
  }

  /// <summary>After a store into a field a delete may remove: the key is there again.</summary>
  private static void Restored(IrExpr target, ClassField? field, List<IrStmt> into) {
    if (field?.Deleted is { } deleted)
      into.Add(new IrFieldStore(target, deleted, Flag(false)));
  }

}
