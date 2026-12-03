using System;
using System.Linq;
using Polypiler.Core.Analysis.Dynamic;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Semantics;

/// <summary>The kinds of Perl scalar an element of the lattice allows.</summary>
[Flags]
internal enum PerlKinds {

  /// <summary>No value.</summary>
  None = 0,

  /// <summary><c>undef</c>.</summary>
  Undef = 1,

  /// <summary>An integer, perl's IV.</summary>
  Integer = 2,

  /// <summary>A binary64, perl's NV.</summary>
  Float = 4,

  /// <summary>A string, perl's PV.</summary>
  String = 8,

  /// <summary>The result of a comparison: <c>1</c> or the empty string.</summary>
  Boolean = 16,

  /// <summary>A reference: to an array, a hash, code or an object.</summary>
  Reference = 32,

  /// <summary>An unsigned integer above the IVs, perl's UV.</summary>
  Unsigned = 64,

  /// <summary>Any value.</summary>
  Any = Undef | Integer | Float | String | Boolean | Reference | Unsigned

}

/// <summary>
/// Perl's semantics table (#1595, ADR 0300 decision 4): perlop's operators on scalars as data over
/// the lattice, the typed IR of the pairs that have one, and the helpers of <see cref="PerlHelpers"/>
/// for the rest. An integer is perl's IV, an <c>i64</c>, and every exact integer type but the
/// unsigned 64-bit one is one too; perl's UV, an integer above the IVs, is a <c>u64</c>; a binary64 is
/// perl's NV, an <c>f64</c>; the three stay apart, as an operator tells them apart. The operator
/// decides the conversion: <c>+</c> and <c>==</c> take numbers, <c>.</c> and <c>eq</c> texts. A
/// reference converted has no element of the table: the helpers refuse it with an
/// <c>InvalidCastException</c>, which <see cref="Trap"/> states, as it states the death of a division
/// by zero.
/// </summary>
public sealed class PerlSemantics : IDynamicSemantics {

  private PerlSemantics() { }

  /// <summary>The table.</summary>
  public static PerlSemantics Instance { get; } = new();

  /// <inheritdoc/>
  public string Language => "perl";

  /// <inheritdoc/>
  public IJoinPolicy Joins => ScalarJoins.Instance;

  /// <summary>The trap of a value of no element of the table: the IR's invalid cast.</summary>
  public static DynamicTrap Refused { get; } = new(IrTrap.InvalidCast, null);

  /// <summary>The trap of a division or a remainder by zero, which perl dies of.</summary>
  public static DynamicTrap DivisionByZero { get; } = new(IrTrap.DivideByZero, null);

  /// <summary>Two integers join to an <c>i64</c>, two <c>u64</c> to a <c>u64</c>, two floating-point numbers to an <c>f64</c>: perl's IV, UV and NV; an IV and a UV stay apart.</summary>
  private sealed class ScalarJoins : IJoinPolicy {

    public static ScalarJoins Instance { get; } = new();

    public IrType? Join(IrType left, IrType right) {
      if (left.IsEnum || right.IsEnum)
        return null;
      if (left.Kind == IrTypeKind.U64 || right.Kind == IrTypeKind.U64)
        return left.Kind == right.Kind ? IrType.U64 : null;
      if (left.IsInteger && right.IsInteger)
        return IrType.I64;
      return left.IsFloat && right.IsFloat ? IrType.F64 : null;
    }

  }

  #region Elements and kinds

  /// <summary>The kinds an element allows.</summary>
  internal static PerlKinds Kinds(DynamicType type) => type switch {
    DynamicNothing => PerlKinds.None,
    DynamicExact exact => (exact.Tag ?? IrVariants.TagOf(exact.Type)) switch {
      IrVariantTag.Sequence or IrVariantTag.Map or IrVariantTag.Object or IrVariantTag.Function => PerlKinds.Reference,
      _ => exact.Type switch {
        { Kind: IrTypeKind.Bool } => PerlKinds.Boolean,
        { IsString: true } => PerlKinds.String,
        { IsEnum: true } => PerlKinds.Any,
        { Kind: IrTypeKind.U64 } => PerlKinds.Unsigned,
        { IsInteger: true } => PerlKinds.Integer,
        { IsFloat: true } => PerlKinds.Float,
        _ => PerlKinds.Any
      }
    },
    DynamicNominal or DynamicShape => PerlKinds.Reference,
    DynamicOptional optional => Kinds(optional.Value) | (optional.Missing != DynamicMissing.None ? PerlKinds.Undef : PerlKinds.None),
    DynamicUnion union => union.Members.Aggregate(PerlKinds.None, (kinds, member) => kinds | Kinds(member)),
    _ => PerlKinds.Any
  };

