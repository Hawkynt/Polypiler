using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// The type pb36 gives a value that declares a variable or an array: <c>DIM x = value</c> and
/// <c>DIM a() = { ... }</c> without a suffix or an <c>AS</c> type. Converted from PB-Compiler's binder
/// (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e, Semantics/Binder.cs: ArithmeticResultType,
/// ExactIntegerType, IntegerRange, IntegerTypeHolding, DivideResultType, Widest). pb36 computes integer
/// <c>+ - *</c> and negation exactly, so such a value is of the narrowest of <c>INTEGER</c>, <c>LONG</c> and
/// <c>QUAD</c> that holds every result its operands allow, where PowerBASIC 3.5 computes them in floating point.
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>The kind pb36 declares a variable of from the value it starts with.</summary>
  private PbKind InferredKind(PbExpr value) => this.Typed(value);

  /// <summary>
  /// The element type of pb36's <c>DIM a() = { ... }</c> without a type: the widest of its values, each typed as
  /// <c>DIM x = value</c> types it, so <c>{1, 2, 3}</c> is <c>INTEGER</c>, <c>{1, 100000}</c> <c>LONG</c> and
  /// <c>{1, 2.5}</c> <c>DOUBLE</c>; values all strings make a <c>STRING</c> array.
  /// </summary>
  private PbTypeRef InferredElement(Parsing.PbVariable array, IReadOnlyList<PbExpr> values) {
    if (values.Count == 0)
      throw this.Unresolved(array.At, $"the array '{array.Name}' has no values to take its type from: give it a type (DIM {array.Name}() AS <type> = {{}})");
    var kinds = values.Select(this.InferredKind).ToList();
    if (kinds.Any(kind => kind == PbKind.String) && !kinds.All(kind => kind == PbKind.String))
      throw this.Unresolved(array.At, $"the array '{array.Name}' mixes strings and numbers: give it a type");
    return new PbTypeRef(kinds.Aggregate(Widest).ToString().ToUpperInvariant(), null, array.At);
  }

  /// <summary>
  /// The kind PB-Compiler's binder gives a value. Integer <c>+ - *</c> and negation are the lowering's own exact
  /// operations (#4166); the other operators are typed here as the binder types them, which the lowering, built
  /// for PowerBASIC 3.5's run time, does not always follow.
  /// </summary>
  private PbKind Typed(PbExpr value) {
    switch (value) {
      case PbParenthesized parenthesized:
        return this.Typed(parenthesized.Inner);
      case PbUnary { Operator: "NOT" } inversion:
        return IntegralOf(this.Typed(inversion.Operand));
      case PbBinary binary:
        return this.TypedBinary(binary);
      default:
        return this.Lowered(value);
    }
  }

  private PbKind TypedBinary(PbBinary binary) {
    var operation = binary.Operator.ToUpperInvariant();
    if (operation is "=" or "<>" or "<" or ">" or "<=" or ">=")
      return PbKind.Integer;
    var (left, right) = (this.Typed(binary.Left), this.Typed(binary.Right));
    if (left == PbKind.String || right == PbKind.String)
      return PbKind.String;
    return operation switch {
      "+" or "-" or "*" when IsExact(left) && IsExact(right) => this.Lowered(binary),
      "/" => DivideKind(binary, left, right),
      "^" => PbKind.Ext,
      "\\" or "MOD" => left == PbKind.Dword || right == PbKind.Dword ? PbKind.Dword : PromoteUnsigned(IntegralOf(Widest(left, right))),
      "AND" or "OR" or "XOR" or "EQV" or "IMP" => IntegralOf(Widest(left, right)),
      "<<" or ">>" or ">>>" or "<<>" or "<>>" => IsReal(left) ? PbKind.Quad : left,
      _ => PromoteUnsigned(Widest(left, right))
    };
  }

  /// <summary>The kind the lowering gives a value, which the pending statements of its lowering are not kept for.</summary>
  private PbKind Lowered(PbExpr value) {
    var kind = this.Expression(value).Type.Kind;
    this.TakePending();
    return kind;
  }

  /// <summary>
  /// PowerBASIC's division: a real operand gives its precision (two reals the wider), integers divide in
  /// <c>SINGLE</c> when both are two bytes or less, an integer literal that fits an <c>INTEGER</c> counting as two,
  /// and in <c>DOUBLE</c> otherwise.
  /// </summary>
  private static PbKind DivideKind(PbBinary division, PbKind left, PbKind right) {
    if (IsReal(left) || IsReal(right))
      return !IsReal(left) ? right : !IsReal(right) ? left : Size(left) >= Size(right) ? left : right;
    return Math.Max(DivideWidth(division.Left, left), DivideWidth(division.Right, right)) <= 2 ? PbKind.Single : PbKind.Double;
  }

  private static int DivideWidth(PbExpr operand, PbKind kind)
    => operand is PbInteger { Value: >= short.MinValue and <= short.MaxValue } ? 2 : Size(kind);

  /// <summary>Whether pb36 computes a value of the kind exactly in <c>+ - *</c> and negation: an integer of at most four bytes.</summary>
  private static bool IsExact(PbKind kind) => kind is PbKind.Byte or PbKind.Word or PbKind.Integer or PbKind.Long or PbKind.Dword;

  private static bool IsReal(PbKind kind) => kind is PbKind.Single or PbKind.Double or PbKind.Ext;

  private static bool IsUnsigned(PbKind kind) => kind is PbKind.Byte or PbKind.Word or PbKind.Dword;

  private static int Size(PbKind kind) => kind switch {
    PbKind.Byte => 1,
    PbKind.Word or PbKind.Integer => 2,
    PbKind.Long or PbKind.Dword or PbKind.Single => 4,
    PbKind.Ext => 10,
    _ => 8
  };

  private static (Int128 Low, Int128 High) FullRange(PbKind kind) {
    var bits = Size(kind) * 8;
    return IsUnsigned(kind) ? (Int128.Zero, (Int128.One << bits) - 1) : (-(Int128.One << (bits - 1)), (Int128.One << (bits - 1)) - 1);
  }

  /// <summary>The narrowest of <c>INTEGER</c>, <c>LONG</c> and <c>QUAD</c> that holds the range, never narrower than <c>INTEGER</c>.</summary>
  private static PbKind Holding(Int128 low, Int128 high)
    => low >= short.MinValue && high <= short.MaxValue ? PbKind.Integer
      : low >= int.MinValue && high <= int.MaxValue ? PbKind.Long
      : PbKind.Quad;

  /// <summary>
  /// The wider of two kinds as PowerBASIC widens operands: with a real, a real of the wider precision, an integer
  /// counting as eight bytes; two integers of one signedness the wider; a <c>DWORD</c> or wider unsigned integer
  /// over a signed one no wider, else <c>LONG</c> or the signed one.
  /// </summary>
  private static PbKind Widest(PbKind a, PbKind b) {
    if (IsReal(a) || IsReal(b)) {
      var size = Math.Max(IsReal(a) ? Size(a) : 8, IsReal(b) ? Size(b) : 8);
      return size <= 4 ? PbKind.Single : size <= 8 ? PbKind.Double : PbKind.Ext;
    }

    if (IsUnsigned(a) == IsUnsigned(b))
      return Size(a) >= Size(b) ? a : b;
    var (unsigned, signed) = IsUnsigned(a) ? (a, b) : (b, a);
    if (Size(unsigned) == 4 && Size(signed) <= 4)
      return unsigned;
    return Size(unsigned) >= Size(signed) ? PbKind.Long : signed;
  }

  /// <summary>PowerBASIC carries <c>BYTE</c> arithmetic in an <c>INTEGER</c> and <c>WORD</c> arithmetic in a <c>LONG</c>.</summary>
  private static PbKind PromoteUnsigned(PbKind kind) => kind switch {
    PbKind.Byte => PbKind.Integer,
    PbKind.Word => PbKind.Long,
    _ => kind
  };

  private static PbKind IntegralOf(PbKind kind) => IsReal(kind) ? PbKind.Long : kind;
}
