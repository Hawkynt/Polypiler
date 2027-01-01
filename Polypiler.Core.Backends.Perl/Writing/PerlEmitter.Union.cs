using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Perl;

public static partial class PerlEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// A node of the closed tagged unions (#3337). A value is the pair <c>[tag, payload]</c>, as of the dynamic
    /// type: a scalar of perl does not tell its members apart, a BigInt that fits 64 bits being the same plain
    /// integer as the Number of that value. Nothing changes a pair in place, so copies of a value share it.
    /// <see langword="null"/> for any other node.
    /// </summary>
    private string? UnionExpression(IrExpr expression) => expression switch {
      IrUnionOf made => $"[{made.Member.ToString(CultureInfo.InvariantCulture)}, {this.CopyIfStruct(made.Value.Type, this.EmitExpr(made.Value))}]",
      IrUnionTagOf tag => $"{this.EmitExpr(tag.Value)}->[0]",
      IrUnionValue { IsTested: true } payload => $"{this.EmitExpr(payload.Value)}->[1]",
      IrUnionValue payload => $"{this.HelperCall(PerlHelpers.Union)}({this.EmitExpr(payload.Value)}, {payload.Member.ToString(CultureInfo.InvariantCulture)})",
      IrBinary { Left.Type.UnionType: { } union } binary => this.UnionEquals(binary, union),
      _ => null
    };

    /// <summary>
    /// The comparison of two values of a union: the same member and equal payloads, a string by <c>eq</c> and any
    /// other by <c>==</c>, which compares an object by its reference. The helper takes the tags of the string
    /// members. A union with a struct member has no form, as <c>==</c> of the IR compares a struct field by field.
    /// </summary>
    private string UnionEquals(IrBinary binary, IrUnionType union) {
      if (union.Members.Any(member => (member.Underlying ?? member).IsStruct))
        return this.UnsupportedOp($"== of {union}");

      var texts = Enumerable.Range(0, union.Members.Count).Where(index => (union.Members[index].Underlying ?? union.Members[index]).IsString);
      IEnumerable<string> arguments = [this.EmitExpr(binary.Left), this.EmitExpr(binary.Right), .. texts.Select(index => index.ToString(CultureInfo.InvariantCulture))];
      var equal = $"{this.HelperCall(PerlHelpers.UnionEquals)}({string.Join(", ", arguments)})";
      return binary.Op == IrBinaryOp.Equal ? equal : $"({equal} ? 0 : 1)";
    }

  }

}
