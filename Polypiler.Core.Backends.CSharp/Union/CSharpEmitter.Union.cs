using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.CSharp;

public static partial class CSharpEmitter {

  /// <summary>
  /// The union types whose values a module compares with <c>==</c> or <c>!=</c>, whose structs then
  /// declare the equality operators.
  /// </summary>
  private static HashSet<IrUnionType> ComparedUnions(IrModule module)
    => [.. module.Functions.SelectMany(function => Expressions(function.Body))
      .OfType<IrBinary>()
      .Where(binary => binary.Op is IrBinaryOp.Equal or IrBinaryOp.NotEqual && binary.Left.Type.IsUnion)
      .Select(binary => binary.Left.Type.UnionType!)];

  /// <summary>
  /// The comparisons of unions the backend has no form for: a union with a struct member, which
  /// <c>==</c> would have to compare field by field (ADR 0300; <c>docs/reference/unions.md</c>).
  /// </summary>
  private static IEnumerable<string> UnionProblems(IrModule module)
    => ComparedUnions(module).Where(union => union.Members.Any(member => (member.Underlying ?? member).IsStruct)).Select(union => $"== of {union}");

  private sealed partial class Writer {

    /// <summary>The structs of the unions the class names, in the order they were first named.</summary>
    private readonly Dictionary<IrUnionType, string> _unions = [];

    /// <summary>The unions the module compares, whose structs declare the equality operators.</summary>
    private HashSet<IrUnionType>? _comparedUnions;

    /// <summary>The name of the struct of a union, given the first time it is asked for: its members' names joined by <c>Or</c>, such as <c>Int32OrString</c>.</summary>
    private string UnionName(IrUnionType union) {
      if (this._unions.TryGetValue(union, out var known))
        return known;

      var name = string.Join("Or", union.Members.Select(this.ReadableName));
      var taken = this._taken.Concat(this._typeNames.Values).Concat(this._delegates.Values).Concat(this._unions.Values).Select(word => word.TrimStart('@')).ToHashSet();
      var chosen = name;
      for (var number = 2; taken.Contains(chosen); ++number)
        chosen = name + number;

      return this._unions[union] = chosen;
    }

    /// <summary>
    /// The nodes of the closed tagged unions: a value is made by the struct's factory of the member,
    /// <c>U.Of1(v)</c>; the tag is the struct's <c>byte</c> field, read as an <c>int</c>; a tested
    /// payload is the member's field, an untested one the accessor that throws
    /// <c>InvalidCastException</c> on another member, as the IR traps with <c>InvalidCast</c>.
    /// </summary>
    private (CsExpression Node, int Binding) Union(IrExpr expression) {
      switch (expression) {
        case IrUnionOf made:
          var factory = new CsMemberAccess(new CsName(this.UnionName(made.Union.UnionType!)), $"Of{made.Member}");
          return (new CsInvocation(factory, [this.Stored(made.Value)]) { Type = made.Type }, Primary);
        case IrUnionTagOf tag:
          return (new CsCast(new CsType("int"), new CsMemberAccess(this.Operand(tag.Value, Primary), "Tag")) { Type = IrType.I32 }, Cast);
        case IrUnionValue { IsTested: true } value:
          return (new CsMemberAccess(this.Operand(value.Value, Primary), $"Value{value.Member}") { Type = value.Type }, Primary);
        default:
          var untested = (IrUnionValue)expression;
          return (new CsInvocation(new CsMemberAccess(this.Operand(untested.Value, Primary), $"As{untested.Member}"), []) { Type = untested.Type }, Primary);
      }
    }

    /// <summary>
    /// The struct of every union the class named, beside the class: a <c>byte</c> tag and one field
    /// per member, a private constructor, a factory <c>Of&lt;i&gt;</c> and a checked accessor
    /// <c>As&lt;i&gt;</c> per member, and where the module compares two values of the union the
    /// equality members. It is a <c>readonly struct</c> where the language has one.
    /// </summary>
    private List<CsMember> Unions() {
      var declarations = new List<CsMember>();
      var inClass = this._inClass;
      this._inClass = false;
      // Writing a struct may name another union, of a member's type, which then follows it.
      for (var index = 0; index < this._unions.Count; ++index) {
        var (union, name) = this._unions.ElementAt(index);
        declarations.Add(this.UnionStruct(union, name));
      }

      this._inClass = inClass;
      return declarations;
    }

