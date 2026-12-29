using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Python.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Python;

public static partial class PythonEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// The Python type every value of a member of a union has, as <c>type(value)</c> answers it:
    /// <c>bool</c>, <c>int</c> for every integer and a BigInt, <c>float</c>, <c>str</c>, and <c>object</c> for a struct
    /// and an object (<c>None</c> included), which are told apart from the others as what is
    /// none of them; <see langword="null"/> for an optional member, whose <c>None</c> would be such a value.
    /// </summary>
    private static string? PythonKind(IrType member) => member switch {
      { IsOptional: true } => null,
      { Kind: IrTypeKind.Bool } => "bool",
      { IsInteger: true } => "int",
      { IsBigInt: true } => "int",
      { IsFloat: true } => "float",
      { IsString: true } => "str",
      _ => "object"
    };

    /// <summary>
    /// The Python type of each member of a union, where the types tell every member apart, so that a
    /// value of the union is the member's own value; <see langword="null"/> where two members share a
    /// type or one is optional, so that a value is the tuple <c>(tag, payload)</c> of the dynamic type.
    /// </summary>
    private static IReadOnlyList<string>? PythonKinds(IrUnionType union) {
      var kinds = union.Members.Select(PythonKind).ToList();
      return kinds.All(kind => kind is not null) && kinds.Distinct().Count() == kinds.Count ? [.. kinds.OfType<string>()] : null;
    }

    private static PyTuple KindTuple(IReadOnlyList<string> kinds) => new([.. kinds.Select(kind => (PyExpression)Name(kind))]);

    /// <summary>
    /// The nodes of the closed tagged unions (#1599): where Python's types tell the members apart, a
    /// value is the member's own value, its tag the index of its type (<c>_ply_union_tag</c>) and an
    /// untested payload checked by <c>_ply_union</c>; otherwise a value is <c>(tag, payload)</c>, its tag
    /// the first element and an untested payload checked by <c>_ply_variant</c>. Both raise the cast trap
    /// on another member, as the IR traps with <c>InvalidCast</c>.
    /// </summary>
    private PyExpression? UnionExpression(IrExpr expression) {
      var union = expression switch {
        IrUnionOf made => made.Union.UnionType,
        IrUnionTagOf tag => tag.Value.Type.UnionType,
        IrUnionValue value => value.Value.Type.UnionType,
        IrBinary { Left.Type.IsUnion: true } binary => binary.Left.Type.UnionType,
        _ => null
      };
      if (union is null)
        return null;

      var kinds = PythonKinds(union);
      switch (expression) {
        case IrUnionOf made when kinds is not null:
          return this.Expression(made.Value);
        case IrUnionOf made:
          return new PyTuple([Integer(made.Member, IrType.I32), this.Expression(made.Value)]);
        case IrUnionTagOf tag when kinds is not null:
          return this.Helper(PythonHelpers.UnionTag, this.Expression(tag.Value), KindTuple(kinds));
        case IrUnionTagOf tag:
          return new PySubscript(this.Expression(tag.Value), Integer(0, IrType.I32));
        case IrUnionValue { IsTested: true } value when kinds is not null:
          return this.Expression(value.Value);
        case IrUnionValue { IsTested: true } value:
          return new PySubscript(this.Expression(value.Value), Integer(1, IrType.I32));
        case IrUnionValue value when kinds is not null:
          return this.Helper(PythonHelpers.Union, this.Expression(value.Value), KindTuple(kinds), Integer(value.Member, IrType.I32));
        case IrUnionValue value:
          return this.Helper(PythonHelpers.Variant, this.Expression(value.Value), Integer(value.Member, IrType.I32));
        default:
          return this.UnionEquals((IrBinary)expression, union, kinds);
      }
    }

    /// <summary>
    /// The comparison of two values of a union: the same member, by its type or its tag, and equal
    /// payloads, an object by its identity. A union with a struct member has no form, as
    /// <c>==</c> of the IR compares a struct field by field.
    /// </summary>
    private PyExpression UnionEquals(IrBinary binary, IrUnionType union, IReadOnlyList<string>? kinds) {
      if (union.Members.Any(member => (member.Underlying ?? member).IsStruct))
        return this.Inexpressible($"== of {union}");

      var (left, right) = (this.Expression(binary.Left), this.Expression(binary.Right));
      var references = new PyTuple([.. union.Members.Select(member => (PyExpression)new PyBool((member.Underlying ?? member).IsObject))]);
      PyExpression equal = kinds is not null
        ? this.Helper(PythonHelpers.UnionEquals, left, right, KindTuple(kinds))
        : this.Helper(PythonHelpers.UnionPairEquals, left, right, references);
      return binary.Op == IrBinaryOp.Equal ? equal : new PyUnary("not", equal);
    }

    /// <summary>The annotation of a union: its members' annotations joined by <c>|</c> where their types tell them apart, else <c>tuple</c>.</summary>
    private PyExpression UnionAnnotation(IrUnionType union) {
      if (PythonKinds(union) is null)
        return new PyName("tuple");

      this._lazyAnnotations = true;
      return union.Members.Select(this.Annotation).Aggregate((left, right) => new PyBinary(left, "|", right));
    }

  }

}
