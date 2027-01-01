using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Net;

/// <summary>
/// The closed tagged unions (#1582, #1604) in Visual Basic .NET: a value of a union is an <c>Object</c>
/// that holds the member's value, which <c>Option Strict On</c> lets through only by explicit
/// conversions. The tag is the first member whose type the value has, read by <c>TypeOf … Is</c> in
/// a helper of the union (<c>PlyUnionTag1</c>); <c>Nothing</c> is the member that may be
/// <c>Nothing</c>. A tested payload is <c>DirectCast</c> to the member's type; an untested one goes
/// through the helper of the member (<c>PlyUnionAs1_0</c>), which throws an
/// <c>InvalidCastException</c> for another member, as the IR traps with <c>InvalidCast</c>; two values
/// are equal (<c>PlyUnionEquals1</c>) when they hold the same member and equal payloads. A union whose
/// members are not told apart so, two members of one .NET type or two that may be <c>Nothing</c>, is
/// refused by name.
/// </summary>
internal sealed partial class VbNetWriter {

  /// <summary>The unions the module names, in the order first named, with the names of their helpers.</summary>
  private readonly Dictionary<IrUnionType, UnionHelpers> _unions = [];

  /// <summary>The helpers of one union: the tag, the checked payload of each member read, the equality.</summary>
  private sealed class UnionHelpers(int number) {

    public int Number { get; } = number;

    public string? Tag { get; set; }

    public Dictionary<int, string> Values { get; } = [];

    public string? Equality { get; set; }

  }

  /// <summary>The helpers of a union; the union is checked the first time it is named.</summary>
  private UnionHelpers UnionOf(IrUnionType union) {
    if (this._unions.TryGetValue(union, out var known))
      return known;

    var names = union.Members.Select(this.MemberTypeName).ToList();
    if (!this.Has(VbNetCapabilities.UnionObject))
      this.Refuse(VisualBasicEmitter.TypeUnsupportedDescriptor, $"the union '{union}' has no Visual Basic representation in profile '{profile.Name}'");
    else if (names.Distinct(System.StringComparer.OrdinalIgnoreCase).Count() < names.Count || union.Members.Count(MayBeNothing) > 1)
      this.Refuse(VisualBasicEmitter.TypeUnsupportedDescriptor, $"the union '{union}' has members a Visual Basic Object cannot tell apart in profile '{profile.Name}'");
    return this._unions[union] = new(this._unions.Count + 1);
  }

  /// <summary>The .NET type a member's value has in the Object: an optional reference the reference's.</summary>
  private string MemberTypeName(IrType member) => this.TypeName(member);

  /// <summary>Whether a member's value may be <c>Nothing</c>, which no <c>TypeOf</c> tells: an object reference or an optional one.</summary>
  private static bool MayBeNothing(IrType member) => member.IsObject || member.IsOptional;

  /// <summary>A node of a union: a value made of a member, its tag or a payload.</summary>
  private VnExpression Union(IrExpr expression) {
    switch (expression) {
      case IrUnionOf made:
        this.UnionOf(made.Union.UnionType!);
        return new VnInvoke(new VnName("CObj"), [this.Expression(made.Value)]);
      case IrUnionTagOf tag:
        return new VnInvoke(new VnName(this.TagHelper(tag.Value.Type.UnionType!)), [this.Expression(tag.Value)]);
      case IrUnionValue { IsTested: true } value:
        return this.Cast(this.Expression(value.Value), value.Type);
      default:
        var untested = (IrUnionValue)expression;
        return new VnInvoke(new VnName(this.ValueHelper(untested.Value.Type.UnionType!, untested.Member)), [this.Expression(untested.Value)]);
    }
  }

  /// <summary><c>=</c> or <c>&lt;&gt;</c> of two values of a union.</summary>
  private VnExpression UnionEquality(IrBinary binary) {
    var equal = new VnInvoke(new VnName(this.EqualityHelper(binary.Left.Type.UnionType!)), [this.Expression(binary.Left), this.Expression(binary.Right)]);
    return binary.Op == IrBinaryOp.Equal ? equal : new VnUnary("Not", equal);
  }

