using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The members of <c>Any</c> a class declares itself (#2834): <c>override fun equals(other: Any?): Boolean</c>,
/// <c>override fun hashCode(): Int</c> and <c>override fun toString(): String</c>. Each is a method of the class,
/// virtual where the class is open. The parameter of <c>equals</c> is the nullable root class of the class's
/// hierarchy, which every object <c>==</c> may hand it is; <c>other is T</c> in its body tests the object.
/// <c>a == b</c> of such a class calls <c>a.equals(b)</c> after Kotlin's check of <c>null</c>, a collection's
/// search compares its elements so, and the text of an object is its <c>toString</c>. A type above a class with
/// its own equality, a text or a hash, which would select the method at run time, is refused where it is
/// compared or written.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region The members of Any

  /// <summary>The signatures of the members of <c>Any</c> the classes of the module declare.</summary>
  private readonly HashSet<Signature> _anyMembers = new(ReferenceEqualityComparer.Instance);

  /// <summary>Whether a function is <c>equals(other: Any?)</c> of a class or an object.</summary>
  private static bool IsAnyEquals(KFunction function, Container container, bool instance)
    => instance && container.Type is not null && function.Name == "equals" && function.Parameters is [{ Type: { Name: "Any" or "kotlin.Any", Nullable: true, Arguments.Count: 0 }, Vararg: false }];

  /// <summary>Whether a function overrides a member of <c>Any</c>: <c>equals</c> of the nullable root, <c>hashCode()</c> or <c>toString()</c>.</summary>
  private static bool IsAnyMember(KFunction function, Container container, IReadOnlyList<IrType> parameters)
    => function.Name switch {
      "equals" => IsAnyEquals(function, container, true) && parameters is [{ IsOptional: true, Underlying: var root }] && root == IrType.Object(RootOf(container).Type!),
      "hashCode" or "toString" => parameters.Count == 0,
      _ => false
    };

  /// <summary>The topmost class of a class's chain of base classes, the class itself where it has none.</summary>
  private static Container RootOf(Container container) => container.Supers.TakeWhile(super => super.Interface is null).Last();

  /// <summary>The type of the parameter of a class's <c>equals(other: Any?)</c>: its root class, nullable.</summary>
  private static IrType EqualsParameter(Container container) => IrType.Optional(IrType.Object(RootOf(container).Type!));

  /// <summary>The result a member of <c>Any</c> declares, refused where it is not Kotlin's.</summary>
  private void CheckAnyResult(KFunction function, IrType? result) {
    var expected = function.Name switch { "equals" => IrType.Bool, "hashCode" => IrType.I32, _ => IrType.String };
    if (result is not null && function.Result is not null && result != expected)
      throw Refuse(KotlinFrontend.Type, function, $"the function '{function.Name}' returns {this.Spelled(result)}, where Any's returns {this.Spelled(expected)}");
  }

  /// <summary>
  /// The member of <c>Any</c> named so that objects of a class type run, their class's own or one it inherits; <see langword="null"/> for
  /// none, and for one generated for a data class or a data object, whose own functions of the module do the same (#4888).
  /// </summary>
  private Signature? AnyMember(IrType type, string name)
    => this.ContainerOf(type) is { Type: not null } container
      ? this.MethodsOf(container, name)?.FirstOrDefault(member => this._anyMembers.Contains(member) && !this._generatedMembers.Contains(member.Declaration))
      : null;

  /// <summary>Whether a class below a type, but not the type itself, declares the member of <c>Any</c> named so, which only a call at run time would select.</summary>
  private bool SelectedBelow(IrType type, string name)
    => this.AnyMember(type, name) is null && this._anyMembers.Any(member => member.Name == name && IrType.Object(member.Owner.Type!) is var below && below != type && below.IsAssignableTo(type));

  /// <summary>
  /// <c>a == b</c> of two objects of a class with its own <c>equals</c>: <c>a.equals(b)</c>, on the wider of the
  /// two types; <see langword="null"/> where neither has one, refused where a class below them does.
  /// </summary>
  private IrExpr? OwnEquals(IrExpr left, IrExpr right, KNode at) {
    var wider = left.Type == right.Type ? left.Type : this.Wider(left.Type, right.Type);
    if (wider is null)
      return null;

    if (this.AnyMember(wider, "equals") is not { } equals)
      return this.SelectedBelow(wider, "equals")
        ? throw Refuse(KotlinFrontend.Type, at, $"== of {this.An(wider)}, below which a class compares by its own equals, is outside the imported subset")
        : null;

    return this.CalledEquals(equals, this.Coerce(left, wider, at), right, at);
  }

  /// <summary>A call of a class's own <c>equals</c> on an object with another, which a Boolean result is.</summary>
  private IrExpr CalledEquals(Signature equals, IrExpr receiver, IrExpr other, KNode at) {
    if (equals.Result != IrType.Bool)
      throw Refuse(KotlinFrontend.Type, at, $"the function 'equals' of '{equals.Owner.Name}' returns {this.Spelled(equals.Result)}, where Any's returns Boolean");

    return this.Invoke(equals, receiver, [this.Coerce(other, equals.Parameters[0], at)], at);
  }

  /// <summary>
  /// Whether two objects of a type that is no data class are equal (#4584): the same object, or two of one data class below
  /// the type, which a function of the module finds at run time, by that class's equality. Refused where a class below the
  /// type has an <c>equals</c> of its own, and of two Results, whose class has none here.
  /// </summary>
  private IrExpr ObjectEquals(IrExpr a, IrExpr b, IrType type) {
    if (this._anyMembers.FirstOrDefault(member => member.Name == "equals" && IrType.Object(member.Owner.Type!).IsAssignableTo(type)) is { } own)
      throw Refuse(KotlinFrontend.Type, own.Declaration, $"== of {this.An(type)}, below which a class compares by its own equals, is outside the imported subset");

    if (this.ResultValue(type) is not null)
      throw Refuse(KotlinFrontend.Function, this.ContainerOf(type)!.Class!, "== of two Results is outside the imported subset");

    var below = this.DataClassesBelow(type);
    if (below.Count == 0)
      return new IrReferenceEquals(a, b);

    return new IrCall(this.Helper($"equals {type}", IrType.Bool, [new IrLocal("a", type), new IrLocal("b", type)], parameters => {
      var (left, right) = (Local(parameters[0]), Local(parameters[1]));
      return [
        .. below.Select(each => new IrIf(new IrTypeTest(left, each), new IrBlock([new IrReturn(Binary(IrBinaryOp.LogicalAnd, new IrTypeTest(right, each),
          new IrCall(this.DataEquals(this.DataClassOf(each)!), IrType.Bool, [new IrCast(each, left), new IrCast(each, right)])))]), null)),
        new IrReturn(new IrReferenceEquals(left, right))
      ];
    }), IrType.Bool, [a, b]);
  }

  /// <summary>The text of an object of a class with its own <c>toString</c>; <see langword="null"/> where it has none, refused where a class below its type has one.</summary>
  private IrExpr? OwnText(IrExpr value, KNode at) {
    if (this.AnyMember(value.Type, "toString") is { } text)
      return text.Result == IrType.String ? this.Invoke(text, value, [], at)
        : throw Refuse(KotlinFrontend.Type, at, $"the function 'toString' of '{text.Owner.Name}' returns {this.Spelled(text.Result)}, where Any's returns String");

    return this.SelectedBelow(value.Type, "toString")
      ? throw Refuse(KotlinFrontend.Type, at, $"the text of {this.An(value)}, below which a class writes its own toString, is outside the imported subset")
      : null;
  }

  /// <summary>Whether objects of a type, or of a class below it, compare by an <c>equals</c> or hash by a <c>hashCode</c> of their own.</summary>
  private bool HasOwnEquality(IrType type)
    => this.AnyMember(type, "equals") is not null || this.AnyMember(type, "hashCode") is not null || this.SelectedBelow(type, "equals") || this.SelectedBelow(type, "hashCode");

  /// <summary>
  /// The value of a class with a member of <c>Any</c> of its own (<see cref="IrClassType.DefineValue"/>): functions of
  /// the module that call its <c>equals</c>, <c>toString</c> and <c>hashCode</c>, so that a target makes them the
  /// class's own; <see langword="null"/> where the class has none of them.
  /// </summary>
  private (string? Equality, string? Text, string? Hash)? OwnValue(IrClassType type) {
    var self = IrType.Object(type);
    var (equals, text, hash) = (this.AnyMember(self, "equals"), this.AnyMember(self, "toString"), this.AnyMember(self, "hashCode"));
    if (equals is null && text is null && hash is null)
      return null;

    string Calling(Signature member, IrType result, bool pair) {
      var parameters = pair ? new[] { new IrLocal("a", self), new IrLocal("b", self) } : [new IrLocal("value", self)];
      return this.Helper($"{type.Name}.{member.Name} value", result, parameters, given => {
        var at = member.Declaration;
        IrExpr call = pair ? this.CalledEquals(member, Local(given[0]), Local(given[1]), at) : this.Invoke(member, Local(given[0]), [], at);
        return [new IrReturn(call)];
      });
    }

    return (equals is null || equals.Result != IrType.Bool ? null : this.Attempted(() => Calling(equals, IrType.Bool, true)),
      text is null || text.Result != IrType.String ? null : this.Attempted(() => Calling(text, IrType.String, false)),
      hash is null || hash.Result != IrType.I32 ? null : this.Attempted(() => Calling(hash, IrType.I32, false)));
  }

  #endregion

}
