using System;
using System.Linq;
using Polypiler.Core.Analysis.Dynamic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript.Semantics;

/// <summary>The kinds of JavaScript value an element of the lattice allows.</summary>
[Flags]
internal enum JsKinds {

  /// <summary>No value.</summary>
  None = 0,

  /// <summary><c>undefined</c>.</summary>
  Undefined = 1,

  /// <summary><c>null</c>.</summary>
  Null = 2,

  /// <summary>A Boolean.</summary>
  Boolean = 4,

  /// <summary>A Number.</summary>
  Number = 8,

  /// <summary>A string.</summary>
  String = 16,

  /// <summary>An array, a plain object or an instance of a class: an object whose primitive is its text.</summary>
  Object = 32,

  /// <summary>A function.</summary>
  Function = 64,

  /// <summary>A BigInt.</summary>
  BigInt = 128,

  /// <summary>Any value.</summary>
  Any = Undefined | Null | Boolean | Number | String | Object | Function | BigInt

}

/// <summary>
/// JavaScript's semantics table (#1639, ADR 0300 decision 4): ECMA-262's operators as data over the
/// lattice, the typed IR of the pairs that have one, and the helpers of <see cref="JsHelpers"/> for
/// the rest. A Number is an <c>f64</c>, and every exact integer or binary32 type is a Number too, so
/// two of them join to an <c>f64</c>; <c>undefined</c> and <c>null</c> are the two missing values;
/// an array, a plain object, an instance and a function are the tags of #1583. A function converted
/// has no element of the table, nor a BigInt where a Number is needed: the helpers raise a <c>TypeError</c>,
/// which <see cref="Trap"/> states.
/// </summary>
public sealed class JsSemantics : IDynamicSemantics {

  private JsSemantics() { }

  /// <summary>The table.</summary>
  public static JsSemantics Instance { get; } = new();

  /// <inheritdoc/>
  public string Language => "javascript";

  /// <inheritdoc/>
  public IJoinPolicy Joins => NumberJoins.Instance;

  /// <summary>The trap of a <c>TypeError</c>: JavaScript's <c>TypeError</c> is the IR's null-reference exception, as the frontend models it.</summary>
  public static DynamicTrap TypeError { get; } = new(IrTrap.NullReference, null);

  /// <summary>Every two numeric types join to an <c>f64</c>: JavaScript has one Number.</summary>
  private sealed class NumberJoins : IJoinPolicy {

    public static NumberJoins Instance { get; } = new();

    public IrType? Join(IrType left, IrType right) => IsNumeric(left) && IsNumeric(right) ? IrType.F64 : null;

  }

  /// <summary>Whether a type is one of JavaScript's Number: an arithmetic type that is no enum and no other logical type (a Date's days are no Number, ADR 0011).</summary>
  private static bool IsNumeric(IrType type) => type.IsArithmetic && !type.IsEnum && type.Logical is null;

  #region Elements and kinds

  /// <summary>The kinds an element allows.</summary>
  internal static JsKinds Kinds(DynamicType type) => type switch {
    DynamicNothing => JsKinds.None,
    // An element drops the tag its type implies, so the tag is the element's or its type's.
    DynamicExact exact => (exact.Tag ?? IrVariants.TagOf(exact.Type)) switch {
      IrVariantTag.Sequence or IrVariantTag.Map or IrVariantTag.Object => JsKinds.Object,
      IrVariantTag.Function => JsKinds.Function,
      IrVariantTag.BigInt => JsKinds.BigInt,
      _ => exact.Type switch {
        { Kind: IrTypeKind.Bool } => JsKinds.Boolean,
        { IsString: true } => JsKinds.String,
        var other when IsNumeric(other) => JsKinds.Number,
        _ => JsKinds.Any
      }
    },
    DynamicNominal or DynamicShape => JsKinds.Object,
    DynamicOptional optional => Kinds(optional.Value)
      | ((optional.Missing & DynamicMissing.Undefined) != 0 ? JsKinds.Undefined : JsKinds.None)
      | ((optional.Missing & DynamicMissing.Null) != 0 ? JsKinds.Null : JsKinds.None)
      | ((optional.Missing & DynamicMissing.Empty) != 0 ? JsKinds.Any : JsKinds.None),
    DynamicUnion union => union.Members.Aggregate(JsKinds.None, (kinds, member) => kinds | Kinds(member)),
    _ => JsKinds.Any
  };