  private static readonly DynamicType _iv = DynamicType.Exact(IrType.I64);
  private static readonly DynamicType _uv = DynamicType.Exact(IrType.U64);
  private static readonly DynamicType _nv = DynamicType.Exact(IrType.F64);
  private static readonly DynamicType _text = DynamicType.Exact(IrType.String);
  private static readonly DynamicType _boolean = DynamicType.Exact(IrType.Bool);

  private static bool Only(PerlKinds kinds, PerlKinds allowed) => kinds != PerlKinds.None && (kinds & ~allowed) == PerlKinds.None;

  #endregion

  /// <inheritdoc/>
  public DynamicType Result(DynamicOperation operation, DynamicType left, DynamicType right) {
    ArgumentNullException.ThrowIfNull(left);
    ArgumentNullException.ThrowIfNull(right);
    var (a, b) = (Kinds(left), Kinds(right));
    var number = DynamicType.Union(this.Joins, _iv, _uv, _nv);
    var integer = DynamicType.Union(this.Joins, _iv, _uv);
    switch (operation) {
      case DynamicOperation.Divide when Only(a, PerlKinds.Float):
        // An NV below 2^53 is the only integer an NV dividend gives, too small for the integer division.
        return _nv;
      case DynamicOperation.Add or DynamicOperation.Subtract or DynamicOperation.Multiply when Ranged(operation, left, right) is { } range:
        return DynamicType.Exact(IrType.I64, null, range);
      case DynamicOperation.Add or DynamicOperation.Subtract or DynamicOperation.Multiply or DynamicOperation.Divide
        or DynamicOperation.Modulo or DynamicOperation.Power:
        return number;
      case DynamicOperation.Negate:
        if (Only(a, PerlKinds.Float | PerlKinds.Undef))
          return _nv;
        if (Only(a, PerlKinds.Integer | PerlKinds.Boolean))
          // The smallest IV negates to the UV 2^63.
          return integer;
        if (Only(a, PerlKinds.Unsigned))
          // The UV 2^63 negates to the smallest IV, a larger one to an NV.
          return DynamicType.Union(this.Joins, _iv, _nv);
        return (a & PerlKinds.String) != PerlKinds.None ? DynamicType.Union(this.Joins, _iv, _uv, _nv, _text) : number;
      case DynamicOperation.ToNumber:
        if (Only(a, PerlKinds.Integer | PerlKinds.Boolean))
          return _iv;
        if (Only(a, PerlKinds.Unsigned))
          return _uv;
        if (Only(a, PerlKinds.Integer | PerlKinds.Boolean | PerlKinds.Unsigned))
          return integer;
        return Only(a, PerlKinds.Undef) ? _nv : number;
      case DynamicOperation.NumericCompare:
        return Only(a, PerlKinds.Integer | PerlKinds.Boolean | PerlKinds.Unsigned) && Only(b, PerlKinds.Integer | PerlKinds.Boolean | PerlKinds.Unsigned) ? _iv : DynamicType.Optional(_iv, DynamicMissing.Undefined);
      case DynamicOperation.StringCompare:
        return _iv;
      case DynamicOperation.Equal or DynamicOperation.NotEqual or DynamicOperation.Less or DynamicOperation.LessOrEqual
        or DynamicOperation.Greater or DynamicOperation.GreaterOrEqual or DynamicOperation.StringEqual or DynamicOperation.StringNotEqual
        or DynamicOperation.StringLess or DynamicOperation.StringLessOrEqual or DynamicOperation.StringGreater
        or DynamicOperation.StringGreaterOrEqual or DynamicOperation.Truthiness or DynamicOperation.Defined:
        return _boolean;
      case DynamicOperation.Concatenate or DynamicOperation.ToString or DynamicOperation.TypeOf:
        return _text;
      case DynamicOperation.ToInteger:
        return _iv;
      case DynamicOperation.ToFloat:
        return _nv;
      default:
        return DynamicType.Variant;
    }
  }

