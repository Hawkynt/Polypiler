using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// What an assignment, <c>INCR</c>, <c>SWAP</c>, <c>READ</c> or a parameter passed by reference reaches:
/// a variable, an element of an array or a field of either.
/// </summary>
internal abstract class PbPlace(PbType type) {

  public PbType Type { get; } = type;

  /// <summary>The place as an IR expression that is a place: what a field of it is read through and a reference binds.</summary>
  public abstract IrExpr Expression { get; }

  public IrExpr Load() => this.Expression;

  public abstract IrStmt Store(IrExpr value);

  public IrExpr Reference() => new IrRef(this.Expression);

  /// <summary>The places of the fields of a record, <see langword="null"/> for a scalar.</summary>
  public virtual IReadOnlyDictionary<string, PbPlace>? Fields => null;

}

/// <summary>A record: the places of its fields.</summary>
internal sealed class PbRecordPlace(PbType type, IReadOnlyDictionary<string, PbPlace> fields) : PbPlace(type) {

  public override IReadOnlyDictionary<string, PbPlace> Fields { get; } = fields;

  public override IrExpr Expression => throw new InvalidOperationException("a record is no value");

  public override IrStmt Store(IrExpr value) => throw new InvalidOperationException("a record is no value");

}

/// <summary>A place already evaluated, as the operand of an expression built around it, so that its subscripts are evaluated once.</summary>
internal sealed record PbPlaced(PbPlace Place, PbAt At) : PbExpr(At);

internal sealed class PbSlotPlace(PbSlot slot) : PbPlace(slot.Type) {

  public PbSlot Slot { get; } = slot;

  public override IrExpr Expression => this.Slot.Load();

  public override IrStmt Store(IrExpr value) => this.Slot.Store(value);

}

/// <summary>One of the elements of an array field, which a subscript that is no constant selects: read by a chain of conditionals, written by a switch.</summary>
internal sealed class PbSelectPlace(PbType type, IReadOnlyList<PbPlace> elements, IrExpr selector) : PbPlace(type) {

  public override IrExpr Expression {
    get {
      var value = elements[^1].Expression;
      for (var index = elements.Count - 2; index >= 0; --index)
        value = new IrConditional(new IrBinary(IrBinaryOp.Equal, selector, new IrConst(IrType.I32, index)), elements[index].Expression, value);
      return value;
    }
  }

  public override IrStmt Store(IrExpr value)
    => new IrSwitch(selector, [.. elements.Select((element, index) => new IrSwitchSection([index], false, new IrBlock([element.Store(value)])))]);

}

internal sealed class PbElementPlace(PbArray array, IrExpr index) : PbPlace(array.Element) {

  public override IrExpr Expression => new IrArrayLoad(array.Storage.Load(), index);

  public override IrStmt Store(IrExpr value) => new IrStore(array.Storage.Load(), index, value);

}

internal sealed partial class PbLowerer {

  /// <summary>The statements an expression needs before it, which the statement that holds it emits first: the temporaries of arguments passed by reference.</summary>
  private List<IrStmt> _pending = [];

  private List<IrStmt> TakePending() {
    var pending = this._pending;
    this._pending = [];
    return pending;
  }

  #region Constants

  private static IrConst Int32(long value) => new(IrType.I32, value);

  private static IrConst Truth(bool value) => new(IrType.Bool, value ? 1 : 0);