  private static readonly DynamicType _number = DynamicType.Exact(IrType.F64);
  private static readonly DynamicType _string = DynamicType.Exact(IrType.String);
  private static readonly DynamicType _boolean = DynamicType.Exact(IrType.Bool);

  #endregion

  /// <inheritdoc/>
  public DynamicType Result(DynamicOperation operation, DynamicType left, DynamicType right) {
    ArgumentNullException.ThrowIfNull(left);
    ArgumentNullException.ThrowIfNull(right);
    switch (operation) {
      case DynamicOperation.Add:
        var both = Kinds(left) | Kinds(right);
        // A string, or an object, whose primitive is its text, on either side makes the sum a string.
        if ((Kinds(left) & ~(JsKinds.String | JsKinds.Object)) == JsKinds.None || (Kinds(right) & ~(JsKinds.String | JsKinds.Object)) == JsKinds.None)
          return _string;
        // Two BigInts add to a BigInt (#4184), which the table names no element of its own for.
        if ((both & JsKinds.BigInt) != JsKinds.None)
          return DynamicType.Variant;
        return (both & (JsKinds.String | JsKinds.Object | JsKinds.Function)) == JsKinds.None ? _number : DynamicType.Union(this.Joins, _number, _string);
      case DynamicOperation.Subtract or DynamicOperation.Multiply or DynamicOperation.Divide or DynamicOperation.Modulo or DynamicOperation.Power
        or DynamicOperation.And or DynamicOperation.Or or DynamicOperation.Xor or DynamicOperation.ShiftLeft or DynamicOperation.ShiftRight
        or DynamicOperation.ShiftRightUnsigned or DynamicOperation.Negate or DynamicOperation.Not or DynamicOperation.ToNumber:
        return _number;
      case DynamicOperation.Equal or DynamicOperation.NotEqual or DynamicOperation.StrictEqual or DynamicOperation.StrictNotEqual
        or DynamicOperation.Less or DynamicOperation.LessOrEqual or DynamicOperation.Greater or DynamicOperation.GreaterOrEqual or DynamicOperation.Truthiness:
        return _boolean;
      case DynamicOperation.ToString or DynamicOperation.TypeOf:
        return _string;
      default:
        return DynamicType.Variant;
    }
  }

  /// <inheritdoc/>
  /// <remarks>
  /// Every operation that converts an operand raises a <c>TypeError</c> where the operand may be a
  /// function, as the helpers refuse it, and every numeric one where an operand may be a BigInt, which
  /// ToNumber refuses and another kind beside it mixes with (#4184); <c>===</c>, <c>!==</c>, <c>typeof</c>
  /// and the truth convert nothing and never fail. An operation the table does not state may fail.
  /// </remarks>
  public DynamicTrap Trap(DynamicOperation operation, DynamicType left, DynamicType right) {
    ArgumentNullException.ThrowIfNull(left);
    ArgumentNullException.ThrowIfNull(right);
    var kinds = Kinds(left) | Kinds(right);
    var converted = (kinds & JsKinds.Function) != JsKinds.None;
    var numeric = (kinds & (JsKinds.Function | JsKinds.BigInt)) != JsKinds.None;
    return operation switch {
      // A function is truthy without a conversion, a BigInt unless it is 0n.
      DynamicOperation.StrictEqual or DynamicOperation.StrictNotEqual or DynamicOperation.TypeOf or DynamicOperation.Truthiness => DynamicTrap.None,
      DynamicOperation.Add or DynamicOperation.Subtract or DynamicOperation.Multiply or DynamicOperation.Divide or DynamicOperation.Modulo or DynamicOperation.Power
        or DynamicOperation.And or DynamicOperation.Or or DynamicOperation.Xor or DynamicOperation.ShiftLeft or DynamicOperation.ShiftRight
        or DynamicOperation.ShiftRightUnsigned or DynamicOperation.Negate or DynamicOperation.Not or DynamicOperation.ToNumber => numeric ? TypeError : DynamicTrap.None,
      DynamicOperation.ToString or DynamicOperation.Equal or DynamicOperation.NotEqual or DynamicOperation.Less or DynamicOperation.LessOrEqual
        or DynamicOperation.Greater or DynamicOperation.GreaterOrEqual => converted ? TypeError : DynamicTrap.None,
      _ => TypeError
    };
  }