  /// <inheritdoc/>
  /// <remarks>
  /// A division and a remainder may die of a zero divisor. Every conversion of a reference is
  /// refused. <c>defined</c> and a value as a condition convert nothing and never fail.
  /// </remarks>
  public DynamicTrap Trap(DynamicOperation operation, DynamicType left, DynamicType right) {
    ArgumentNullException.ThrowIfNull(left);
    ArgumentNullException.ThrowIfNull(right);
    var converted = ((Kinds(left) | Kinds(right)) & PerlKinds.Reference) != PerlKinds.None;
    return operation switch {
      DynamicOperation.Truthiness or DynamicOperation.Defined => DynamicTrap.None,
      DynamicOperation.Divide or DynamicOperation.Modulo => DivisionByZero,
      DynamicOperation.Add or DynamicOperation.Subtract or DynamicOperation.Multiply or DynamicOperation.Power or DynamicOperation.Negate
        or DynamicOperation.ToNumber or DynamicOperation.Equal or DynamicOperation.NotEqual or DynamicOperation.Less or DynamicOperation.LessOrEqual
        or DynamicOperation.Greater or DynamicOperation.GreaterOrEqual or DynamicOperation.NumericCompare
        or DynamicOperation.Concatenate or DynamicOperation.ToString or DynamicOperation.StringEqual or DynamicOperation.StringNotEqual
        or DynamicOperation.StringLess or DynamicOperation.StringLessOrEqual or DynamicOperation.StringGreater or DynamicOperation.StringGreaterOrEqual
        or DynamicOperation.StringCompare or DynamicOperation.TypeOf or DynamicOperation.ToInteger or DynamicOperation.ToFloat => converted ? Refused : DynamicTrap.None,
      _ => Refused
    };
  }

