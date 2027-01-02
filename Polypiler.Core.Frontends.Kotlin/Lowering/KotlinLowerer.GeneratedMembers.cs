using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The members of <c>Any</c> Kotlin generates for a data class or a data object below a class that declares them (#4888):
/// <c>equals</c>, <c>hashCode</c> and <c>toString</c> of the class itself, which override the inherited ones unless those are
/// <c>final</c> or the class declares its own. They are methods, so that a value of the base class runs them; where the type is the
/// data class itself, its comparison and its text stay the functions of the module every data class has. A data class without such
/// a base class needs none.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Generated members

  /// <summary>The members generated for a data class or a data object, whose bodies <see cref="GeneratedBody"/> makes.</summary>
  private readonly HashSet<KFunction> _generatedMembers = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// The members of <c>Any</c> a data class or a data object overrides with generated ones, declared before the class's own, whose
  /// overloads of these names stand after the overrides then.
  /// </summary>
  private IEnumerable<KFunction> GeneratedMembers(Container container, KClass type) {
    KTypeRef Named(string name, bool nullable = false) => new(name, [], nullable) { At = type.At };
    KFunction[] members = [
      new("equals", [new KParameter("other", Named("Any", true), null) { At = type.At }], Named("Boolean"), new KBlock([]), null) { At = type.At, Modifiers = ["override"] },
      new("hashCode", [], Named("Int"), new KBlock([]), null) { At = type.At, Modifiers = ["override"] },
      new("toString", [], Named("String"), new KBlock([]), null) { At = type.At, Modifiers = ["override"] }
    ];
    foreach (var member in members) {
      if (type.Members.OfType<KFunction>().Any(own => own.Name == member.Name && own.Receiver is null && (member.Name == "equals" ? IsAnyEquals(own, container, true) : own.Parameters.Count == 0)))
        continue;

      var inherited = this.MethodsOf(container, member.Name)?.FirstOrDefault(signature => IsAnyMember(member, container, signature.Parameters));
      if (inherited is null || inherited.Declaration.Modifiers.Contains("final"))
        continue;

      this._generatedMembers.Add(member);
      yield return member;
    }
  }

  /// <summary>The body of a generated member: what Kotlin's comparison, hash and text of the class give.</summary>
  private IrStmt GeneratedBody(Signature signature, IReadOnlyList<IrLocal> parameters) {
    var (owner, self) = (signature.Owner, Local(this._this!));
    var data = this.DataClassOf(self.Type);
    switch (signature.Name) {
      case "equals": {
        var other = new IrUnwrap(Local(parameters[0])) { IsTested = true };
        var same = Binary(IrBinaryOp.LogicalAnd, Not(new IrIsNone(Local(parameters[0]))), new IrTypeTest(other, self.Type));
        return new IrReturn(data is null ? same
          : Binary(IrBinaryOp.LogicalAnd, same, new IrCall(this.DataEquals(data), IrType.Bool, [self, new IrCast(self.Type, other)])));
      }
      case "hashCode":
        return new IrReturn(data is null ? Integer(TextHash(this.JvmName(owner).Replace('$', '.'))) : new IrCall(this.DataHash(data), IrType.I32, [self]));
      default:
        return new IrReturn(new IrCall(data is null ? this.DataObjectText(owner) : this.DataTextFunction(data, signature.Declaration), IrType.String, [self]));
    }
  }

  /// <summary><c>String.hashCode()</c> of a text known here.</summary>
  private static int TextHash(string text) => text.Aggregate(0, (hash, unit) => unchecked(hash * 31 + unit));

  /// <summary>
  /// The function of the module that hashes an instance of a data class as Kotlin's generated <c>hashCode</c> does:
  /// <c>31 * h + hash</c> over the properties of the primary constructor, from the hash of the first.
  /// </summary>
  private string DataHash(Container data) => this.Helper($"hash {data.Type!.Name}", IrType.I32, [new IrLocal("value", IrType.Object(data.Type))], parameters => {
    IrExpr? hash = null;
    foreach (var property in data.Class!.Constructor!) {
      var field = data.Members[property.Name].Field!;
      var next = this.Hash(new IrFieldLoad(Local(parameters[0]), field), this._charFields.Contains(field), property);
      hash = hash is null ? next : Chained(hash, next);
    }

    return [new IrReturn(hash!)];
  });

  /// <summary>
  /// How a search compares objects with an <c>equals</c> of their own, which need not agree from both sides: a base class's may take an
  /// object of a data class below it for its equal, whose generated one does not.
  /// </summary>
  private enum OwnSearch {

    /// <summary><c>indexOf</c>, <c>contains</c> and <c>remove</c> of the JDK's lists: the value is asked about each element.</summary>
    List,

    /// <summary>A hash table, as <c>distinct</c> keeps one: the value is asked about the elements whose <c>hashCode</c> is its own.</summary>
    Table,

    /// <summary><c>list - value</c>: each element is asked about the value.</summary>
    Minus

  }

  /// <summary>A call of an object's own <c>hashCode</c>; 0 for <see langword="null"/>.</summary>
  private IrExpr OwnHash(Signature hash, IrExpr value) => value.Type.IsOptional
    ? new IrConditional(new IrIsNone(value), Integer(0), this.OwnHash(hash, new IrUnwrap(value) { IsTested = true }))
    : this.Invoke(hash, value, [], hash.Declaration);

  /// <summary><c>31 * hash + next</c>.</summary>
  private static IrExpr Chained(IrExpr hash, IrExpr next) => Binary(IrBinaryOp.Add, Binary(IrBinaryOp.Multiply, hash, Integer(31)), next);

  /// <summary>
  /// The <c>hashCode</c> of a property or of an element of a collection it holds, 0 for <see langword="null"/>; refused where it is the
  /// JVM's identity hash, which no run reproduces, or one the translation does not compute. The value may be read more than once.
  /// </summary>
  /// <param name="value">The value.</param>
  /// <param name="character">Whether a value of 16 bits is a <c>Char</c>, whose hash is its code, and not a <c>UShort</c>, whose hash is that of the <c>Short</c> of its bits.</param>
  /// <param name="at">The property, for a refusal.</param>
  private IrExpr Hash(IrExpr value, bool character, KClassParameter at) {
    IrExpr Folded(IrExpr bits) => new IrConvert(IrType.I32, Binary(IrBinaryOp.Xor, bits, Binary(IrBinaryOp.ShiftRightLogical, bits, Integer(32))), IrConversion.Wrap);
    IrExpr Signed(IrExpr bits, IrType type) => Widen(new IrConvert(type, bits, IrConversion.Wrap), IrType.I32);
    return value.Type switch {
      { IsOptional: true } => new IrConditional(new IrIsNone(value), Integer(0), this.Hash(new IrUnwrap(value) { IsTested = true }, character, at)),
      { Kind: IrTypeKind.Bool } => new IrConditional(value, Integer(1231), Integer(1237)),
      { Kind: IrTypeKind.U16 } => character ? Widen(value, IrType.I32) : Signed(value, IrType.I16),
      { Kind: IrTypeKind.U8 } => Signed(value, IrType.I8),
      { Kind: IrTypeKind.U32 } => new IrConvert(IrType.I32, value, IrConversion.Wrap),
      { Kind: IrTypeKind.I64 or IrTypeKind.U64 } => Folded(value),
      { IsInteger: true, IsEnum: false } => Widen(value, IrType.I32),
      { IsFloat: true } => this.FloatHash(value),
      { IsString: true } => new IrCall(this.StringHash(), IrType.I32, [value]),
      { IsCollection: true } => new IrCall(this.CollectionHash(value.Type, at), IrType.I32, [value]),
      { IsObject: true } when this.IsJavaFile(value.Type) => new IrCall(this.FileHash(), IrType.I32, [this.PathOf(value)]),
      { IsObject: true } when this.AnyMember(value.Type, "hashCode") is { } own => this.OwnHash(own, value),
      { IsObject: true } when this.DataClassOf(value.Type) is { } data && !this.IsGroup(value.Type) => new IrCall(this.DataHash(data), IrType.I32, [value]),
      _ => throw Refuse(KotlinFrontend.Memory, at, $"the hashCode Kotlin generates for a data class with the property '{at.Name}', {this.An(value)}, whose hash the imported subset does not compute")
    };
  }

  /// <summary>The function that hashes a collection as the JDK's do: a list <c>31 * h + hash</c> from 1, a set the sum of its elements' hashes, a map of <c>key xor value</c>.</summary>
  private string CollectionHash(IrType type, KClassParameter at) => this.Helper($"hash {type}", IrType.I32, [new IrLocal("collection", type)], parameters => {
    // A number of 16 bits in a collection is a Char or a UShort, which hash apart; its type does not tell which.
    if (type.Element is { Kind: IrTypeKind.U16 } or { Underlying.Kind: IrTypeKind.U16 } || type.Key is { Kind: IrTypeKind.U16 })
      throw Refuse(KotlinFrontend.Memory, at, $"the hashCode Kotlin generates for a data class with the property '{at.Name}', {this.An(type)}, whose hash the imported subset does not compute");

    var hash = new IrLocal("hash", IrType.I32);
    var element = new IrLocal(type.Key is null ? "element" : "key", type.Key ?? type.Element!);
    var mapped = type.Key is null ? null : new IrLocal("value", type.Element!);
    var next = this.Hash(Local(element), false, at);
    if (mapped is not null)
      next = Binary(IrBinaryOp.Xor, next, this.Hash(Local(mapped), false, at));

    return [
      new IrDeclare(hash, Integer(type.IsList ? 1 : 0)),
      new IrForEachCollection(Local(parameters[0]), EnumerationMode.Checked, element, mapped,
        new IrBlock([new IrAssign(hash, type.IsList ? Chained(Local(hash), next) : Binary(IrBinaryOp.Add, Local(hash), next))])),
      new IrReturn(Local(hash))
    ];
  });

  #endregion

}