  /// <inheritdoc/>
  public IrExpr? Expand(DynamicOperation operation, IrExpr left, DynamicType leftType, IrExpr? right, DynamicType rightType) {
    ArgumentNullException.ThrowIfNull(left);
    ArgumentNullException.ThrowIfNull(leftType);
    ArgumentNullException.ThrowIfNull(rightType);
    var a = leftType as DynamicExact;
    var b = rightType as DynamicExact;
    var x = Number(left, a);
    var y = Number(right, b);
    var s = Text(left, a);
    var t = Text(right, b);
    switch (operation) {
      case DynamicOperation.Add when x is not null && y is not null:
        return new IrBinary(IrBinaryOp.Add, x, y);
      case DynamicOperation.Add when s is not null && (t ?? Primitive(right, b)) is { } other:
        return new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [s, other]);
      case DynamicOperation.Add when t is not null && Primitive(left, a) is { } other:
        return new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [other, t]);
      case DynamicOperation.Subtract or DynamicOperation.Multiply or DynamicOperation.Divide or DynamicOperation.Modulo when x is not null && y is not null:
        return new IrBinary(operation switch {
          DynamicOperation.Subtract => IrBinaryOp.Subtract,
          DynamicOperation.Multiply => IrBinaryOp.Multiply,
          DynamicOperation.Divide => IrBinaryOp.Divide,
          _ => IrBinaryOp.Remainder
        }, x, y);
      case DynamicOperation.Power when x is not null && y is not null:
        return new IrIntrinsic(IrIntrinsicOp.PowEcma, IrType.F64, [x, y]);
      case DynamicOperation.And or DynamicOperation.Or or DynamicOperation.Xor or DynamicOperation.ShiftLeft or DynamicOperation.ShiftRight
        when Int32(left, a) is { } l && Int32(right, b) is { } r:
        return Real(new IrBinary(operation switch {
          DynamicOperation.And => IrBinaryOp.And,
          DynamicOperation.Or => IrBinaryOp.Or,
          DynamicOperation.Xor => IrBinaryOp.Xor,
          DynamicOperation.ShiftLeft => IrBinaryOp.ShiftLeft,
          _ => IrBinaryOp.ShiftRight
        }, l, operation is DynamicOperation.ShiftLeft or DynamicOperation.ShiftRight ? Count(r) : r));
      case DynamicOperation.ShiftRightUnsigned when x is not null && Int32(right, b) is { } r:
        return Real(new IrBinary(IrBinaryOp.ShiftRight, new IrIntrinsic(IrIntrinsicOp.ToUint32, IrType.U32, [x]), Count(r)));
      case DynamicOperation.Negate when x is not null:
        return new IrUnary(IrUnaryOp.Negate, x);
      case DynamicOperation.Not when Int32(left, a) is { } l:
        return Real(new IrUnary(IrUnaryOp.BitNot, l));
      case DynamicOperation.Less or DynamicOperation.LessOrEqual or DynamicOperation.Greater or DynamicOperation.GreaterOrEqual when x is not null && y is not null:
        return new IrBinary(Comparison(operation), x, y);
      case DynamicOperation.Less or DynamicOperation.LessOrEqual or DynamicOperation.Greater or DynamicOperation.GreaterOrEqual when s is not null && t is not null:
        return new IrBinary(Comparison(operation), new IrIntrinsic(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, [s, t]), new IrConst(IrType.I32, 0));
      case DynamicOperation.Equal or DynamicOperation.NotEqual or DynamicOperation.StrictEqual or DynamicOperation.StrictNotEqual:
        return Equality(operation, x, y, s, t, a, b, left, right);
      case DynamicOperation.Truthiness when IsBoolean(a):
        return left;
      case DynamicOperation.Truthiness when x is not null:
        // Neither 0 nor NaN: a NaN is unequal to itself.
        return new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.NotEqual, x, F64(0)), new IrBinary(IrBinaryOp.Equal, x, x));
      case DynamicOperation.Truthiness when s is not null:
        return new IrBinary(IrBinaryOp.NotEqual, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [s]), new IrConst(IrType.I32, 0));
      case DynamicOperation.ToNumber when x is not null:
        return x;
      case DynamicOperation.ToNumber when s is not null:
        return new IrIntrinsic(IrIntrinsicOp.ParseNumberEcma, IrType.F64, [s]);
      case DynamicOperation.ToNumber when IsBoolean(a):
        return new IrConditional(left, F64(1), F64(0));
      case DynamicOperation.ToString when Primitive(left, a) is { } text:
        return text;
      case DynamicOperation.TypeOf when a is not null && Kinds(a) is var kinds && TypeName(kinds) is { } name:
        return new IrStrConst(name);
      default:
        return null;
    }
  }

  /// <summary>The typed equality of two exact operands of one kind, a Number and a string under <c>==</c> included; <see langword="null"/> for any other pair.</summary>
  private static IrExpr? Equality(DynamicOperation operation, IrExpr? x, IrExpr? y, IrExpr? s, IrExpr? t, DynamicExact? a, DynamicExact? b, IrExpr left, IrExpr? right) {
    var loose = operation is DynamicOperation.Equal or DynamicOperation.NotEqual;
    IrExpr? equal = null;
    if (x is not null && y is not null)
      equal = new IrBinary(IrBinaryOp.Equal, x, y);
    else if (s is not null && t is not null)
      equal = new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [s, t]);
    else if (IsBoolean(a) && IsBoolean(b))
      equal = new IrBinary(IrBinaryOp.Equal, left, right!);
    else if (loose && x is not null && t is not null)
      equal = new IrBinary(IrBinaryOp.Equal, x, new IrIntrinsic(IrIntrinsicOp.ParseNumberEcma, IrType.F64, [t]));
    else if (loose && s is not null && y is not null)
      equal = new IrBinary(IrBinaryOp.Equal, new IrIntrinsic(IrIntrinsicOp.ParseNumberEcma, IrType.F64, [s]), y);
    else if (!loose && a is not null && b is not null && IsPrimitive(Kinds(a)) && IsPrimitive(Kinds(b)) && Kinds(a) != Kinds(b))
      // Two primitives of different kinds are never strictly equal.
      equal = new IrConst(IrType.Bool, 0);
    if (equal is null)
      return null;
    return operation is DynamicOperation.NotEqual or DynamicOperation.StrictNotEqual ? new IrUnary(IrUnaryOp.LogicalNot, equal) : equal;
  }

  private static bool IsPrimitive(JsKinds kinds) => kinds is JsKinds.Boolean or JsKinds.Number or JsKinds.String;

  private static bool IsBoolean(DynamicExact? element) => element is { Type.Kind: IrTypeKind.Bool, Tag: null or IrVariantTag.Bool };

  /// <summary>An exact Number operand as an <c>f64</c>, converted from an integer or a binary32; <see langword="null"/> for any other operand.</summary>
  private static IrExpr? Number(IrExpr? operand, DynamicExact? element) => element switch {
    null => null,
    { Tag: not null and not IrVariantTag.F64 and not IrVariantTag.I32 } => null,
    // A logical type such as a Date is no Number (ADR 0011).
    { Type.Logical: not null } => null,
    { Type.Kind: IrTypeKind.F64 } => operand,
    var number when IsNumeric(number.Type) => Real(operand!),
    _ => null
  };

  /// <summary>An exact Number operand as ToInt32 gives it: an <c>i32</c> itself, any other Number through the intrinsic.</summary>
  private static IrExpr? Int32(IrExpr? operand, DynamicExact? element) => element switch {
    { Type.Kind: IrTypeKind.I32, Tag: null or IrVariantTag.I32 } => operand,
    _ => Number(operand, element) is { } number ? new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [number]) : null
  };

  /// <summary>An exact string operand; <see langword="null"/> for any other operand.</summary>
  private static IrExpr? Text(IrExpr? operand, DynamicExact? element)
    => element is { Type.IsString: true, Tag: null or IrVariantTag.String } ? operand : null;

  /// <summary>The text of an exact primitive operand - a string, a Number or a Boolean - as ToString gives it; <see langword="null"/> for any other operand.</summary>
  private static IrExpr? Primitive(IrExpr? operand, DynamicExact? element) {
    if (Text(operand, element) is { } text)
      return text;
    if (Number(operand, element) is { } number)
      return new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [number]);
    return IsBoolean(element) ? new IrIntrinsic(IrIntrinsicOp.FormatBoolEcma, IrType.String, [operand!]) : null;
  }

  private static IrExpr Count(IrExpr count) => new IrBinary(IrBinaryOp.And, count, new IrConst(IrType.I32, 31));

  private static IrExpr Real(IrExpr value) => value.Type == IrType.F64 ? value : new IrConvert(IrType.F64, value, IrConversion.Wrap);

  private static IrConst F64(double value) => new(IrType.F64, BitConverter.DoubleToInt64Bits(value));

  private static IrBinaryOp Comparison(DynamicOperation operation) => operation switch {
    DynamicOperation.Less => IrBinaryOp.Less,
    DynamicOperation.LessOrEqual => IrBinaryOp.LessOrEqual,
    DynamicOperation.Greater => IrBinaryOp.Greater,
    _ => IrBinaryOp.GreaterOrEqual
  };

  /// <summary>What <c>typeof</c> says of a single kind, or <see langword="null"/> for several.</summary>
  private static string? TypeName(JsKinds kinds) => kinds switch {
    JsKinds.Undefined => "undefined",
    JsKinds.Null or JsKinds.Object => "object",
    JsKinds.Boolean => "boolean",
    JsKinds.Number => "number",
    JsKinds.String => "string",
    JsKinds.Function => "function",
    JsKinds.BigInt => "bigint",
    _ => null
  };

  /// <inheritdoc/>
  public DynamicCall? Classify(IrExpr expression) {
    ArgumentNullException.ThrowIfNull(expression);
    return expression switch {
      IrCall { Function: JsHelpers.Add, Arguments: [var a, var b] } => new(DynamicOperation.Add, a, b),
      IrCall { Function: JsHelpers.Arithmetic, Arguments: [IrConst { Value: >= 0 and <= 4 } code, var a, var b] }
        => new(code.Value switch { 0 => DynamicOperation.Subtract, 1 => DynamicOperation.Multiply, 2 => DynamicOperation.Divide, 3 => DynamicOperation.Modulo, _ => DynamicOperation.Power }, a, b),
      IrCall { Function: JsHelpers.Bits, Arguments: [IrConst { Value: >= 0 and <= 5 } code, var a, var b] }
        => new(code.Value switch {
          0 => DynamicOperation.And,
          1 => DynamicOperation.Or,
          2 => DynamicOperation.Xor,
          3 => DynamicOperation.ShiftLeft,
          4 => DynamicOperation.ShiftRight,
          _ => DynamicOperation.ShiftRightUnsigned
        }, a, b),
      IrCall { Function: JsHelpers.Compare, Arguments: [IrConst { Value: >= 0 and <= 3 } code, var a, var b] }
        => new(code.Value switch { 0 => DynamicOperation.Less, 1 => DynamicOperation.LessOrEqual, 2 => DynamicOperation.Greater, _ => DynamicOperation.GreaterOrEqual }, a, b),
      IrCall { Function: JsHelpers.Equality, Arguments: [IrConst { Value: >= 0 and <= 3 } code, var a, var b] }
        => new(code.Value switch { 0 => DynamicOperation.Equal, 1 => DynamicOperation.NotEqual, 2 => DynamicOperation.StrictEqual, _ => DynamicOperation.StrictNotEqual }, a, b),
      IrCall { Function: JsHelpers.LooseEqual, Arguments: [var a, var b] } => new(DynamicOperation.Equal, a, b),
      IrCall { Function: JsHelpers.StrictEqual, Arguments: [var a, var b] } => new(DynamicOperation.StrictEqual, a, b),
      IrCall { Function: JsHelpers.Negate, Arguments: [var a] } => new(DynamicOperation.Negate, a, null),
      IrCall { Function: JsHelpers.BitNot, Arguments: [var a] } => new(DynamicOperation.Not, a, null),
      IrCall { Function: JsHelpers.Truthy, Arguments: [var a] } => new(DynamicOperation.Truthiness, a, null),
      IrCall { Function: JsHelpers.ToNumber, Arguments: [var a] } => new(DynamicOperation.ToNumber, a, null),
      IrCall { Function: JsHelpers.ToString, Arguments: [var a] } => new(DynamicOperation.ToString, a, null),
      IrCall { Function: JsHelpers.TypeOf, Arguments: [var a] } => new(DynamicOperation.TypeOf, a, null),
      _ => null
    };
  }

  /// <inheritdoc/>
  public bool IsHelper(string function) => JsHelpers.IsHelper(function);

  /// <inheritdoc/>
  public string Name(DynamicExact element) {
    ArgumentNullException.ThrowIfNull(element);
    return Kinds(element) switch {
      JsKinds.Boolean => "Boolean",
      JsKinds.Number => "Number",
      JsKinds.String => "String",
      JsKinds.Object => "Object",
      JsKinds.Function => "Function",
      JsKinds.BigInt => "BigInt",
      _ => element.Type.ToString()
    };
  }

}
