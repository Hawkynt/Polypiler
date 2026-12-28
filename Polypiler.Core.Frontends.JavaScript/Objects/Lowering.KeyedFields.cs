using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// <c>o[key]</c> of an object of a class of the file and a string key that is no constant (#2955): a call of a function of the
/// module that dispatches on the key over the fields of the object's own, each case the plain read of the field. A key that names
/// no field reads <c>undefined</c>, as JavaScript does; a name of <c>Object.prototype</c> or of a method or an accessor of the class,
/// which JavaScript finds on the prototype as a function no field holds, is a TypeError there, as a read of a table of strings has it
/// (#2825). The result is of the type the inference gives the read: the fields' own, optional, or the variant (ADR 0300).
/// </summary>
internal sealed partial class Lowering {

  private readonly Dictionary<(ClassModel Owner, IrType Result), string> _keyedReads = [];

  /// <summary>The read of a field by a string key that is no constant, or <see langword="null"/> for any other member.</summary>
  private IrExpr? KeyedField(MemberExpression member, ClassModel owner, IrExpr? held) {
    if (!member.Computed || member.Property is StringLiteral || types.Of(member.Property) is not { Kind: JsKind.String })
      return null;

    var read = types.Of(member);
    if (read is { Kind: JsKind.Conflict, IsDynamic: false } || read.Ir is not { } result)
      throw this.Unsupported(member, $"a field of {owner.Name} read by a key that is no constant, its fields {string.Join(", ", owner.Keys.Select(key => owner.Field(key)!.Variable.Type.Describe()).Distinct())}");

    return new IrCall(this.KeyedRead(owner, result, member), result, [held ?? this.Expression(member.Object), this.Value(member.Property, IrType.String)]);
  }

  /// <summary>The module function that reads the field a key names of an object of a class, in the type of the result.</summary>
  private string KeyedRead(ClassModel owner, IrType result, Node node) {
    if (this._keyedReads.TryGetValue((owner, result), out var known))
      return known;

    // One function per class and type of result: the second of a class is numbered (#2955).
    var made = this._keyedReads.Keys.Count(known => known.Owner == owner);
    var name = this._keyedReads[(owner, result)] = $"$fieldOf{owner.Name}{(made > 0 ? (made + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : "")}";
    var target = new IrLocal("o", IrType.Object(owner.Ir));
    var key = new IrLocal("k", IrType.String);
    IrExpr Is(string text) => Str(IrIntrinsicOp.StrEquals, IrType.Bool, new IrLocalRef(key), new IrStrConst(text));
    var members = owner.Lineage.SelectMany(type => type.Members).Where(member => !member.IsStatic && member.Key.Length > 0).Select(member => member.Key);
    var inherited = _prototypeNames.Concat(members).Distinct().Where(text => owner.Field(text) is null).Select(Is).Aggregate((left, right) => new IrBinary(IrBinaryOp.LogicalOr, left, right));
    var thrown = new IrThrow(new IrNew(IrType.Object(IrExceptionClass.NullReferenceException), IrExceptionClass.Constructor(IrExceptionClass.NullReferenceException, 1),
      [new IrStrConst($"a member of the prototype of {owner.Name} read by a key")]));
    var body = new List<IrStmt> { new IrIf(inherited, new IrBlock([thrown]), null) };
    // Fields of several kinds a read that only strict comparisons use takes as one kind: the others read as no value (#2955).
    var narrowed = result.Kind != IrTypeKind.Variant && owner.Keys.Select(text => owner.Field(text)!.Variable.Type).Aggregate(JsType.UndefinedValue, JsType.Join).Kind == JsKind.Conflict;
    foreach (var text in owner.Keys) {
      var field = owner.Field(text)!;
      if (narrowed && field.Variable.Type.Kind != types.Of(node).Kind)
        continue;

      var value = this.To(new Typed(Read(new IrFieldLoad(new IrLocalRef(target), field.Ir!)), field.Variable.Type), result, node);
      body.Add(new IrIf(Is(text), new IrBlock([new IrReturn(value)]), null));
    }

    body.Add(new IrReturn(this.To(new Typed(new IrNull(IrType.Void), JsType.UndefinedValue), result, node)));
    this.Callbacks.Add(new IrFunction(name, false, result, [target, key], [], new IrBlock(body)));
    return name;
  }

}
