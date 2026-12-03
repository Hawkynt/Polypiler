using System;
using System.Linq;
using Polypiler.Core.Analysis.Dynamic;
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

  /// <summary>Any value.</summary>
  Any = Undef | Integer | Float | String | Boolean | Reference

}

/// <summary>
/// Perl's semantics table (#1595, ADR 0300 decision 4): perlop's operators on scalars as data over
/// the lattice, the typed IR of the pairs that have one, and the helpers of <see cref="PerlHelpers"/>
/// for the rest. An integer is perl's IV, an <c>i64</c>, and every exact integer type is one too; a
/// binary64 is perl's NV, an <c>f64</c>; an IV and an NV stay apart, as an operator tells them apart.
/// The operator decides the conversion: <c>+</c> and <c>==</c> take numbers, <c>.</c> and <c>eq</c>
/// texts. A UV above the IVs and a reference converted have no element of the table: the helpers
/// refuse them with an <c>InvalidCastException</c>, which <see cref="Trap"/> states, as it states the
/// death of a division by zero.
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

  /// <summary>Two integers join to an <c>i64</c>, two floating-point numbers to an <c>f64</c>: perl's IV and NV.</summary>
  private sealed class ScalarJoins : IJoinPolicy {

    public static ScalarJoins Instance { get; } = new();

    public IrType? Join(IrType left, IrType right) {
      if (left.IsEnum || right.IsEnum)
        return null;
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
    var number = DynamicType.Union(this.Joins, _iv, _nv);
    switch (operation) {
      case DynamicOperation.Divide when Only(a, PerlKinds.Float):
        // An NV below 2^53 is the only integer an NV dividend gives, too small for the integer division.
        return _nv;
      case DynamicOperation.Add or DynamicOperation.Subtract or DynamicOperation.Multiply or DynamicOperation.Divide
        or DynamicOperation.Modulo or DynamicOperation.Power:
        return number;
      case DynamicOperation.Negate:
        if (Only(a, PerlKinds.Float | PerlKinds.Undef))
          return _nv;
        if (Only(a, PerlKinds.Integer | PerlKinds.Boolean))
          return _iv;
        return (a & PerlKinds.String) != PerlKinds.None ? DynamicType.Union(this.Joins, _iv, _nv, _text) : number;
      case DynamicOperation.ToNumber:
        if (Only(a, PerlKinds.Integer | PerlKinds.Boolean))
          return _iv;
        return Only(a, PerlKinds.Undef) ? _nv : number;
      case DynamicOperation.NumericCompare:
        return Only(a, PerlKinds.Integer | PerlKinds.Boolean) && Only(b, PerlKinds.Integer | PerlKinds.Boolean) ? _iv : DynamicType.Optional(_iv, DynamicMissing.Undefined);
      case DynamicOperation.StringCompare:
        return _iv;
      case DynamicOperation.Equal or DynamicOperation.NotEqual or DynamicOperation.Less or DynamicOperation.LessOrEqual
        or DynamicOperation.Greater or DynamicOperation.GreaterOrEqual or DynamicOperation.StringEqual or DynamicOperation.StringNotEqual
        or DynamicOperation.StringLess or DynamicOperation.StringLessOrEqual or DynamicOperation.StringGreater
        or DynamicOperation.StringGreaterOrEqual or DynamicOperation.Truthiness or DynamicOperation.Defined:
        return _boolean;
      case DynamicOperation.Concatenate or DynamicOperation.ToString or DynamicOperation.TypeOf:
        return _text;
      default:
        return DynamicType.Variant;
    }
  }

  /// <inheritdoc/>
  /// <remarks>
  /// A division and a remainder may die of a zero divisor. The integer operators may give a UV and
  /// refuse it, wherever an operand may be an integer, which an NV or a string may be too; every
  /// conversion of a string to a number may give a UV; every conversion of a reference is refused.
  /// <c>defined</c> and a value as a condition convert nothing and never fail.
  /// </remarks>
  public DynamicTrap Trap(DynamicOperation operation, DynamicType left, DynamicType right) {
    ArgumentNullException.ThrowIfNull(left);
    ArgumentNullException.ThrowIfNull(right);
    var both = Kinds(left) | Kinds(right);
    var converted = (both & PerlKinds.Reference) != PerlKinds.None;
    var numbered = (both & (PerlKinds.Reference | PerlKinds.String)) != PerlKinds.None;
    return operation switch {
      DynamicOperation.Truthiness or DynamicOperation.Defined => DynamicTrap.None,
      DynamicOperation.Divide or DynamicOperation.Modulo => DivisionByZero,
      DynamicOperation.Add or DynamicOperation.Subtract or DynamicOperation.Multiply or DynamicOperation.Power
        => Only(Kinds(left), PerlKinds.Undef) || Only(Kinds(right), PerlKinds.Undef) ? (numbered ? Refused : DynamicTrap.None) : Refused,
      DynamicOperation.Negate => Only(Kinds(left), PerlKinds.Float | PerlKinds.Undef) ? DynamicTrap.None : Refused,
      DynamicOperation.ToNumber or DynamicOperation.Equal or DynamicOperation.NotEqual or DynamicOperation.Less or DynamicOperation.LessOrEqual
        or DynamicOperation.Greater or DynamicOperation.GreaterOrEqual or DynamicOperation.NumericCompare => numbered ? Refused : DynamicTrap.None,
      DynamicOperation.Concatenate or DynamicOperation.ToString or DynamicOperation.StringEqual or DynamicOperation.StringNotEqual
        or DynamicOperation.StringLess or DynamicOperation.StringLessOrEqual or DynamicOperation.StringGreater or DynamicOperation.StringGreaterOrEqual
        or DynamicOperation.StringCompare or DynamicOperation.TypeOf => converted ? Refused : DynamicTrap.None,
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
      case DynamicOperation.Negate when x is not null:
        return new IrUnary(IrUnaryOp.Negate, x);
      case DynamicOperation.ToNumber when i is not null:
        return i;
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

  private static bool IsBoolean(DynamicExact? element) => element is { Type.Kind: IrTypeKind.Bool, Tag: null or IrVariantTag.Bool };

  /// <summary>An exact integer operand as an <c>i64</c>; <see langword="null"/> for any other operand.</summary>
  private static IrExpr? Integer(IrExpr? operand, DynamicExact? element) => element switch {
    { Type.Kind: IrTypeKind.I64, Tag: null or IrVariantTag.I64 } => operand, { Type: { IsInteger: true, IsEnum: false }, Tag: null } or { Type.Kind: IrTypeKind.I32, Tag: IrVariantTag.I32 } => new IrConvert(IrType.I64, operand!, IrConversion.Wrap),
    _ => null
  };

  /// <summary>An exact binary64 operand; <see langword="null"/> for any other operand.</summary>
  private static IrExpr? Float(IrExpr? operand, DynamicExact? element)
    => element is { Type.Kind: IrTypeKind.F64, Tag: null or IrVariantTag.F64 } ? operand : null;

  /// <summary>An exact string operand; <see langword="null"/> for any other operand.</summary>
  private static IrExpr? Text(IrExpr? operand, DynamicExact? element)
    => element is { Type.IsString: true, Tag: null or IrVariantTag.String } ? operand : null;

  /// <summary>The text of an exact string, integer or comparison's result; <see langword="null"/> for any other operand, an NV's included.</summary>
  private static IrExpr? Printed(IrExpr? operand, DynamicExact? element) {
    if (Text(operand, element) is { } text)
      return text;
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
