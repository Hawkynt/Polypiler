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
    return fields.Aggregate(JsType.UndefinedValue, JsType.Join);
  }

}