    private CsTypeDeclaration UnionStruct(IrUnionType union, string name) {
      var types = union.Members.Select(member => this.TypeName(member)).ToList();
      var members = new List<CsMember> { new CsField(["public", "readonly"], new CsType("byte"), "Tag", null) };
      for (var index = 0; index < types.Count; ++index)
        members.Add(new CsField(["public", "readonly"], new CsType(types[index]), $"Value{index}", null));

      // The constructor's parameters are spelled like the fields, but for the first letter.
      var fields = types.Select((type, index) => (Type: type, Field: $"Value{index}")).Prepend((Type: "byte", Field: "Tag")).ToList();
      static string Parameter(string field) => char.ToLowerInvariant(field[0]) + field[1..];
      members.Add(new CsConstructor(["private"], name, [.. fields.Select(field => new CsParameter(new CsType(field.Type), Parameter(field.Field)))], new CsBlock([
        .. fields.Select(field => (CsStatement)new CsExpressionStatement(new CsAssignment(Of("this", field.Field), "=", new CsName(Parameter(field.Field)))))
      ])) { Leading = CsTrivia.Blank });

      for (var index = 0; index < types.Count; ++index) {
        var member = index;
        var arguments = types.Select((type, other) => other == member ? (CsExpression)new CsName("value") : new CsDefaultExpression(new CsType(type))).Prepend(new CsIntegerLiteral(member));
        members.Add(Method(["public", "static"], name, $"Of{index}", [new CsParameter(new CsType(types[index]), "value")],
          new CsReturn(new CsObjectCreation(new CsType(name), [.. arguments]))) with { Leading = CsTrivia.Blank });
      }

      for (var index = 0; index < types.Count; ++index)
        members.Add(Method(["public"], types[index], $"As{index}", [],
          new CsIf(new CsBinary(Of("this", "Tag"), "!=", new CsIntegerLiteral(index)), new CsThrow(new CsObjectCreation(new CsType(Base + "InvalidCastException"), [])), null),
          new CsReturn(Of("this", $"Value{index}"))) with { Leading = CsTrivia.Blank });

      if ((this._comparedUnions ??= ComparedUnions(this._module)).Contains(union))
        members.AddRange(this.UnionEquality(union, name).Select(member => member with { Leading = CsTrivia.Blank }));

      return new CsTypeDeclaration(this.Has(CSharpFeature.ReadOnlyStruct) ? ["public", "readonly"] : ["public"], "struct", name, null, [], members) { OpenBlank = true };
    }

    /// <summary>
    /// The equality of two values of a union, as the IR's <c>==</c> compares them: the same member and
    /// equal payloads, a number by <c>==</c> (a NaN equals nothing), a string by its characters, an
    /// object by its identity; with <c>Equals(object)</c> and <c>GetHashCode()</c>, the tag, beside them.
    /// </summary>
    private IEnumerable<CsMember> UnionEquality(IrUnionType union, string name) {
      CsExpression Payloads(int index) {
        var member = union.Members[index];
        var (left, right) = ((CsExpression)Of("left", $"Value{index}"), (CsExpression)Of("right", $"Value{index}"));
        return (member.Underlying ?? member).IsObject
          ? new CsBinary(new CsCast(new CsType("object"), left), "==", new CsCast(new CsType("object"), right))
          : new CsBinary(left, "==", right);
      }

      CsExpression same = Payloads(union.Members.Count - 1);
      for (var index = union.Members.Count - 2; index >= 0; --index)
        same = new CsConditional(new CsBinary(Of("left", "Tag"), "==", new CsIntegerLiteral(index)), Payloads(index), same);

      IReadOnlyList<CsParameter> operands = [new CsParameter(new CsType(name), "left"), new CsParameter(new CsType(name), "right")];
      var equal = new CsBinary(new CsBinary(Of("left", "Tag"), "==", Of("right", "Tag")), "&&", new CsParenthesized(same));
      yield return Method(["public", "static"], "bool", "operator ==", operands, new CsReturn(equal));
      yield return Method(["public", "static"], "bool", "operator !=", operands, new CsReturn(new CsPrefixUnary("!", new CsParenthesized(new CsBinary(new CsName("left"), "==", new CsName("right"))))));
      yield return Method(["public", "override"], "bool", "Equals", [new CsParameter(new CsType("object"), "obj")], new CsReturn(new CsBinary(
        new CsIsType(new CsName("obj"), new CsType(name)), "&&", new CsBinary(new CsName("this"), "==", new CsCast(new CsType(name), new CsName("obj"))))));
      yield return Method(["public", "override"], "int", "GetHashCode", [], new CsReturn(Of("this", "Tag")));
    }

  }

}
