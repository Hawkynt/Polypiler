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
  /// The type of pb36's <c>DIM x = value</c> (#4143), which names none: the one PB-Compiler's binder gives the
  /// value, <c>42</c> an <c>INTEGER</c>, <c>100000</c> a <c>LONG</c>, <c>K% + 1</c> a <c>LONG</c>, <c>1 / 3</c> a
  /// <c>SINGLE</c>, a fixed-length string one of its length, a constructor call <c>Type(args)</c> (#4180) its <c>TYPE</c>.
  /// </summary>
  private PbTypeRef InferredType(Parsing.PbVariable variable) {
    var value = variable.Initializer!;
    if (this.ConstructedBy(value) is { } constructed)
      return this.HasConstructor(constructed)
        ? new PbTypeRef(constructed.Name.ToUpperInvariant(), null, variable.At)
        : throw this.Unresolved(variable.At, $"TYPE {constructed.Name} has no constructor (a member SUB {constructed.Name}): write DIM {variable.Name} AS {constructed.Name}");
    var kind = this.InferredKind(value);
    if (kind is PbKind.Record or PbKind.Asciiz)
      throw this.Unsupported(variable.At, "DIM x = value of a record or an ASCIIZ string");
    if (kind != PbKind.Fixed)
      return new PbTypeRef(kind.ToString().ToUpperInvariant(), null, variable.At);
    var length = this.Expression(value).Type.Length;
    this.TakePending();
    return new PbTypeRef("STRING", new PbInteger(length, "", false, 1, variable.At), variable.At);
  }

  /// <summary>
  /// Refuses a <c>DIM x [AS type] = value</c> of a name the body has already, as pbc does: another declaration, a
  /// parameter, the function itself, or a statement before the <c>DIM</c>, whose value would be another variable's.
  /// </summary>
  private void RefuseInitializedTwice(IReadOnlyList<PbStatement> body, PbSignature? signature) {
    var declared = Walk(body).OfType<PbDim>().Where(dim => dim.Kind != PbDeclareKind.ReDim).SelectMany(dim => dim.Variables).Where(variable => !variable.IsArray).ToList();
    foreach (var variable in declared.Where(variable => variable.Initializer is not null)) {
      var isTaken = declared.Count(other => IsSame(other.Name, other.Suffix, variable)) > 1
        || signature is not null && (signature.IsFunction && string.Equals(signature.Name, variable.Name, StringComparison.OrdinalIgnoreCase)
          || signature.Parameters.Any(parameter => !parameter.Source.IsArray && IsSame(parameter.Source.Name, parameter.Source.Suffix, variable)))
        || NamesBefore(body, variable).Any(name => IsSame(name.Name, name.Suffix, variable));
      if (isTaken)
        throw this.Unresolved(variable.At, $"the variable '{variable.Name}{variable.Suffix}' is already declared, or named before its DIM with a value");
    }
  }

  private static bool IsSame(string name, string suffix, Parsing.PbVariable variable)
    => suffix == variable.Suffix && string.Equals(name, variable.Name, StringComparison.OrdinalIgnoreCase);

  /// <summary>The scalar names the statements of a body before the <c>DIM</c> of a variable hold, those of its own value among them.</summary>
  private static IEnumerable<PbName> NamesBefore(IReadOnlyList<PbStatement> body, Parsing.PbVariable variable) {
    foreach (var statement in Walk(body)) {
      if (statement is not PbDim dim) {
        // the condition of LOOP UNTIL and of ELSEIF belongs to a statement that starts before the DIM and stands after it
        foreach (var name in Read(statement).SelectMany(ScalarNames).Where(name => name.At.File != variable.At.File || name.At.Line <= variable.At.Line))
          yield return name;
        continue;
      }

      foreach (var other in dim.Variables) {
        var values = other.Bounds.SelectMany(bound => new[] { bound.Lower, bound.Upper }).Append(other.Initializer).Concat(other.Elements ?? []);
        foreach (var name in values.OfType<PbExpr>().SelectMany(ScalarNames))
          yield return name;
        if (other.At == variable.At && IsSame(other.Name, other.Suffix, variable))
          yield break;
      }
    }
  }

  /// <summary>The names of an expression that are variables by themselves, not an array's or a function's before its parentheses.</summary>
  private static IEnumerable<PbName> ScalarNames(PbExpr expression)
    => expression is PbCall { Target: PbName } call ? call.Arguments.SelectMany(ScalarNames) : Children(expression).SelectMany(ScalarNames).Concat(expression is PbName name ? [name] : []);

  /// <summary>The expressions a statement reads or writes, those of the statements for files too.</summary>
  private static IEnumerable<PbExpr> Read(PbStatement statement) => (statement switch {
    PbPrint print => Expressions(print).Append(print.File),
    PbWrite write => write.Items.Append(write.File),
    PbInputFile input => input.Targets.Append(input.File),
    PbOpen open => [open.Path, open.Number, open.Length],
    PbClose close => close.Numbers,
    PbRecordIo record => [record.File, record.Record, record.Variable],
    PbGetBytes get => [get.File, get.Count, get.Target],
    PbPutBytes put => [put.File, put.Value],
    PbSeek seek => [seek.File, seek.Position],
    PbKill kill => [kill.Path],
    PbSetEof end => [end.File],
    PbRename rename => [rename.From, rename.To],
    PbRaise raise => [raise.Code],
    _ => Expressions(statement).Cast<PbExpr?>()
  }).OfType<PbExpr>();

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
      // ABS keeps the type of its operand; CBYT's result is a WORD to the binder
      case PbCall { Target: PbName { Name: var name, Suffix: "" }, Arguments: [var operand] } when name.Equals("ABS", StringComparison.OrdinalIgnoreCase):
        return this.Typed(operand);
      case PbCall { Target: PbName { Name: var name, Suffix: "" }, Arguments: [_] } when name.Equals("CBYT", StringComparison.OrdinalIgnoreCase):
        return PbKind.Word;
      case PbTernary ternary:
        var (whenTrue, whenFalse) = (this.Typed(ternary.WhenTrue), this.Typed(ternary.WhenFalse));
        return this.Lowered(value) == PbKind.String ? PbKind.String : Widest(whenTrue, whenFalse);
      case PbCoalesce coalesce:
        var (held, otherwise) = (this.HeldKind(coalesce.Nullable), this.Typed(coalesce.Default));
        return held == PbKind.String ? held : Widest(held, otherwise);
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
    return operation is "+" or "-" or "*" && IsExact(left) && IsExact(right) ? this.Lowered(binary) : OperationKind(binary, left, right);
  }

  /// <summary>The kind of an operator on two numbers that is neither a comparison nor one of the exact <c>+ - *</c> (#4166), as the binder types it.</summary>
  internal static PbKind OperationKind(PbBinary binary, PbKind left, PbKind right)
    => binary.Operator.ToUpperInvariant() switch {
      "/" => DivideKind(binary, left, right),
      "^" => PbKind.Ext,
      "\\" or "MOD" => left == PbKind.Dword || right == PbKind.Dword ? PbKind.Dword : PromoteUnsigned(Widest(IntegralOf(left), IntegralOf(right))),
      "AND" or "OR" or "XOR" or "EQV" or "IMP" => Widest(IntegralOf(left), IntegralOf(right)),
      "<<" or ">>" or ">>>" or "<<>" or "<>>" => IntegralOf(left),
      _ => PromoteUnsigned(Widest(left, right))
    };

  /// <summary>
  /// The type a shift or a rotate works in, that of its left operand: the binder's where the lowering computes
  /// wider than the binder types - <c>(h??? XOR i%) &lt;&lt;&gt; 7</c> turns a <c>DWORD</c> - else the value's own,
  /// and a <c>LONG</c> for a real.
  /// </summary>
  private PbKind ShiftedKind(PbExpr operand, PbValue value) => operand switch {
    PbParenthesized parenthesized => this.ShiftedKind(parenthesized.Inner, value),
    PbUnary { Operator: "NOT" } or PbCall { Target: PbName } => IntegralOf(this.Typed(operand)),
    PbBinary { Operator: var op } when op.ToUpperInvariant() is "\\" or "MOD" or "AND" or "OR" or "XOR" or "EQV" or "IMP" => this.Typed(operand),
    _ => value.Type.IsInteger ? value.Type.Kind : PbKind.Long
  };

  private static PbType OfKind(PbKind kind) => kind switch {
    PbKind.Byte => PbType.Byte,
    PbKind.Word => PbType.Word,
    PbKind.Dword => PbType.Dword,
    PbKind.Integer => PbType.Integer,
    PbKind.Quad => PbType.Quad,
    _ => PbType.Long
  };

  /// <summary>The kind the lowering gives a value; what its lowering leaves pending is dropped, what was pending before it stays.</summary>
  private PbKind Lowered(PbExpr value) {
    var pending = this.TakePending();
    var kind = this.Expression(value).Type.Kind;
    this._pending = pending;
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
  internal static bool IsExact(PbKind kind) => kind is PbKind.Byte or PbKind.Word or PbKind.Integer or PbKind.Long or PbKind.Dword;

  private static bool IsReal(PbKind kind) => kind is PbKind.Single or PbKind.Double or PbKind.Ext;

  private static bool IsUnsigned(PbKind kind) => kind is PbKind.Byte or PbKind.Word or PbKind.Dword;

  private static int Size(PbKind kind) => kind switch {
    PbKind.Byte => 1,
    PbKind.Word or PbKind.Integer => 2,
    PbKind.Long or PbKind.Dword or PbKind.Single => 4,
    PbKind.Ext => 10,
    _ => 8
  };

  internal static (Int128 Low, Int128 High) FullRange(PbKind kind) {
    var bits = Size(kind) * 8;
    return IsUnsigned(kind) ? (Int128.Zero, (Int128.One << bits) - 1) : (-(Int128.One << (bits - 1)), (Int128.One << (bits - 1)) - 1);
  }

  /// <summary>The narrowest of <c>INTEGER</c>, <c>LONG</c> and <c>QUAD</c> that holds the range, never narrower than <c>INTEGER</c>.</summary>
  internal static PbKind Holding(Int128 low, Int128 high)
    => low >= short.MinValue && high <= short.MaxValue ? PbKind.Integer
      : low >= int.MinValue && high <= int.MaxValue ? PbKind.Long
      : PbKind.Quad;

  /// <summary>
  /// The wider of two kinds as PowerBASIC widens operands: with a real, a real of the wider precision, an integer
  /// counting as eight bytes; two integers of one signedness the wider; a <c>DWORD</c> or wider unsigned integer
  /// over a signed one no wider, else <c>LONG</c> or the signed one.
  /// </summary>
  internal static PbKind Widest(PbKind a, PbKind b) {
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

  internal static PbKind IntegralOf(PbKind kind) => IsReal(kind) ? PbKind.Long : kind;
}