  /// <summary>The value of an Object as a member's type: <c>DirectCast</c>, which unboxes a value type.</summary>
  private VnExpression Cast(VnExpression value, IrType member) => new VnInvoke(new VnName("DirectCast"), [value, new VnName(this.TypeName(member))]);

  private string TagHelper(IrUnionType union) {
    var helpers = this.UnionOf(union);
    return helpers.Tag ??= this.Take($"PlyUnionTag{helpers.Number}");
  }

  private string ValueHelper(IrUnionType union, int member) {
    var helpers = this.UnionOf(union);
    this.TagHelper(union);
    if (!helpers.Values.TryGetValue(member, out var name))
      helpers.Values[member] = name = this.Take($"PlyUnionAs{helpers.Number}_{member}");
    return name;
  }

  private string EqualityHelper(IrUnionType union) {
    var helpers = this.UnionOf(union);
    this.TagHelper(union);
    return helpers.Equality ??= this.Take($"PlyUnionEquals{helpers.Number}");
  }

  /// <summary>The helpers of every union the module named.</summary>
  private IEnumerable<VnMethod> UnionMethods() {
    foreach (var (union, helpers) in this._unions) {
      if (helpers.Tag is not { } tag)
        continue;

      var value = new VnName("o");
      var body = new List<VnStatement>();
      for (var index = 0; index < union.Members.Count; ++index)
        if (MayBeNothing(union.Members[index]))
          body.Add(new VnIf(new VnBinary(value, "Is", new VnLiteral("Nothing")), [new VnReturn(Literal(IrType.I32, index))], null));
      for (var index = 0; index < union.Members.Count - 1; ++index)
        body.Add(new VnIf(new VnTypeOf(value, this.TypeName(union.Members[index])), [new VnReturn(Literal(IrType.I32, index))], null));
      body.Add(new VnReturn(Literal(IrType.I32, union.Members.Count - 1)));
      yield return new VnMethod("Private", tag, [new("o", "Object")], "Integer", body);

      foreach (var (member, name) in helpers.Values.OrderBy(pair => pair.Key))
        yield return new VnMethod("Private", name, [new("o", "Object")], this.TypeName(union.Members[member]), [
          new VnIf(new VnBinary(new VnInvoke(new VnName(tag), [value]), "<>", Literal(IrType.I32, member)), [new VnThrow(new VnNew("System.InvalidCastException", []))], null),
          new VnReturn(this.Cast(value, union.Members[member]))
        ]);

      if (helpers.Equality is { } equality)
        yield return this.EqualityMethod(union, equality, tag);
    }
  }

  /// <summary>
  /// The equality of two values of a union, as the IR's <c>==</c> compares them: the same member and
  /// equal payloads, a number by <c>=</c> (a NaN equals nothing), a string, optional or not, ordinally,
  /// an object by its identity; a struct member is refused, as in the C# backend.
  /// </summary>
  private VnMethod EqualityMethod(IrUnionType union, string name, string tag) {
    var (a, b) = (new VnName("a"), new VnName("b"));
    var body = new List<VnStatement> {
      new VnIf(new VnBinary(new VnInvoke(new VnName(tag), [a]), "<>", new VnInvoke(new VnName(tag), [b])), [new VnReturn(new VnLiteral("False"))], null)
    };
    for (var index = 0; index < union.Members.Count; ++index) {
      var member = union.Members[index];
      var (left, right) = (this.Cast(a, member), this.Cast(b, member));
      VnExpression same = (member.Underlying ?? member) switch {
        { IsString: true } => new VnInvoke(new VnName("System.String.Equals"), [left, right]),
        { IsObject: true } => new VnBinary(a, "Is", b),
        { IsStruct: true } => this.Inexpressible($"== of {union}"),
        _ => new VnBinary(left, "=", right)
      };
      body.Add(new VnIf(new VnBinary(new VnInvoke(new VnName(tag), [a]), "=", Literal(IrType.I32, index)), [new VnReturn(same)], null));
    }

    body.Add(new VnReturn(new VnLiteral("False")));
    return new VnMethod("Private", name, [new("a", "Object"), new("b", "Object")], "Boolean", body);
  }

}
