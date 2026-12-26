using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

internal sealed partial class Lowering {

  /// <summary>The functions that set the kind a field of Arrays and typed arrays holds on a new object, by its type and the field.</summary>
  private readonly Dictionary<(IrType Type, IrField Kind), string> _kinds = [];

  /// <summary>
  /// The kind of a value stored into a field that carries it (#2792): <see langword="true"/> for an Array, <see langword="false"/>
  /// for a typed array and for a value that is no array, the kind a field that carries it holds for its value. Anything else is
  /// refused by name, as nothing else says which kind it is.
  /// </summary>
  private IrExpr Kind(Node value, ClassField field) {
    var type = types.Of(value);
    if (type.Kind != JsKind.Array)
      return new IrConst(IrType.Bool, 0);

    if (!type.IsMixed && !type.IsAbsent)
      return new IrConst(IrType.Bool, type.IsPlain ? 1 : 0);

    if (type.IsMixed && value is MemberExpression { Object: Identifier or ThisExpression } read && KindTags.FieldOf(types, read) is { Kind: { } kind })
      return new IrFieldLoad(this.Expression(read.Object), kind);

    throw this.Unsupported(value, $"a value stored into {field.Key}, which Array.isArray tests, that may be an Array or a typed array or absent");
  }

  /// <summary>
  /// A new object with the kinds set that its constructor takes from its arguments (#2792): the value of each such argument of the
  /// <c>new</c> says which kind its field holds. An argument left out is <c>undefined</c>, which is no Array.
  /// </summary>
  private IrExpr Kinded(IrExpr made, ClassModel created, IReadOnlyList<Node> arguments) {
    foreach (var (field, index) in types.Kinds.SourcesOf(created.Initial))
      if (field.Kind is { } kind && index < arguments.Count)
        made = this.Kinded(made, kind, this.Kind(arguments[index], field));

    return made;
  }

  /// <summary>An object with the field that says the kind of a field's value set to a kind, after it is made.</summary>
  private IrExpr Kinded(IrExpr made, IrField kind, IrExpr tag) {
    var type = made.Type;
    if (!this._kinds.TryGetValue((type, kind), out var name)) {
      name = $"$kind{this._kinds.Count}";
      this._kinds[(type, kind)] = name;
      var (target, given) = (new IrLocal("o", type), new IrLocal("isArray", IrType.Bool));
      this.Callbacks.Add(new IrFunction(name, false, type, [target, given], [], new IrBlock([
        new IrFieldStore(new IrLocalRef(target), kind, new IrLocalRef(given)),
        new IrReturn(new IrLocalRef(target))
      ])));
    }

    return new IrCall(name, type, [made, tag]);
  }

  /// <summary>A literal of a class made for its keys with the kind set of each key of it that a tagged field holds (#2792).</summary>
  private IrExpr KindedRecord(IrExpr made, ObjectExpression literal, ClassModel record) {
    foreach (var (key, value) in literal.Properties.Select(TypeInference.Plain).OfType<(string Key, Node Value)>())
      if (record.Field(key) is { Kind: { } kind } field)
        made = this.Kinded(made, kind, this.Kind(value, field));

    return made;
  }

}