  private static IrExpr Double(double value) => new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, value));

  private static IrIntrinsic Intrinsic(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  /// <summary>Whether an expression is a constant the lowering folds: literals, equates, members of an <c>ENUM</c> and operators on them.</summary>
  private bool IsConstant(PbExpr expression) => expression switch {
    PbInteger or PbFloat or PbString => true,
    PbName name => name.Name.StartsWith('%') || name.Suffix.Length == 0 && this._members.ContainsKey(name.Name),
    PbParenthesized parenthesized => this.IsConstant(parenthesized.Inner),
    PbUnary unary => this.IsConstant(unary.Operand),
    PbBinary binary => this.IsConstant(binary.Left) && this.IsConstant(binary.Right),
    PbTernary ternary => this.Constant(ternary) is not null,
    _ => false
  };

  #endregion

  #region Values

  /// <summary>The value of an expression.</summary>
  private PbValue Expression(PbExpr expression) => expression switch {
    PbInteger literal => IntegerLiteral(literal),
    PbFloat literal => FloatLiteral(literal),
    PbString literal => new(new IrStrConst(literal.Value), PbType.String),
    PbAsmCondition condition => this.AsmCondition(condition),
    PbParenthesized parenthesized => this.Expression(parenthesized.Inner),
    PbName name when this.BackingOf(name) is { } backing => this.Expression(backing),
    PbName name when this.IsNothing(name) => throw this.Unresolved(name.At, NothingIsNoValue),
    PbName name => this.NameValue(name),
    PbCall { Target: PbMember member } call when this.MethodOf(member) is { } method => this.CallValue(new PbCall(new PbName(method, member.Suffix, member.At), [member.Target, .. call.Arguments], call.At)),
    PbMember member when this.MethodOf(member) is { } method => this.CallValue(new PbCall(new PbName(method, member.Suffix, member.At), [member.Target], member.At)),
    PbCall { Target: PbMember } call => this.ValueAt(this.PlaceOf(call), call.At),
    PbCall call => this.CallValue(call),
    PbMember member => this.ValueAt(this.PlaceOf(member), member.At),
    PbUnary unary => this.Unary(unary),
    PbBinary binary => this.Binary(binary),
    PbResult => this.Read(this.PlaceOf(expression)!),
    PbTernary ternary => this.Ternary(ternary),
    PbCoalesce coalesce => this.Coalesce(coalesce),
    PbNullMember member => this.NullMember(member),
    PbPlaced placed => this.ValueAt(placed.Place, placed.At),
    PbAny => throw this.Unresolved(expression.At, "ANY stands only in INSTR, TALLY, EXTRACT$ and REMOVE$"),
    PbDeref deref => this.Deref(deref) is { Fields: null } target ? this.Read(target) : throw this.Unresolved(deref.At, "a record is no value here"),
    _ => throw this.Unsupported(expression.At, expression.GetType().Name)
  };

  internal static PbValue IntegerLiteral(PbInteger literal) {
    if (PbType.OfSuffix(literal.Suffix) is { } typed) {
      if (typed.IsFloat)
        return new(Double(literal.Value), typed.Kind == PbKind.Single ? PbType.WideSingle : PbType.Double);
      return new(new IrConst(typed.Ir, IrOperators.Wrap(typed.Ir, literal.Value)), typed);
    }

    // A literal written in a radix is the bit pattern of the narrowest type its digits fit: &HFFFF is the INTEGER -1.
    if (literal.Radix) {
      var type = literal.Bits <= 16 ? PbType.Integer : literal.Bits <= 32 ? PbType.Long : PbType.Quad;
      return new(new IrConst(type.Ir, IrOperators.Wrap(type.Ir, literal.Value)), type);
    }

    var fitting = literal.Value is >= short.MinValue and <= short.MaxValue ? PbType.Integer
      : literal.Value is >= int.MinValue and <= int.MaxValue ? PbType.Long : PbType.Quad;
    return new(new IrConst(fitting.Ir, literal.Value), fitting);
  }

  private static PbValue FloatLiteral(PbFloat literal) {
    // A literal without a suffix is a SINGLE when its digits and its magnitude fit a normal one, as
    // PB-Compiler's parser types it (Syntax/Parser.Expressions.cs, InferFloatSuffix).
    var magnitude = Math.Abs(literal.Value);
    var fits = magnitude == 0 || magnitude is <= float.MaxValue and >= 1.1754943508222875e-38;
    var single = literal.Suffix == "!" || (literal.Suffix.Length == 0 && literal.Digits <= 7 && fits);
    return single ? new(Double((float)literal.Value), PbType.WideSingle) : new(Double(literal.Value), literal.Suffix == "##" ? PbType.Ext : PbType.Double);
  }

  /// <summary>A number as a floating-point value of an <c>f64</c>, tagged with the precision PowerBASIC gives it.</summary>
  private static PbValue AsFloat(PbValue value) {
    if (value.Type.IsFloat)
      return value.Expr.Type == IrType.F64 ? value : new(new IrConvert(IrType.F64, value.Expr), value.Type.Kind == PbKind.Single ? PbType.WideSingle : value.Type);
    var tag = IsNarrow(value.Type) ? PbType.WideSingle : PbType.Double;
    return new(value.Expr is IrConst constant ? Double(constant.Type.IsSigned || constant.Value >= 0 ? constant.Value : (ulong)constant.Value) : new IrConvert(IrType.F64, value.Expr), tag);
  }

  /// <summary>The integer types an <c>i32</c> holds every value of.</summary>
  private static bool IsNarrow(PbType type) => type.Kind is PbKind.Integer or PbKind.Byte or PbKind.Word;

  /// <summary>A number as an integer: a real rounded to the nearest, a tie to the even one.</summary>
  private static PbValue AsInteger(PbValue value) {
    if (value.Type.IsInteger)
      return value;
    var wide = AsFloat(value).Expr;
    return new(new IrConvert(IrType.I64, Intrinsic(IrIntrinsicOp.RoundEven, IrType.F64, wide), IrConversion.Saturate), PbType.Quad);
  }

  /// <summary>An integer widened to an <c>i32</c> or an <c>i64</c>.</summary>
  private static IrExpr Widen(PbValue value, IrType wide) {
    if (value.Expr.Type == wide)
      return value.Expr;
    return value.Expr is IrConst constant ? new IrConst(wide, IrOperators.Wrap(wide, constant.Value)) : new IrConvert(wide, value.Expr);
  }

  /// <summary>
  /// The real type of an integer <c>+</c>, <c>-</c> or <c>*</c>: <c>SINGLE</c> when both operands are of two bytes
  /// or are such sums themselves, <c>DOUBLE</c> otherwise, a <c>QUAD</c> operand excepted, as PB-Compiler's binder
  /// types them (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e, Semantics/Binder.cs,
  /// ArithmeticResultType; LGPL-3.0-or-later).
  /// </summary>
  private static PbKind? ShownOf(PbValue left, PbValue right) {
    if (left.Type.Shown is not null || right.Type.Shown is not null)
      return left.Type.Shown == PbKind.Single && right.Type.Shown == PbKind.Single ? PbKind.Single : PbKind.Double;
    if (left.Type.Kind == PbKind.Quad || right.Type.Kind == PbKind.Quad)
      return null;
    return IsNarrow(left.Type) && IsNarrow(right.Type) ? PbKind.Single : PbKind.Double;
  }

  /// <summary>The real kind of a value, a sum of integers counted as the real it is; <see langword="null"/> for an integer.</summary>
  private static PbKind? RealKind(PbType type) => type.Shown ?? (type.IsFloat ? type.Kind : null);

  /// <summary>
  /// The precision of a sum, a difference or a product with a real: the wider of two reals, and with an integer at
  /// least a <c>DOUBLE</c>, as PB-Compiler's binder widens them (Semantics/Binder.cs, Widest).
  /// </summary>
  private static PbType SumOf(PbType left, PbType right) {
    var (a, b) = (RealKind(left), RealKind(right));
    if (a is PbKind.Ext or PbKind.Bcd || b is PbKind.Ext or PbKind.Bcd)
      return PbType.Ext;
    return a == PbKind.Single && b == PbKind.Single ? PbType.WideSingle : PbType.Double;
  }

  /// <summary>
  /// The precision of a quotient: of two integers <c>SINGLE</c> when both are of two bytes, <c>DOUBLE</c>
  /// otherwise; of an integer and a real the real's; of two reals the wider (Semantics/Binder.cs, DivideResultType).
  /// </summary>
  private static PbType QuotientOf(PbType left, PbType right) {
    var (a, b) = (RealKind(left), RealKind(right));
    if (a is null && b is null)
      return IsNarrow(left) && IsNarrow(right) ? PbType.WideSingle : PbType.Double;
    if (a is PbKind.Ext or PbKind.Bcd || b is PbKind.Ext or PbKind.Bcd)
      return PbType.Ext;
    return (a ?? b) == PbKind.Single && (b ?? a) == PbKind.Single ? PbType.WideSingle : PbType.Double;
  }

  private static PbType WideOf(PbValue left, PbValue right) => IsNarrow(left.Type) && IsNarrow(right.Type) ? PbType.Long : PbType.Quad;

  private PbValue Unary(PbUnary unary) {
    var operand = this.Expression(unary.Operand);
    if (!operand.Type.IsNumeric)
      throw this.Mismatch(unary.At, unary.Operator, operand.Type);
    if (unary.Operator == "NOT") {
      var integer = AsInteger(operand);
      var wide = IsNarrow(integer.Type) ? PbType.Long : PbType.Quad;
      return new(new IrUnary(IrUnaryOp.BitNot, Widen(integer, wide.Ir)), wide);
    }

    if (operand.Type.IsFloat) {
      var real = AsFloat(operand);
      return new(new IrUnary(IrUnaryOp.Negate, real.Expr), real.Type);
    }

    if (this.Exact && IsExactValue(operand)) {
      // A suffixed literal keeps its suffix's type while the negated value fits it: -1& is a LONG, -1 an INTEGER.
      var (low, high) = RangeOf(operand);
      if (unary.Operand is PbInteger { Suffix: not "" } && FullRange(operand.Type.Kind) is var full && -high >= full.Low && -high <= full.High)
        return new(new IrConst(operand.Type.Ir, (long)-high), operand.Type);
      return Exactly((-high, -low), wide => new IrUnary(IrUnaryOp.Negate, Widen(operand, wide)), operand.Expr is IrConst known ? -(Int128)known.Value : null);
    }

    if (operand.Expr is IrConst constant)
      return Folded(-constant.Value, operand.Type);

    var type = operand.Type.Kind is PbKind.Integer or PbKind.Byte or PbKind.Word or PbKind.Long ? PbType.Long : PbType.Quad;
    return new(new IrUnary(IrUnaryOp.Negate, Widen(operand, type.Ir)), type);
  }

  /// <summary>
  /// A folded integer constant: of the type of its operands when it fits that type - <c>-1&amp;</c> is
  /// the <c>LONG</c> -1 - else of the next wider of <c>INTEGER</c>, <c>LONG</c> and <c>QUAD</c>.
  /// </summary>
  private static PbValue Folded(long value, PbType least) {
    var type = least.Kind is PbKind.Integer && value is >= short.MinValue and <= short.MaxValue ? PbType.Integer
      : least.Kind is PbKind.Integer or PbKind.Long && value is >= int.MinValue and <= int.MaxValue ? PbType.Long
      : PbType.Quad;
    return new(new IrConst(type.Ir, value), type);
  }

  /// <summary>Whether pb36 computes with a value exactly: an integer of at most four bytes, not a sum PowerBASIC 3.5 keeps as a real.</summary>
  private static bool IsExactValue(PbValue value) => IsExact(value.Type.Kind) && value.Type.Shown is null;

  /// <summary>The values a value can take: an exact operation's or those of a named constant's type, a literal's own, else those of its type.</summary>
  private static (Int128 Low, Int128 High) RangeOf(PbValue value)
    => value.Range ?? (value.Expr is IrConst constant ? (constant.Value, constant.Value) : FullRange(value.Type.Kind));

  /// <summary>
  /// pb36's integer <c>+ - *</c> (#4166): computed exactly, of the narrowest of <c>INTEGER</c>, <c>LONG</c> and
  /// <c>QUAD</c> that holds every result its operands allow, as PB-Compiler's binder types it (ExactIntegerType).
  /// </summary>
  private static PbValue ExactArithmetic(string op, IrBinaryOp arithmetic, PbValue left, PbValue right) {
    var range = ExactRange(op, RangeOf(left), RangeOf(right));
    Int128? known = left.Expr is IrConst x && right.Expr is IrConst y ? op switch { "+" => (Int128)x.Value + y.Value, "-" => (Int128)x.Value - y.Value, _ => (Int128)x.Value * y.Value } : null;
    return Exactly(range, wide => new IrBinary(arithmetic, Widen(left, wide), Widen(right, wide)), known);
  }

  /// <summary>The results pb36's exact <c>+ - *</c> can have over operands of two ranges.</summary>
  internal static (Int128 Low, Int128 High) ExactRange(string op, (Int128 Low, Int128 High) a, (Int128 Low, Int128 High) b) {
    Int128[] corners = [a.Low * b.Low, a.Low * b.High, a.High * b.Low, a.High * b.High];
    return op switch {
      "+" => (a.Low + b.Low, a.High + b.High),
      "-" => (a.Low - b.High, a.High - b.Low),
      _ => (corners.Min(), corners.Max())
    };
  }

  /// <summary>
  /// An exact result in the integer type that holds its range: a constant folded, else the operation computed at
  /// 32 bits or, for a <c>QUAD</c>, 64, so that no operand wraps on the way, and narrowed to that type.
  /// </summary>
  private static PbValue Exactly((Int128 Low, Int128 High) range, Func<IrType, IrExpr> computed, Int128? known) {
    var type = Holding(range.Low, range.High) switch { PbKind.Integer => PbType.Integer, PbKind.Long => PbType.Long, _ => PbType.Quad };
    if (known is { } constant)
      return new(new IrConst(type.Ir, (long)constant), type) { Range = range.Low == range.High ? null : range };
    var result = computed(type.Ir == IrType.I64 ? IrType.I64 : IrType.I32);
    return new(result.Type == type.Ir ? result : new IrConvert(type.Ir, result), type) { Range = range };
  }

  /// <summary>The type two folded integers are folded into at least: <c>INTEGER</c> of two narrow ones, <c>LONG</c> of two that a <c>LONG</c> holds.</summary>
  private static PbType Least(PbType left, PbType right)
    => IsNarrow(left) && IsNarrow(right) ? PbType.Integer : left.Kind is not (PbKind.Quad or PbKind.Dword) && right.Kind is not (PbKind.Quad or PbKind.Dword) ? PbType.Long : PbType.Quad;

  private PbRefusal Mismatch(PbAt at, string operation, PbType type) => this.Unresolved(at, $"type mismatch: '{operation}' does not take a {type}");

  private PbValue Binary(PbBinary binary) {
    if (binary.Operator is "=" or "<>" && this.WholeRecord(binary.Left) is { } left)
      return this.RecordComparison(binary, left);
    var (a, b) = (this.Expression(binary.Left), this.Expression(binary.Right));
    // An integer literal that an INTEGER holds counts as one of two bytes in arithmetic, whatever its suffix,
    // as PB-Compiler's binder counts it (Semantics/Binder.cs, EffectiveDivideWidth).
    if (binary.Operator is "+" or "-" or "*" or "/")
      (a, b) = (Small(binary.Left, a), Small(binary.Right, b));
    if (IsShift(binary.Operator) && !a.Type.IsString && !b.Type.IsString)
      return this.ShiftValue(binary.Operator, a, OfKind(this.ShiftedKind(binary.Left, a)), b);
    // The result of arithmetic is a value of the x87, which compares with a DWORD as a real does, signed
    if (Relation(binary.Operator) is not null) {
      if (b.Type.Kind == PbKind.Dword && Computed(binary.Left) && a.Type.IsInteger)
        a = AsFloat(a);
      if (a.Type.Kind == PbKind.Dword && Computed(binary.Right) && b.Type.IsInteger)
        b = AsFloat(b);
    }

    return this.Operate(binary.Operator, a, b, binary.At);
  }

  private static PbValue Small(PbExpr expression, PbValue value)
    => expression is PbInteger { Value: >= short.MinValue and <= short.MaxValue } literal && value.Expr is IrConst && value.Type.IsInteger && value.Type.Shown is null
      ? new(new IrConst(IrType.I16, literal.Value), PbType.Integer)
      : value;

  /// <summary>Whether an expression is arithmetic: a negation, or <c>+</c>, <c>-</c>, <c>*</c>, <c>\</c>, <c>MOD</c> and the like.</summary>
  private static bool Computed(PbExpr expression) => expression switch {
    PbParenthesized parenthesized => Computed(parenthesized.Inner),
    PbUnary { Operator: "-" } => true,
    PbBinary { Operator: var op } => op is "+" or "-" or "*" or "/" or "\\" or "^" || op.Equals("MOD", StringComparison.OrdinalIgnoreCase),
    _ => false
  };

  /// <summary>A binary operator applied to two values.</summary>
  private PbValue Operate(string written, PbValue left, PbValue right, PbAt at) {
    var op = written.ToUpperInvariant();
    var binary = (Operator: written, At: at);
    if (left.Type.IsString || right.Type.IsString) {
      if (!left.Type.IsString || !right.Type.IsString)
        throw this.Unresolved(binary.At, $"type mismatch: '{binary.Operator}' of a {left.Type} and a {right.Type}");
      if (op == "+")
        return this.Limited(Concat(this.Unlimited(left.Expr), this.Unlimited(right.Expr)));
      if (Relation(op) is { } relation)
        return Comparison(new IrBinary(relation, Intrinsic(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, left.Expr, right.Expr), Int32(0)));
      throw this.Mismatch(binary.At, binary.Operator, PbType.String);
    }

    switch (op) {
      case "+" or "-" or "*": {
        var arithmetic = op switch { "+" => IrBinaryOp.Add, "-" => IrBinaryOp.Subtract, _ => IrBinaryOp.Multiply };
        if (left.Type.IsFloat || right.Type.IsFloat)
          return new(new IrBinary(arithmetic, AsFloat(left).Expr, AsFloat(right).Expr), SumOf(left.Type, right.Type));
        if (this.Checked(op, left, right) is { } checkedValue)
          return checkedValue;
        if (this.Exact && IsExactValue(left) && IsExactValue(right))
          return ExactArithmetic(op, arithmetic, left, right);
        var wide = WideOf(left, right);
        var (a, b) = (Widen(left, wide.Ir), Widen(right, wide.Ir));
        if (a is IrConst x && b is IrConst y) {
          var folded = op switch { "+" => x.Value + y.Value, "-" => x.Value - y.Value, _ => x.Value * y.Value };
          var constant = Folded(folded, Least(left.Type, right.Type));
          return constant with { Type = constant.Type with { Shown = ShownOf(left, right) } };
        }

        return new(new IrBinary(arithmetic, a, b), wide with { Shown = ShownOf(left, right) });
      }

      case "/":
        return new(new IrBinary(IrBinaryOp.Divide, AsFloat(left).Expr, AsFloat(right).Expr), QuotientOf(left.Type, right.Type));
      case "^":
        return new(Intrinsic(IrIntrinsicOp.Pow, IrType.F64, AsFloat(left).Expr, AsFloat(right).Expr), PbType.Ext);
      case "\\" or "MOD": {
        var (a, b) = (AsInteger(left), AsInteger(right));
        var wide = WideOf(a, b);
        return new(new IrBinary(op == "MOD" ? IrBinaryOp.Remainder : IrBinaryOp.Divide, Widen(a, wide.Ir), Widen(b, wide.Ir)), wide);
      }

      case "AND" or "OR" or "XOR" or "EQV" or "IMP": {
        var (a, b) = (AsInteger(left), AsInteger(right));
        var wide = WideOf(a, b);
        var (x, y) = (Widen(a, wide.Ir), Widen(b, wide.Ir));
        IrExpr result = op switch {
          "AND" => new IrBinary(IrBinaryOp.And, x, y),
          "OR" => new IrBinary(IrBinaryOp.Or, x, y),
          "XOR" => new IrBinary(IrBinaryOp.Xor, x, y),
          "EQV" => new IrUnary(IrUnaryOp.BitNot, new IrBinary(IrBinaryOp.Xor, x, y)),
          _ => new IrBinary(IrBinaryOp.Or, new IrUnary(IrUnaryOp.BitNot, x), y)
        };
        return new(result, wide);
      }
    }

    var compared = Relation(op)!.Value;
    if (left.Type.IsFloat || right.Type.IsFloat)
      return Comparison(new IrBinary(compared, AsFloat(left).Expr, AsFloat(right).Expr));
    // A DWORD has no signed type of its width, so a comparison with one runs unsigned on 32 bits and
    // reads the other side as unsigned - 4000000000 > -1 is false - unless a QUAD widens it, as
    // PB-Compiler compares (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e,
    // Ir/IrLowering.cs, the comparison type; LGPL-3.0-or-later). Every other pair of integers compares
    // signed at a width that holds both, which keeps a WORD or a BYTE positive.
    if ((left.Type.Kind == PbKind.Dword || right.Type.Kind == PbKind.Dword) && left.Type.Kind != PbKind.Quad && right.Type.Kind != PbKind.Quad)
      return Comparison(new IrBinary(compared, Unsigned(left), Unsigned(right)));
    var common = WideOf(left, right);
    return Comparison(new IrBinary(compared, Widen(left, common.Ir), Widen(right, common.Ir)));
  }

  private static bool IsShift(string operation) => operation is "<<" or ">>" or ">>>" or "<<>" or "<>>";

  /// <summary>
  /// pb36's <c>&lt;&lt;</c>, <c>&gt;&gt;</c>, <c>&gt;&gt;&gt;</c>, <c>&lt;&lt;&gt;</c> and <c>&lt;&gt;&gt;</c> (#4233) in the
  /// type of the left operand, every count defined (docs/PB36-LANGUAGE.md, "Shift and rotate operators"): a
  /// rotate turns by the count modulo the width, <c>&lt;&lt;</c> and <c>&gt;&gt;&gt;</c> by a count at or past it give
  /// 0, <c>&gt;&gt;</c> 0 or -1 by the sign, a negative count reading as a large unsigned one. <c>&gt;&gt;</c> is
  /// logical for a <c>BYTE</c>, <c>WORD</c> and <c>DWORD</c>. An operand the result needs more than once stands
  /// in it more than once where it is plain; any other goes to a helper, so that both are evaluated once, in
  /// their place among the operands around them.
  /// </summary>
  private PbValue ShiftValue(string op, PbValue left, PbType type, PbValue right) {
    var bits = type.Ir.Bits;
    var unsigned = bits switch { 8 => IrType.U8, 16 => IrType.U16, 32 => IrType.U32, _ => IrType.I64 };
    var arithmetic = op == ">>" && type.Ir.IsSigned;
    // the operand in its own type; a logical shift and a rotate move its bits as an unsigned number
    var value = Narrowed(AsInteger(left), arithmetic || op == "<<" ? type.Ir : unsigned);
    var count = Widen(AsInteger(right), IrType.I64);
    PbValue Result(IrExpr shifted) => new(new IrConvert(type.Ir, shifted), type);

    if (count is IrConst { Value: var by }) {
      var within = (ulong)by < (ulong)bits;
      var turn = (int)(by & (bits - 1));
      if (value is IrConst { Value: var constant })
        return new(new IrConst(type.Ir, IrOperators.Wrap(type.Ir, Shifted(op, constant, turn, within, bits, arithmetic))), type);
      if (arithmetic)
        return Result(new IrBinary(IrBinaryOp.ShiftRight, value, Int32(within ? turn : bits - 1)));
      if (within && op is "<<" or ">>" or ">>>")
        return Result(new IrBinary(op == "<<" ? IrBinaryOp.ShiftLeft : IrBinaryOp.ShiftRightLogical, value, Int32(turn)));
    }

    if (!IsPlain(value) || !IsPlain(count)) {
      // a turn to the right is one to the left by the count negated, whatever the width
      var turned = op == "<>>" ? new IrBinary(IrBinaryOp.Subtract, new IrConst(IrType.I64, 0), count) : count;
      var helper = op switch { "<<" => "PlyShl", "<<>" or "<>>" => "PlyRol", _ => arithmetic ? "PlySar" : "PlyShr" };
      return Result(this.CallHelper(helper, new(value, PbType.Quad), new(turned, PbType.Quad), new(Int32(bits), PbType.Long)).Expr);
    }

    var amount = count is IrConst { Value: var known } ? Int32(known & (bits - 1)) : (IrExpr)new IrConvert(IrType.I32, new IrBinary(IrBinaryOp.And, count, new IrConst(IrType.I64, bits - 1)));
    if (op is "<<>" or "<>>") {
      var back = amount is IrConst { Value: var forward } ? Int32((bits - forward) & (bits - 1)) : (IrExpr)new IrBinary(IrBinaryOp.Subtract, Int32(bits), amount);
      var (up, down) = op == "<<>" ? (amount, back) : (back, amount);
      return Result(new IrBinary(IrBinaryOp.Or, new IrBinary(IrBinaryOp.ShiftLeft, value, up), new IrBinary(IrBinaryOp.ShiftRightLogical, value, down)));
    }

    var inside = new IrBinary(IrBinaryOp.Less, new IrConvert(IrType.U64, count), new IrConst(IrType.U64, bits));
    return Result(arithmetic
      ? new IrBinary(IrBinaryOp.ShiftRight, value, new IrConditional(inside, amount, Int32(bits - 1)))
      : new IrConditional(inside, new IrBinary(op == "<<" ? IrBinaryOp.ShiftLeft : IrBinaryOp.ShiftRightLogical, value, amount), new IrConst(IrType.I64, 0)));
  }

  /// <summary>An integer as an <c>i64</c> that holds its low bits read as a type.</summary>
  private static IrExpr Narrowed(PbValue value, IrType type) {
    if (value.Expr is IrConst constant)
      return new IrConst(IrType.I64, IrOperators.Wrap(type, constant.Value));
    var narrow = value.Expr.Type == type ? value.Expr : new IrConvert(type, value.Expr);
    return type == IrType.I64 ? narrow : new IrConvert(IrType.I64, narrow);
  }

  /// <summary>A shift or a rotate of a constant by a constant, before it is wrapped to its type.</summary>
  private static long Shifted(string op, long value, int turn, bool within, int bits, bool arithmetic) => op switch {
    "<<>" => (value << turn) | (long)((ulong)value >> ((bits - turn) & (bits - 1))),
    "<>>" => (value << ((bits - turn) & (bits - 1))) | (long)((ulong)value >> turn),
    ">>" when arithmetic => value >> (within ? turn : bits - 1),
    _ when !within => 0,
    "<<" => value << turn,
    _ => (long)((ulong)value >> turn)
  };

  /// <summary>Whether an operand may stand in a result twice: a constant or a variable, or a few operations on them without an effect.</summary>
  private static bool IsPlain(IrExpr value) => IrPurity.IsPure(value) && Nodes(value) <= 8;

  /// <summary>A result that reads a value more than once: one with an effect is evaluated once, in its place.</summary>
  private IrExpr ReadOnce(IrExpr value, Func<IrExpr, IrExpr> result) {
    if (IrPurity.IsPure(value))
      return result(value);
    var temporary = this._scope.Temporary(value.Type);
    return After([new IrAssign(temporary, value)], result(new IrLocalRef(temporary)));
  }

  private static int Nodes(IrExpr value) => 1 + IrPurity.Operands(value).Sum(Nodes);

  /// <summary>An integer of 32 bits or fewer as the <c>u32</c> of its low 32 bits.</summary>
  private static IrExpr Unsigned(PbValue value) => value.Expr switch {
    { Type.Kind: IrTypeKind.U32 } same => same,
    IrConst constant => new IrConst(IrType.U32, IrOperators.Wrap(IrType.U32, constant.Value)),
    var other => new IrConvert(IrType.U32, other, IrConversion.Wrap)
  };

  private static IrBinaryOp? Relation(string op) => op switch {
    "=" => IrBinaryOp.Equal,
    "<>" or "><" => IrBinaryOp.NotEqual,
    "<" => IrBinaryOp.Less,
    "<=" or "=<" => IrBinaryOp.LessOrEqual,
    ">" => IrBinaryOp.Greater,
    ">=" or "=>" => IrBinaryOp.GreaterOrEqual,
    _ => null
  };

  /// <summary>A truth value as PowerBASIC gives it, the <c>INTEGER</c> -1 or 0.</summary>
  private static PbValue Comparison(IrExpr condition)
    => new(new IrConditional(condition, new IrConst(IrType.I16, -1), new IrConst(IrType.I16, 0)), PbType.Integer);

  /// <summary>Two strings one after the other: one concatenation of all the parts, adjacent constants joined.</summary>
  private static IrExpr Concat(IrExpr left, IrExpr right) {
    static IEnumerable<IrExpr> Parts(IrExpr text) => text is IrIntrinsic { Op: IrIntrinsicOp.StrConcat } concat ? concat.Arguments : [text];
    var parts = new List<IrExpr>();
    foreach (var part in Parts(left).Concat(Parts(right))) {
      if (part is IrStrConst { Value: "" })
        continue;
      if (part is IrStrConst next && parts.Count > 0 && parts[^1] is IrStrConst previous)
        parts[^1] = new IrStrConst(previous.Value + next.Value);
      else
        parts.Add(part);
    }

    return parts.Count switch {
      0 => new IrStrConst(""),
      1 => parts[0],
      _ => Intrinsic(IrIntrinsicOp.StrConcat, IrType.String, [.. parts])
    };
  }

  /// <summary>
  /// pb36's <c>IF(c, a, b)</c> (#4198): the common type of the arms - the wider of two numbers, a string of two
  /// strings - evaluated only on the side the condition takes. The statements an arm needs first (the temporary
  /// of an argument passed by reference) stay with the arm. A constant condition is its arm.
  /// </summary>
  private PbValue Ternary(PbTernary ternary) {
    var before = this.TakePending();
    var condition = this.Condition(ternary.Condition);
    condition = After(this.TakePending(), condition);
    this._pending = before;
    return this.Choice(condition, () => this.Expression(ternary.WhenTrue), _ => this.Expression(ternary.WhenFalse), ternary.At);
  }

  /// <summary>A choice between two values, each with the statements it needs; the second may depend on the type of the first.</summary>
  private PbValue Choice(IrExpr condition, Func<PbValue> first, Func<PbType, PbValue> second, PbAt at) {
    var before = this.TakePending();
    var (whenTrue, truePending) = (first(), this.TakePending());
    var (whenFalse, falsePending) = (second(whenTrue.Type), this.TakePending());
    if (whenTrue.Type.IsString != whenFalse.Type.IsString)
      throw this.Unresolved(at, "ternary IF() branches must be both numeric or both string");
    var type = whenTrue.Type.IsString ? PbType.String
      : this.TypeOf("", "", new PbTypeRef(Widest(whenTrue.Type.Kind, whenFalse.Type.Kind).ToString().ToUpperInvariant(), null, at), at);
    var a = this.Converted(whenTrue, type, at);
    truePending.AddRange(this.TakePending());
    var b = this.Converted(whenFalse, type, at);
    falsePending.AddRange(this.TakePending());
    this._pending = before;
    (a, b) = (After(truePending, a), After(falsePending, b));
    return new(condition is IrBinary { Op: IrBinaryOp.NotEqual, Left: IrConst value, Right: IrConst zero } ? value.Value != zero.Value ? a : b : new IrConditional(condition, a, b), type);
  }

  /// <summary>The truth of a condition: a number that is not zero.</summary>
  private IrExpr Condition(PbExpr expression) {
    // AND and OR of relations whose right side calls nothing are the logical operators: both give the same truth, and short-circuiting skips nothing observable.
    if (expression is PbBinary { Operator: var op } binary && op.ToUpperInvariant() is "AND" or "OR" && IsRelation(binary.Left) && IsRelation(binary.Right) && !this.Calls(binary.Right))
      return new IrBinary(op.ToUpperInvariant() == "AND" ? IrBinaryOp.LogicalAnd : IrBinaryOp.LogicalOr, this.Condition(binary.Left), this.Condition(binary.Right));
    if (expression is PbParenthesized parenthesized)
      return this.Condition(parenthesized.Inner);
    if (expression is PbUnary { Operator: "NOT" } not && IsRelation(not.Operand))
      return new IrUnary(IrUnaryOp.LogicalNot, this.Condition(not.Operand));
    return Truth(this.Expression(expression), this);
  }

  private static bool IsRelation(PbExpr expression) => expression switch {
    PbParenthesized parenthesized => IsRelation(parenthesized.Inner),
    PbBinary binary => Relation(binary.Operator) is not null || (binary.Operator.ToUpperInvariant() is "AND" or "OR" && IsRelation(binary.Left) && IsRelation(binary.Right)),
    PbUnary { Operator: "NOT" } not => IsRelation(not.Operand),
    _ => false
  };

  private bool Calls(PbExpr expression) => expression switch {
    PbCall => true,
    PbName => true,
    PbParenthesized parenthesized => this.Calls(parenthesized.Inner),
    PbUnary unary => this.Calls(unary.Operand),
    PbBinary binary => this.Calls(binary.Left) || this.Calls(binary.Right),
    PbTernary ternary => this.Calls(ternary.Condition) || this.Calls(ternary.WhenTrue) || this.Calls(ternary.WhenFalse),
    PbCoalesce coalesce => this.Calls(coalesce.Nullable) || this.Calls(coalesce.Default),
    PbNullMember member => this._memberFunctions.Contains(member.Name) || this.Calls(member.Nullable),
    PbMember member => this._memberFunctions.Contains(member.Name) || this.Calls(member.Target),
    _ => false
  };

  private static IrExpr Truth(PbValue value, PbLowerer owner) {
    if (value.Expr is IrConditional { WhenTrue: IrConst { Value: 0 }, WhenFalse: IrConst { Value: -1 } } inverse)
      return new IrUnary(IrUnaryOp.LogicalNot, inverse.Condition);
    if (value.Expr is IrConditional { WhenTrue: IrConst { Value: -1 }, WhenFalse: IrConst { Value: 0 } } relation)
      return relation.Condition;
    if (!value.Type.IsNumeric)
      throw owner.Mismatch(default, "a condition", value.Type);
    var tested = IsNarrow(value.Type) ? Widen(value, IrType.I32) : value.Expr;
    var zero = tested.Type.IsFloat ? (IrExpr)new IrConst(tested.Type, IrOperators.Bits(tested.Type, 0)) : new IrConst(tested.Type, 0);
    return new IrBinary(IrBinaryOp.NotEqual, tested, zero);
  }

  #endregion

  #region Conversions

  /// <summary>The value an <c>ASCIIZ * n</c> string holds of a text: the characters before the first NUL, at most <paramref name="length"/> - 1.</summary>
  private static string Asciiz(string text, int length) {
    var end = text.IndexOf('\0', StringComparison.Ordinal);
    var value = end < 0 ? text : text[..end];
    return value.Length < length ? value : value[..(length - 1)];
  }

  /// <summary>A value converted to the type of a variable it is stored into: a real rounded into an integer, a string padded into a fixed one.</summary>
  private IrExpr Converted(PbValue value, PbType target, PbAt at, bool traps = false) {
    target = target.Stored;
    if (target.Kind == PbKind.Record || value.Type.Kind == PbKind.Record)
      throw this.Unresolved(at, $"type mismatch: a {value.Type} is assigned to a {target}");

    if (target.IsString) {
      if (!value.Type.IsString)
        throw this.Unresolved(at, $"type mismatch: a {value.Type} is assigned to a string");
      if (target.Kind == PbKind.Fixed && !(value.Type.Kind == PbKind.Fixed && value.Type.Length == target.Length))
        return value.Expr is IrStrConst constant
          ? new IrStrConst(constant.Value.Length >= target.Length ? constant.Value[..target.Length] : constant.Value.PadRight(target.Length))
          : this.CallHelper("PlyFix", new PbValue(value.Expr, PbType.String), new PbValue(Int32(target.Length), PbType.Long)).Expr;
      if (target.Kind == PbKind.Asciiz && !(value.Type.Kind == PbKind.Asciiz && value.Type.Length <= target.Length))
        return value.Expr is IrStrConst text
          ? new IrStrConst(Asciiz(text.Value, target.Length))
          : this.CallHelper("PlyAsciiz", new PbValue(value.Expr, PbType.String), new PbValue(Int32(target.Length), PbType.Long)).Expr;
      return value.Expr;
    }

    if (!value.Type.IsNumeric)
      throw this.Unresolved(at, $"type mismatch: a {value.Type} is assigned to a {target}");

    if (target.Kind == PbKind.Fix)
      return value.Type.Kind == PbKind.Fix ? value.Expr : this.FixOf(value);
    value = Decoded(value, this);

    if (target.IsFloat) {
      if (value.Expr is IrConst constant && !value.Type.IsFloat)
        return new IrConst(target.Ir, IrOperators.Bits(target.Ir, constant.Value));
      if (value.Expr is IrConst real && real.Type == IrType.F64 && target.Ir == IrType.F32)
        return new IrConst(IrType.F32, IrOperators.Bits(IrType.F32, (float)BitConverter.Int64BitsToDouble(real.Value)));
      return value.Expr.Type == target.Ir ? value.Expr : new IrConvert(target.Ir, value.Expr);
    }

    var integer = AsInteger(value).Expr;
    if (integer.Type == target.Ir)
      return integer;
    if (traps || value.Type.Traps)
      return new IrConvert(target.Ir, integer, IrConversion.Trap);
    return integer is IrConst folded ? new IrConst(target.Ir, IrOperators.Wrap(target.Ir, folded.Value)) : new IrConvert(target.Ir, integer);
  }

  /// <summary>An integer argument as an <c>i32</c>: an index, a count, a position.</summary>
  private IrExpr Index(PbExpr expression) => this.Converted(this.Expression(expression), PbType.Long, expression.At);

  #endregion

  #region Names

  /// <summary>The key a name with a suffix reaches in a scope: its own, or the name declared with <c>AS</c>.</summary>
  private string KeyOf(PbScope scope, string name, string suffix) {
    if (suffix.Length == 0 && scope.Declared.TryGetValue(name, out var declared))
      return declared;
    var type = PbType.OfSuffix(suffix) ?? this.Default(name);
    return PbScope.Key(name, type);
  }

  /// <summary>A variable by name: of the scope, a shared one of the main program, or a new one of the scope.</summary>
  private PbSlot Variable(string name, string suffix, PbAt at) {
    var scope = this._scope;
    if (this._helper && name.Equals("PLYCOL", StringComparison.OrdinalIgnoreCase))
      return this.Column;
    if (this._helper && name.Equals("PLYIOSTATUS", StringComparison.OrdinalIgnoreCase))
      return this.IoStatus;
    if (this._helper && name.Equals("PLYERR", StringComparison.OrdinalIgnoreCase))
      return this.ErrorCode;
    if (this._helper && name.StartsWith("PLYG", StringComparison.OrdinalIgnoreCase))
      return this.HelperGlobal(name, suffix);
    if (suffix.Length == 0 && this.Internal(name) is { } internalVariable)
      return internalVariable;

    var key = this.KeyOf(scope, name, suffix);
    if (scope.Variables.TryGetValue(key, out var variable))
      return variable;

    if (suffix.Length > 0 && PbType.OfSuffix(suffix) is null)
      throw this.Unresolved(at, $"the suffix '{suffix}' names no type");
    if (scope.IsMain)
      return this.MainVariable(name, suffix, key, at);

    // A procedure sees the main program's variables declared SHARED; a DEF FN sees all of them.
    var mainKey = this.KeyOf(this._main, name, suffix);
    if (this._main.Variables.TryGetValue(mainKey, out var shared) && (this._main.Shared.Contains(mainKey) || scope.Signature!.IsDefFn))
      return shared;
    if (scope.Signature!.IsDefFn)
      return this.MainVariable(name, suffix, mainKey, at);

    var type = PbType.OfSuffix(suffix) ?? this.Default(name);
    var created = scope.NewVariable(name, type, false, at);
    scope.Variables[key] = created;
    return created;
  }

  /// <summary>A variable of the main program that a statement names first.</summary>
  private PbSlot MainVariable(string name, string suffix, string key, PbAt at) {
    var type = PbType.OfSuffix(suffix) ?? this.Default(name);
    var created = this._main.NewVariable(name, type, false, at);
    this._main.Variables[key] = created;
    return created;
  }

  /// <summary>An array by name: of the scope, or a shared one of the main program; <see langword="null"/> for a name that is no array.</summary>
  private PbArray? ArrayOf(string name, string suffix) {
    // The arrays of the file table: PLYTMODE&, PLYTDATA$ and the like.
    if (this._helper && name.StartsWith("PLYT", StringComparison.Ordinal))
      return this.FileTable(name, suffix);
    if (this._helper && name.Equals("PLYMEM", StringComparison.Ordinal))
      return this.Memory;
    var scope = this._scope;
    var key = suffix.Length == 0 && scope.DeclaredArrays.TryGetValue(name, out var declared) ? declared : PbScope.Key(name, PbType.OfSuffix(suffix) ?? this.Default(name));
    if (scope.Arrays.TryGetValue(key, out var array))
      return array;
    if (scope.IsMain)
      return null;
    var mainKey = suffix.Length == 0 && this._main.DeclaredArrays.TryGetValue(name, out var mainDeclared) ? mainDeclared : key;
    return this._main.Arrays.TryGetValue(mainKey, out var shared) && (this._main.Shared.Contains("()" + mainKey) || scope.Signature!.IsDefFn) ? shared : null;
  }

  /// <summary>The name a function's body gives its result by: a <c>TYPE</c> member's own name, else the function's.</summary>
  private static string ResultName(PbSignature function) => function.Source.Member ?? function.Source.Template ?? function.Name;

  /// <summary>
  /// The procedure a pb36 <c>o.F</c> or <c>o.F(a)</c> calls (#4177): the <c>FUNCTION</c> member <c>F</c> of the
  /// <c>TYPE</c> of <c>o</c>, where that has no field <c>F</c>; <see langword="null"/> for a field and for any other
  /// value.
  /// </summary>
  private string? MethodOf(PbMember member) {
    if (!this._memberFunctions.Contains(member.Name) || this.OperandType(member.Target)?.Record is not { } record || record.Fields.ContainsKey(member.Name) || record.Arrays.ContainsKey(member.Name))
      return null;
    var method = record.Name + "." + member.Name;
    if (this.ProcedureOf(method) is { IsFunction: true })
      return method;
    var getter = record.Name + ".get_" + member.Name;
    return this.ProcedureOf(getter) is { Source.Accessor: "GET" } ? getter : null;
  }

  /// <summary>
  /// The call of the <c>PROPERTY SET</c> an assignment to <c>o.P</c> runs (#4178), where the <c>TYPE</c> of <c>o</c>
  /// has no field <c>P</c>; <see langword="null"/> for any other assignment.
  /// </summary>
  private PbCallStatement? SetterOf(PbAssign assign) {
    if (assign.Target is not PbMember member || this.OperandType(member.Target)?.Record is not { } record || record.Fields.ContainsKey(member.Name) || record.Arrays.ContainsKey(member.Name))
      return null;
    var setter = record.Name + ".set_" + member.Name;
    if (this.ProcedureOf(setter) is { Source.Accessor: "SET" })
      return new(setter, member.Suffix, [member.Target, assign.Value], assign.At);
    return this.ProcedureOf(record.Name + ".get_" + member.Name) is { Source.Accessor: "GET" }
      ? throw this.Unresolved(assign.At, $"the property {member.Name} of the TYPE {record.Name} has no PROPERTY SET")
      : null;
  }

  /// <summary>
  /// The constructor call a pb36 <c>r = Type(args)</c> is (#4180): the member <c>SUB Type</c> of the record's
  /// <c>TYPE</c> called with <c>r</c> as <c>THIS</c>, which it overwrites in place; <see langword="null"/> for any
  /// other assignment.
  /// </summary>
  private PbCallStatement? ConstructorOf(PbAssign assign)
    => this.ConstructedBy(assign.Value) is { } record && this.OperandType(assign.Target)?.Record == record
      ? this.Construction(record, assign.Target, assign)
      : null;

  /// <summary>The call of the constructor of a <c>TYPE</c> on the record it overwrites, with the arguments of the value assigned.</summary>
  private PbCallStatement Construction(PbRecord record, PbExpr target, PbAssign assign)
    => this.HasConstructor(record)
      ? new(ConstructorName(record), "", [target, .. ((PbCall)assign.Value).Arguments], assign.At)
      : throw this.Unresolved(assign.At, $"TYPE {record.Name} has no constructor (a member SUB {record.Name})");

  /// <summary>The <c>TYPE</c> a value <c>Type(args)</c> constructs, <see langword="null"/> for any other value: an array or a procedure of that name is what it names.</summary>
  private PbRecord? ConstructedBy(PbExpr value)
    => this.Pb36 && value is PbCall { Target: PbName { Suffix: "" } called } && this.ProcedureOf(called.Name) is null && this.ArrayOf(called.Name, "") is null
      ? this._records.GetValueOrDefault(called.Name)
      : null;

  private static string ConstructorName(PbRecord record) => record.Name + "." + record.Name;

  private bool HasConstructor(PbRecord record) => this.ProcedureOf(ConstructorName(record)) is { IsFunction: false, Source.Member: not null };

  /// <summary>
  /// What <c>FIELD</c> stands for inside a pb36 property accessor (#4178): the hidden field of <c>THIS</c> that keeps
  /// the property's value; <see langword="null"/> for any other name and outside accessors.
  /// </summary>
  private PbMember? BackingOf(PbExpr expression)
    => expression is PbName { Suffix: "" } name && this._scope.Signature?.Source.Backing is { } backing && name.Name.Equals(Parsing.PbParser.FieldWord, StringComparison.OrdinalIgnoreCase)
      ? new(new PbName(Parsing.PbParser.Receiver, "", name.At), backing, name.At)
      : null;

  /// <summary>
  /// The type of the variable, element or field an operand names, <see langword="null"/> for any other: read from
  /// the declarations, so that asking for it evaluates none of its subscripts.
  /// </summary>
  private PbType? OperandType(PbExpr operand) {
    PbRecord? Holder(PbExpr target) => this.OperandType(target) is { } type ? type.Record ?? type.Overlaid : null;
    return operand switch {
      PbName { Name: var named } name when !named.StartsWith('%') && this.IsDeclared(name) => this.PlaceOf(name)?.Type,
      PbCall { Target: PbName array } => this.ArrayOf(array.Name, array.Suffix)?.Element,
      PbCall { Target: PbMember member } => Holder(member.Target)?.Arrays.GetValueOrDefault(member.Name)?.Element,
      PbMember member => Holder(member.Target)?.Fields.GetValueOrDefault(member.Name),
      PbPlaced placed => placed.Place.Type,
      _ => null
    };
  }

  /// <summary>
  /// A pb36 <c>o.M a</c> (#4177) as the call of the procedure <c>Type.M</c> with <c>o</c> first, which passes it
  /// by reference as <c>THIS</c>.
  /// </summary>
  private PbCallStatement MemberStatement(PbMemberCall call) {
    var record = this.OperandType(call.Receiver)?.Record ?? throw this.Unresolved(call.At, "member call on a non-TYPE value");
    var method = record.Name + "." + call.Name;
    return this.ProcedureOf(method) is { Source.Member: not null }
      ? new(method, call.Suffix, [call.Receiver, .. call.Arguments], call.At)
      : throw this.Unresolved(call.At, $"TYPE {record.Name} has no method {call.Name}");
  }

  /// <summary>The procedure a name calls, or <see langword="null"/>.</summary>
  private PbSignature? ProcedureOf(string name)
    => this._procedures.TryGetValue(name, out var signature) ? signature : this._helper && HelperProcedures.ContainsKey(name) ? this.Helper(name) : null;

  private PbValue NameValue(PbName name) {
    if (name.Name.StartsWith('%'))
      return this._equates.TryGetValue(name.Name, out var equate) ? equate : throw this.Unresolved(name.At, $"the equate {name.Name} is not defined");

    // Inside a FUNCTION its name without arguments is its result.
    if (this._scope.Signature is { IsFunction: true } function && this._scope.Result is { } result && ResultName(function).Equals(name.Name, StringComparison.OrdinalIgnoreCase) && this.SuffixMatches(function, name.Suffix))
      return new(result.Load(), result.Type);

    if (this.IsMember(name))
      return this._members[name.Name];

    if (this.ProcedureOf(name.Name) is { IsFunction: true } called && !this.IsVariable(name))
      return this.Call(called, [], name.At);

    if (this._helper && !this.IsVariable(name) && this.Primitive(name.Name.ToUpperInvariant() + name.Suffix, [], name.At) is { } primitive)
      return primitive;

    if (!this.IsVariable(name) && IsBuiltinName(name.Name.ToUpperInvariant() + name.Suffix))
      return this.Builtin(name.Name, name.Suffix, [], name.At)!.Value;

    var variable = this.Variable(name.Name, name.Suffix, name.At);
    return variable.Fields is null ? this.Read(variable) : this.ValueAt(SlotPlace(variable), name.At, $"the record '{name.Name}'");
  }

  private bool SuffixMatches(PbSignature function, string suffix) => suffix.Length == 0 || PbType.OfSuffix(suffix) is { } type && type.Stored == function.Returns;

  /// <summary>Whether a name is a variable the scope already has, which a procedure of the same name does not hide.</summary>
  private bool IsVariable(PbName name) => this._scope.Variables.ContainsKey(this.KeyOf(this._scope, name.Name, name.Suffix));

  /// <summary>Whether a name is a variable of the scope or, in a procedure, one of the main program, so that asking for it makes none.</summary>
  private bool IsDeclared(PbName name) => this.IsVariable(name) || !this._scope.IsMain && this._main.Variables.ContainsKey(this.KeyOf(this._main, name.Name, name.Suffix));

  /// <summary>Whether a name is a variable the scope already has or one of the main program it sees: a <c>SHARED</c> one, or any in a <c>DEF FN</c>.</summary>
  private bool SeesVariable(PbName name) {
    if (this.IsVariable(name))
      return true;
    var key = this.KeyOf(this._main, name.Name, name.Suffix);
    return this._main.Variables.ContainsKey(key) && (this._main.Shared.Contains(key) || this._scope.Signature is { IsDefFn: true });
  }

  private PbValue CallValue(PbCall call) {
    if (call.Target is not PbName name)
      throw this.Unsupported(call.At, "a call of something that is no name");

    if (this.ArrayOf(name.Name, name.Suffix) is { } array) {
      var place = this.Element(array, call.Arguments, call.At);
      return this.ValueAt(place, call.At, $"the record '{name.Name}(…)'");
    }

    if (this.ProcedureOf(name.Name) is { } procedure) {
      if (!procedure.IsFunction)
        throw this.Unresolved(call.At, $"the SUB '{name.Name}' gives no value");
      return this.Call(procedure, call.Arguments, call.At);
    }

    return this.Builtin(name.Name, name.Suffix, call.Arguments, call.At)
      ?? throw this.Unresolved(call.At, $"'{name.Name}{name.Suffix}' is neither an array nor a function");
  }

  /// <summary>An element of an array: the flat index of its subscripts.</summary>
  private PbPlace Element(PbArray array, IReadOnlyList<PbExpr> subscripts, PbAt at) {
    if (subscripts.Count != array.Rank)
      throw this.Unresolved(at, $"the array has {array.Rank} dimension(s), not {subscripts.Count}");
    var flat = this.Flat(array, subscripts);
    if (array.Segment is { } segment)
      return this.MemoryAt(array.Element, segment.Load(), Multiply(flat, Int32(SizeOf(array.Element))));
    if (array.Fields is null)
      return new PbElementPlace(array, flat);
    // The index of an element of a record is used by every field: computed once unless it is a variable or a constant.
    if (flat is not (IrConst or IrLocalRef or IrGlobalRef)) {
      var temporary = this._scope.Temporary(IrType.I32);
      this._pending.Add(new IrAssign(temporary, flat));
      flat = new IrLocalRef(temporary);
    }

    return this.ElementOf(array, flat);
  }

  /// <summary>
  /// The flat index of the subscripts of an element, the first subscript fastest, as PowerBASIC lays an array
  /// out: so that <c>REDIM PRESERVE</c> of the last dimension keeps the elements in their places and an array
  /// laid over memory has them where <c>PEEK</c> finds them. The subscripts are evaluated left to right.
  /// </summary>
  private IrExpr Flat(PbArray array, IReadOnlyList<PbExpr> subscripts) {
    var relative = new IrExpr[array.Rank];
    for (var dimension = 0; dimension < array.Rank; ++dimension)
      relative[dimension] = Subtract(this.Index(subscripts[dimension]), array.Bounds[dimension].Lower);
    var flat = relative[^1];
    for (var dimension = array.Rank - 2; dimension >= 0; --dimension)
      flat = Add(Multiply(flat, Length(array.Bounds[dimension].Lower, array.Bounds[dimension].Upper)), relative[dimension]);
    return flat;
  }

  /// <summary>
  /// An element of an array field: the field of the element a constant subscript names, or a selection among
  /// them by a subscript that is no constant, which raises error 9 out of the bounds as an array does.
  /// </summary>
  private PbPlace FieldElement(IReadOnlyDictionary<string, PbPlace> fields, PbArrayField array, IReadOnlyList<PbExpr> subscripts, PbAt at) {
    if (subscripts.Count != array.Bounds.Count)
      throw this.Unresolved(at, $"the array has {array.Bounds.Count} dimension(s), not {subscripts.Count}");

    IrExpr? flat = null;
    var stride = 1L;
    var outside = new List<IrExpr>();
    for (var dimension = 0; dimension < array.Bounds.Count; ++dimension) {
      var (lower, upper) = array.Bounds[dimension];
      var index = this.Index(subscripts[dimension]);
      if (index is IrConst { Value: var value }) {
        if (value < lower || value > upper)
          throw this.Unresolved(subscripts[dimension].At, $"the subscript {value} is out of the bounds {lower} TO {upper} of the array field");
      } else {
        if (index is not (IrLocalRef or IrGlobalRef)) {
          var temporary = this._scope.Temporary(IrType.I32);
          this._pending.Add(new IrAssign(temporary, index));
          index = new IrLocalRef(temporary);
        }

        outside.Add(new IrBinary(IrBinaryOp.Less, index, Int32(lower)));
        outside.Add(new IrBinary(IrBinaryOp.Greater, index, Int32(upper)));
      }

      var offset = Multiply(Subtract(index, Int32(lower)), Int32(stride));
      flat = flat is null ? offset : Add(flat, offset);
      stride *= upper - lower + 1;
    }

    var elements = array.Elements.Select(name => fields[name]).ToList();
    if (flat is IrConst { Value: var at0 })
      return elements[(int)at0];

    var raise = new IrThrow(new IrNew(IrType.Object(IrExceptionClass.IndexOutOfRangeException), IrExceptionClass.Constructor(IrExceptionClass.IndexOutOfRangeException, 0), []));
    this._pending.Add(new IrIf(outside.Aggregate((left, right) => new IrBinary(IrBinaryOp.LogicalOr, left, right)), new IrBlock([raise]), null));
    var selector = this._scope.Temporary(IrType.I32);
    this._pending.Add(new IrAssign(selector, flat!));
    return Selected(array.Element, elements, new IrLocalRef(selector));
  }

  private static PbPlace Selected(PbType type, IReadOnlyList<PbPlace> elements, IrExpr selector)
    => type.Record is { } record
      ? new PbRecordPlace(type, record.Ordered.ToDictionary(field => field.Name, field => Selected(field.Type, [.. elements.Select(element => element.Fields![field.Name])], selector), StringComparer.OrdinalIgnoreCase))
      : new PbSelectPlace(type, elements, selector);

  private PbPlace ElementOf(PbArray array, IrExpr index)
    => array.Fields is { } fields ? new PbRecordPlace(array.Element, fields.ToDictionary(field => field.Key, field => this.ElementOf(field.Value, index), StringComparer.OrdinalIgnoreCase)) : new PbElementPlace(array, index);

  private static PbPlace SlotPlace(PbSlot slot)
    => slot.Fields is { } fields ? new PbRecordPlace(slot.Type, fields.ToDictionary(field => field.Key, field => SlotPlace(field.Value), StringComparer.OrdinalIgnoreCase)) : slot.Memory ?? new PbSlotPlace(slot);

  private static IrExpr Length(IrExpr lower, IrExpr upper) => Add(Subtract(upper, lower), Int32(1));

  private static IrExpr Add(IrExpr left, IrExpr right) => (left, right) switch {
    (IrConst a, IrConst b) => Int32(a.Value + b.Value),
    _ => new IrBinary(IrBinaryOp.Add, left, right)
  };

  private static IrExpr Subtract(IrExpr left, IrExpr right) => (left, right) switch {
    (IrConst a, IrConst b) => Int32(a.Value - b.Value),
    (_, IrConst { Value: 0 }) => left,
    _ => new IrBinary(IrBinaryOp.Subtract, left, right)
  };

  private static IrExpr Multiply(IrExpr left, IrExpr right) => (left, right) switch {
    (IrConst a, IrConst b) => Int32(a.Value * b.Value),
    _ => new IrBinary(IrBinaryOp.Multiply, left, right)
  };

  /// <summary>
  /// The place an expression names, or <see langword="null"/> for one that is no variable, element or field: a
  /// member of an <c>ENUM</c> among them, unless the place is <paramref name="written"/>, which makes a variable of its name.
  /// </summary>
  private PbPlace? PlaceOf(PbExpr expression, bool written = false) {
    if (this.BackingOf(expression) is { } backing)
      return this.PlaceOf(backing, written);
    switch (expression) {
      case PbName { Name: var name } when name.StartsWith('%'):
        return null;
      case PbName name when this.IsNothing(name):
        throw this.Unresolved(name.At, NothingIsNoValue);
      case PbResult statement:
        // PowerBASIC 3.50 takes FUNCTION = only in a FUNCTION; elsewhere, in DEF FN too, it is error 446
        return this._scope.Signature is { IsFunction: true, IsDefFn: false }
          ? new PbSlotPlace(this._scope.Result!)
          : throw this.Unresolved(statement.At, "FUNCTION = stands only in a FUNCTION (PowerBASIC's error 446, FUNCTION expected)");
      case PbName name:
        if (this._scope.Signature is { IsFunction: true } function && this._scope.Result is { } result && ResultName(function).Equals(name.Name, StringComparison.OrdinalIgnoreCase) && this.SuffixMatches(function, name.Suffix))
          return new PbSlotPlace(result);
        if (this.ProcedureOf(name.Name) is not null && !this.IsVariable(name))
          return null;
        // RND, TIMER and the other functions of the run-time library are no variables PowerBASIC can assign.
        if (!this.IsVariable(name) && _runtimeFunctions.Contains(name.Name.ToUpperInvariant() + name.Suffix))
          return null;
        if (!written && this.IsMember(name))
          return null;
        return SlotPlace(this.Variable(name.Name, name.Suffix, name.At));
      case PbCall { Target: PbName name } call when this.ArrayOf(name.Name, name.Suffix) is { } array:
        return this.Element(array, call.Arguments, call.At);
      case PbMember member when this.Dotted(member) is { } dotted:
        return this.PlaceOf(dotted);
      case PbMember member when this.MethodOf(member) is not null:
      case PbCall { Target: PbMember called } when this.MethodOf(called) is not null:
        return null;
      case PbMember member:
        return this.FieldOf(this.PlaceOf(member.Target), member);

      case PbCall { Target: PbMember member } call: {
        var parent = this.PlaceOf(member.Target);
        if (parent is { Type.Overlaid: { } union } && union.Arrays.TryGetValue(member.Name, out var overlaid))
          return this.UnionElement(parent, overlaid, call.Arguments, call.At);
        if (parent?.Fields is not { } fields || !parent.Type.Record!.Arrays.TryGetValue(member.Name, out var array))
          throw this.Unresolved(call.At, $"'{member.Name}' is no array field of a record");
        return this.FieldElement(fields, array, call.Arguments, call.At);
      }

      case PbDeref deref:
        return this.Deref(deref);
      case PbPlaced placed:
        return placed.Place;
      case PbParenthesized:
        return null;
      default:
        return null;
    }
  }

  /// <summary>A field of a record or a union, <see langword="null"/> where the place is neither.</summary>
  private PbPlace? FieldOf(PbPlace? parent, PbMember member) {
    if (parent is { Type.Overlaid: { } union })
      return this.UnionField(parent, union, member);
    if (parent?.Fields is not { } fields)
      return null;
    if (parent.Type.Record!.Arrays.ContainsKey(member.Name))
      throw this.Unresolved(member.At, $"the array field '{member.Name}' takes subscripts");
    return fields.TryGetValue(member.Name, out var field) ? field : throw this.Unresolved(member.At, $"the TYPE {parent.Type.Record!.Name} has no field '{member.Name}'");
  }

  /// <summary>The place a statement writes, which must be one.</summary>
  private PbPlace Target(PbExpr expression) => this.PlaceOf(expression, written: true) ?? throw this.Unresolved(expression.At, "the target is no variable, array element or field");

  #endregion

  #region Calls

  /// <summary>A call of a procedure: an argument for a parameter it writes is passed by reference, a variable itself or a temporary of the value.</summary>
  private PbValue Call(PbSignature procedure, IReadOnlyList<PbExpr> arguments, PbAt at, List<IrStmt>? after = null) {
    if (arguments.Count != procedure.Parameters.Count) {
      // the record a TYPE member is called on is no argument its program wrote
      var hidden = procedure.Source.Member is null ? 0 : 1;
      throw this.Unresolved(at, $"'{procedure.Name}' takes {procedure.Parameters.Count - hidden} argument(s), not {arguments.Count - hidden}");
    }

    this.Request(procedure);

    var lowered = new List<IrExpr>();
    // the places in memory passed by reference, which are written back after the call
    var written = new List<IrStmt>();
    for (var index = 0; index < arguments.Count; ++index) {
      var (source, type, byVal) = procedure.Parameters[index];
      var argument = arguments[index];
      if (source.IsArray) {
        lowered.AddRange(this.ArrayArguments(procedure, index, argument));
        continue;
      }

      if (type.Record is { } record) {
        var whole = this.PlaceOf(argument);
        if (whole?.Type.Record != record)
          throw this.Unresolved(argument.At, $"'{procedure.Name}' takes a {record.Name} as its argument {index + 1}");
        if (!byVal && Leaves(whole).Any(leaf => leaf is PbSelectPlace))
          throw this.Unsupported(argument.At, "an element of an array field with a subscript that is no constant, passed to a procedure that writes it");
        lowered.AddRange(Leaves(whole).Select(leaf => byVal ? leaf.Load() : leaf is PbMemoryPlace or PbOverlayPlace ? this.Copied(leaf, written) : leaf.Reference()));
        continue;
      }

      if (byVal) {
        lowered.Add(this.Converted(this.Expression(argument), type, argument.At));
        continue;
      }

      if (this.Overridden(argument, type) is { } pointed) {
        lowered.Add(this.Copied(pointed, written));
        continue;
      }

      // a union is passed by reference as the string of its bytes; another fixed-length string is a copy
      if (this.PlaceOf(argument) is { } place && place.Type.Stored == type.Stored && (!place.Type.IsSized || place.Type.Overlaid is not null && place is not PbOverlayPlace)) {
        if (place is PbSelectPlace)
          throw this.Unsupported(argument.At, "an element of an array field with a subscript that is no constant, passed to a procedure that writes it");
        lowered.Add(place is PbMemoryPlace ? this.Copied(place, written) : place.Reference());
        continue;
      }

      var temporary = this._scope.Temporary(type.Stored.Ir);
      this._pending.Add(new IrAssign(temporary, this.Converted(this.Expression(argument), type, argument.At)));
      lowered.Add(new IrRef(new IrLocalRef(temporary)));
    }

    var returns = procedure.Returns ?? PbType.Integer;
    var called = new IrCall(procedure.IrName, procedure.Returns?.Ir ?? IrType.Void, lowered);
    if (written.Count == 0)
      return new(called, returns);
    if (after is not null) {
      after.AddRange(written);
      return new(called, returns);
    }

    // a function's value is taken before the places it was passed are written back
    var result = this._scope.Temporary(returns.Ir);
    this._pending.Add(new IrAssign(result, called));
    this._pending.AddRange(written);
    return new(new IrLocalRef(result), returns);
  }

  /// <summary>The places of the scalars of a record, field by field, or the place itself.</summary>
  private static IEnumerable<PbPlace> Leaves(PbPlace place)
    => place.Fields is { } fields ? place.Type.Record!.Ordered.SelectMany(field => Leaves(fields[field.Name])) : [place];

  /// <summary>A call of one of the frontend's helpers, whose parameters are all passed by value.</summary>
  private PbValue CallHelper(string name, params PbValue[] arguments) {
    // the memory of a program that calls the string manager holds the characters of its strings too
    var helper = this.Helper(this._callsStrings && name is "PlyAsmPeek" or "PlyAsmPoke" or "PlyPeek" or "PlyPoke" or "PlyPeekAt" or "PlyPokeAt" ? name + "S" : name);
    this.Request(helper);
    var lowered = arguments.Select((argument, index) => this.Converted(argument, helper.Parameters[index].Type, default)).ToList();
    return new(new IrCall(helper.IrName, helper.Returns?.Ir ?? IrType.Void, lowered), helper.Returns ?? PbType.Integer);
  }

  #endregion

}
