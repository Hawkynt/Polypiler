using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>
/// <c>o[key]</c> of an object of a class of the file and a string key that is no constant and no key of a key loop (#2955), as
/// <c>set[field]</c> of asymmetric/dilithium.js's <c>parameterSetByLength(length, field)</c>: the field the key names, so any of
/// them, and <c>undefined</c> for a key that names none. Its type is the one every field has, or <c>undefined</c>; the variant
/// where they differ (ADR 0300).
/// </summary>
internal sealed partial class TypeInference {

  /// <summary>The key a copy by key binds the property of a computed member to, or <see langword="null"/> (#2955).</summary>
  public string? BoundKey(MemberExpression member)
    => member is { Computed: true, Property: Identifier property } && this._scope?.Candidate.BoundKey is var (name, key) && property.Name == name
      && this._scope.Bindings.GetValueOrDefault(property) is Variable { IsParameter: true } ? key : null;

  /// <summary>The type of a read of a field of an object by a string key that is no constant, or <see langword="null"/> for any other member.</summary>
  private JsType? KeyedField(MemberExpression member) {
    if (!member.Computed || member.Property is StringLiteral || this.Of(member.Object) is not { Kind: JsKind.Object, Class: { } holder }
        || this.Of(member.Property) is not { Kind: JsKind.String })
      return null;

    // In a copy by the key its calls pass, the field of that key (#2955).
    if (this.BoundKey(member) is { } key)
      return holder.Field(key)?.Variable.Type ?? JsType.UndefinedValue;

    var fields = holder.Keys.Select(key => holder.Field(key)!.Variable.Type).ToList();
    var any = fields.Aggregate(JsType.UndefinedValue, JsType.Join);
    // Compared by identity only, to values of one kind, the read is a field of that kind or none: a field of another kind equals no
    // such value, as undefined does not - so asymmetric/dilithium.js's `const size = set[field]; if (size === length)` reads the
    // sizes, not the variant of every field (ADR 0300: a static type where the usages allow one, the variant last).
    if (any.Kind == JsKind.Conflict && this.StrictlyComparedTo(member) is { } against && fields.Where(field => field.Kind == against.Kind).ToList() is { Count: > 0 } alike)
      return alike.Aggregate(JsType.UndefinedValue, JsType.Join);

    return any;
  }

  /// <summary>
  /// The kind of the values every use of a read compares it to with <c>===</c> or <c>!==</c>, where that is all the program does with
  /// it - directly, or through the const it initialises - and those values are never absent; otherwise <see langword="null"/>.
  /// </summary>
  private JsType? StrictlyComparedTo(MemberExpression member) {
    if (this._scope is not { } model)
      return null;

    var parents = this.Parents(model);
    List<Node> uses = [member];
    if (parents.GetValueOrDefault(member) is VariableDeclarator { Id: Identifier name } declarator && declarator.Init == member) {
      if (parents.GetValueOrDefault(declarator) is not VariableDeclaration { Kind: VariableDeclarationKind.Const } || this.Bound(model, name, parents) is not { } variable)
        return null;

      uses = [.. parents.Keys.OfType<Identifier>().Where(node => node.Name == name.Name && !Declares(node, parents) && this.Bound(model, node, parents) == variable)];
    }

    JsType? against = null;
    foreach (var use in uses) {
      if (parents.GetValueOrDefault(use) is not BinaryExpression { Operator: Acornima.Operator.StrictEquality or Acornima.Operator.StrictInequality } test)
        return null;

      var other = this.Of(test.Left == use ? test.Right : test.Left);
      if (other.Kind is not (JsKind.Number or JsKind.String or JsKind.Boolean or JsKind.BigInt) || other.IsAbsent || (against is not null && against.Kind != other.Kind))
        return null;

      against = other;
    }

    return against;
  }

}