  /// <inheritdoc/>
  public IrExpr? Expand(DynamicOperation operation, IrExpr left, DynamicType leftType, IrExpr? right, DynamicType rightType) {
    ArgumentNullException.ThrowIfNull(left);
    ArgumentNullException.ThrowIfNull(leftType);
    ArgumentNullException.ThrowIfNull(rightType);
    var a = leftType as DynamicExact;
    var b = rightType as DynamicExact;
    var i = Integer(left, a);
    var j = Integer(right, b);
    var x = Float(left, a);
    var y = Float(right, b);
    var s = Text(left, a);
    var t = Text(right, b);
    switch (operation) {
      case DynamicOperation.Concatenate when Printed(left, a) is { } first && Printed(right, b) is { } second:
        return new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [first, second]);
      case DynamicOperation.ToString when Printed(left, a) is { } text:
        return text;
      case DynamicOperation.Truthiness when IsBoolean(a):
        return left;
      case DynamicOperation.Truthiness when i is not null:
        return new IrBinary(IrBinaryOp.NotEqual, i, new IrConst(IrType.I64, 0));
      case DynamicOperation.Truthiness when IsUnsigned(a):
        return new IrBinary(IrBinaryOp.NotEqual, left, new IrConst(IrType.U64, 0));
      case DynamicOperation.Truthiness when x is not null:
        // A NaN is true: it is unequal to 0.
        return new IrBinary(IrBinaryOp.NotEqual, x, F64(0));
      case DynamicOperation.Truthiness when s is not null:
        return new IrUnary(IrUnaryOp.LogicalNot, new IrBinary(IrBinaryOp.LogicalOr,
          new IrBinary(IrBinaryOp.Equal, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [s]), new IrConst(IrType.I32, 0)),
          new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [s, new IrStrConst("0")])));
      case DynamicOperation.Defined when a is not null:
        return new IrConst(IrType.Bool, 1);
      case DynamicOperation.Equal or DynamicOperation.NotEqual or DynamicOperation.Less or DynamicOperation.LessOrEqual
        or DynamicOperation.Greater or DynamicOperation.GreaterOrEqual when i is not null && j is not null:
        return new IrBinary(Comparison(operation), i, j);
      case DynamicOperation.Equal or DynamicOperation.NotEqual or DynamicOperation.Less or DynamicOperation.LessOrEqual
        or DynamicOperation.Greater or DynamicOperation.GreaterOrEqual when (x ?? Real(i)) is { } p && (y ?? Real(j)) is { } q:
        // An IV and an NV compare as NVs wherever perl takes the integers: an NV that is an integer is below 2^53.
        return new IrBinary(Comparison(operation), p, q);
      case DynamicOperation.NumericCompare when i is not null && j is not null:
        return new IrConditional(new IrBinary(IrBinaryOp.Less, i, j), new IrConst(IrType.I64, -1),
          new IrConditional(new IrBinary(IrBinaryOp.Greater, i, j), new IrConst(IrType.I64, 1), new IrConst(IrType.I64, 0)));
      case DynamicOperation.StringEqual or DynamicOperation.StringNotEqual when s is not null && t is not null:
        var equal = new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [s, t]);
        return operation == DynamicOperation.StringEqual ? equal : new IrUnary(IrUnaryOp.LogicalNot, equal);
      case DynamicOperation.StringLess or DynamicOperation.StringLessOrEqual or DynamicOperation.StringGreater or DynamicOperation.StringGreaterOrEqual
        when s is not null && t is not null:
        return new IrBinary(Comparison(operation), new IrIntrinsic(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, [s, t]), new IrConst(IrType.I32, 0));
      case DynamicOperation.StringCompare when s is not null && t is not null:
        return new IrConvert(IrType.I64, new IrIntrinsic(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, [s, t]), IrConversion.Wrap);
      case DynamicOperation.Divide when x is not null && (y ?? Real(j)) is { } divisor:
        return new IrConditional(new IrBinary(IrBinaryOp.Equal, divisor, F64(0)),
          new IrThrowExpression(IrType.F64, new IrNew(IrType.Object(IrExceptionClass.DivideByZeroException),
            IrExceptionClass.Constructor(IrExceptionClass.DivideByZeroException, 1), [new IrStrConst(PerlHelpers.DivisionByZero)])),
          new IrBinary(IrBinaryOp.Divide, x, divisor));
      case DynamicOperation.Add or DynamicOperation.Subtract or DynamicOperation.Multiply when i is not null && j is not null && Ranged(operation, leftType, rightType) is not null:
        return new IrBinary(operation switch {
          DynamicOperation.Add => IrBinaryOp.Add,
          DynamicOperation.Subtract => IrBinaryOp.Subtract,
          _ => IrBinaryOp.Multiply
        }, i, j);
      case DynamicOperation.Negate when x is not null:
        return new IrUnary(IrUnaryOp.Negate, x);
      case DynamicOperation.ToNumber or DynamicOperation.ToInteger when i is not null:
        return i;
      case DynamicOperation.ToInteger when IsUnsigned(a):
        // A UV where an IV is wanted is its bits.
        return new IrConvert(IrType.I64, left, IrConversion.Wrap);
      case DynamicOperation.ToFloat when (x ?? Real(i)) is { } real:
        return real;
      case DynamicOperation.TypeOf when a is not null && Kinds(a) != PerlKinds.Any:
        return (a.Tag ?? IrVariants.TagOf(a.Type)) switch {
          IrVariantTag.Sequence => new IrStrConst("ARRAY"),
          IrVariantTag.Map => new IrStrConst("HASH"),
          IrVariantTag.Function => new IrStrConst("CODE"),
          IrVariantTag.Object => null,
          _ => new IrStrConst("")
        };
      default:
        return null;
    }
  }

  /// <summary>
  /// The range of <c>+</c>, <c>-</c> or <c>*</c> of two IVs whose ranges prove the result an IV, as
  /// perl's <c>pp_add</c>, <c>pp_subtract</c> and <c>pp_multiply</c> keep it where it does not
  /// overflow; <see langword="null"/> for every other operation and operand, whose result may leave the
  /// IVs for a UV or an NV.
  /// </summary>
  private static ValueRange? Ranged(DynamicOperation operation, DynamicType left, DynamicType right) {
    if (left is not DynamicExact a || right is not DynamicExact b || !IsIv(a) || !IsIv(b))
      return null;
    var (x, y) = (a.Range ?? ValueRange.Of(a.Type), b.Range ?? ValueRange.Of(b.Type));
    var range = operation switch {
      DynamicOperation.Add => new ValueRange(x.Min + y.Min, x.Max + y.Max),
      DynamicOperation.Subtract => new ValueRange(x.Min - y.Max, x.Max - y.Min),
      DynamicOperation.Multiply when Small(x) && Small(y) => new ValueRange(
        Int128.Min(Int128.Min(x.Min * y.Min, x.Min * y.Max), Int128.Min(x.Max * y.Min, x.Max * y.Max)),
        Int128.Max(Int128.Max(x.Min * y.Min, x.Min * y.Max), Int128.Max(x.Max * y.Min, x.Max * y.Max))),
      _ => (ValueRange?)null
    };
    return range is { } result && ValueRange.Of(IrType.I64).Covers(result) ? result : null;
  }

  /// <summary>Whether a range lies in the IVs, so that a product of two of them fits <see cref="Int128"/>.</summary>
  private static bool Small(ValueRange range) => ValueRange.Of(IrType.I64).Covers(range);

  /// <summary>Whether an exact element is an integer <see cref="Integer"/> takes as an IV; a UV is none.</summary>
  private static bool IsIv(DynamicExact element) => element is { Type.Kind: IrTypeKind.I64, Tag: null or IrVariantTag.I64 }
    or { Type: { IsInteger: true, IsEnum: false, Kind: not IrTypeKind.U64 }, Tag: null } or { Type.Kind: IrTypeKind.I32, Tag: IrVariantTag.I32 };

  private static bool IsBoolean(DynamicExact? element) => element is { Type.Kind: IrTypeKind.Bool, Tag: null or IrVariantTag.Bool };

  private static bool IsUnsigned(DynamicExact? element) => element is { Type.Kind: IrTypeKind.U64, Tag: null or IrVariantTag.U64 };

  /// <summary>An exact integer operand as an <c>i64</c>; <see langword="null"/> for any other operand, a UV's included.</summary>
  private static IrExpr? Integer(IrExpr? operand, DynamicExact? element)
    => element is null || !IsIv(element) ? null : element.Type.Kind == IrTypeKind.I64 ? operand : new IrConvert(IrType.I64, operand!, IrConversion.Wrap);

  /// <summary>An exact binary64 operand; <see langword="null"/> for any other operand.</summary>
  private static IrExpr? Float(IrExpr? operand, DynamicExact? element)
    => element is { Type.Kind: IrTypeKind.F64, Tag: null or IrVariantTag.F64 } ? operand : null;

  /// <summary>An exact string operand; <see langword="null"/> for any other operand.</summary>
  private static IrExpr? Text(IrExpr? operand, DynamicExact? element)
    => element is { Type.IsString: true, Tag: null or IrVariantTag.String } ? operand : null;

  /// <summary>The text of an exact string, integer, UV or comparison's result; <see langword="null"/> for any other operand, an NV's included.</summary>
  private static IrExpr? Printed(IrExpr? operand, DynamicExact? element) {
    if (Text(operand, element) is { } text)
      return text;
    if (IsUnsigned(element))
      return new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [operand!]);
    if (Integer(operand, element) is { } integer)
      return new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [integer]);
    return IsBoolean(element) ? new IrConditional(operand!, new IrStrConst("1"), new IrStrConst("")) : null;
  }

  private static IrExpr? Real(IrExpr? value) => value is null ? null : new IrConvert(IrType.F64, value, IrConversion.Wrap);

  private static IrConst F64(double value) => new(IrType.F64, BitConverter.DoubleToInt64Bits(value));

  private static IrBinaryOp Comparison(DynamicOperation operation) => operation switch {
    DynamicOperation.Equal or DynamicOperation.StringEqual => IrBinaryOp.Equal,
    DynamicOperation.NotEqual or DynamicOperation.StringNotEqual => IrBinaryOp.NotEqual,
    DynamicOperation.Less or DynamicOperation.StringLess => IrBinaryOp.Less,
    DynamicOperation.LessOrEqual or DynamicOperation.StringLessOrEqual => IrBinaryOp.LessOrEqual,
    DynamicOperation.Greater or DynamicOperation.StringGreater => IrBinaryOp.Greater,
    _ => IrBinaryOp.GreaterOrEqual
  };

  private static readonly DynamicOperation[] _arithmetic = [DynamicOperation.Add, DynamicOperation.Subtract, DynamicOperation.Multiply, DynamicOperation.Divide, DynamicOperation.Modulo, DynamicOperation.Power];

  private static readonly DynamicOperation[] _numeric = [DynamicOperation.Equal, DynamicOperation.NotEqual, DynamicOperation.Less, DynamicOperation.LessOrEqual, DynamicOperation.Greater, DynamicOperation.GreaterOrEqual];

  private static readonly DynamicOperation[] _textual = [DynamicOperation.StringEqual, DynamicOperation.StringNotEqual, DynamicOperation.StringLess, DynamicOperation.StringLessOrEqual, DynamicOperation.StringGreater, DynamicOperation.StringGreaterOrEqual];

  /// <inheritdoc/>
  public DynamicCall? Classify(IrExpr expression) {
    ArgumentNullException.ThrowIfNull(expression);
    return expression switch {
      IrCall { Function: PerlHelpers.Arithmetic, Arguments: [IrConst { Value: >= 0 and <= 5 } code, var a, var b] } => new(_arithmetic[code.Value], a, b),
      IrCall { Function: PerlHelpers.NumericCompare, Arguments: [IrConst { Value: >= 0 and <= 5 } code, var a, var b] } => new(_numeric[code.Value], a, b),
      IrCall { Function: PerlHelpers.StringCompare, Arguments: [IrConst { Value: >= 0 and <= 5 } code, var a, var b] } => new(_textual[code.Value], a, b),
      IrCall { Function: PerlHelpers.Concatenate, Arguments: [var a, var b] } => new(DynamicOperation.Concatenate, a, b),
      IrCall { Function: PerlHelpers.Spaceship, Arguments: [var a, var b] } => new(DynamicOperation.NumericCompare, a, b),
      IrCall { Function: PerlHelpers.Cmp, Arguments: [var a, var b] } => new(DynamicOperation.StringCompare, a, b),
      IrCall { Function: PerlHelpers.Negate, Arguments: [var a] } => new(DynamicOperation.Negate, a, null),
      IrCall { Function: PerlHelpers.Truthy, Arguments: [var a] } => new(DynamicOperation.Truthiness, a, null),
      IrCall { Function: PerlHelpers.Defined, Arguments: [var a] } => new(DynamicOperation.Defined, a, null),
      IrCall { Function: PerlHelpers.Ref, Arguments: [var a] } => new(DynamicOperation.TypeOf, a, null),
      IrCall { Function: PerlHelpers.ToNumber, Arguments: [var a] } => new(DynamicOperation.ToNumber, a, null),
      IrCall { Function: PerlHelpers.ToString, Arguments: [var a] } => new(DynamicOperation.ToString, a, null),
      IrCall { Function: PerlHelpers.IntegerValue, Arguments: [var a] } => new(DynamicOperation.ToInteger, a, null),
      IrCall { Function: PerlHelpers.NumberValue, Arguments: [var a] } => new(DynamicOperation.ToFloat, a, null),
      _ => null
    };
  }

  /// <inheritdoc/>
  public bool IsHelper(string function) => PerlHelpers.IsHelper(function);

  /// <inheritdoc/>
  public string Name(DynamicExact element) {
    ArgumentNullException.ThrowIfNull(element);
    return Kinds(element) switch {
      PerlKinds.Integer => "IV",
      PerlKinds.Unsigned => "UV",
      PerlKinds.Float => "NV",
      PerlKinds.String => "PV",
      PerlKinds.Boolean => "Boolean",
      PerlKinds.Reference => (element.Tag ?? IrVariants.TagOf(element.Type)) switch {
        IrVariantTag.Sequence => "ARRAY",
        IrVariantTag.Map => "HASH",
        IrVariantTag.Function => "CODE",
        _ => "Object"
      },
      _ => element.Type.ToString()
    };
  }

}
