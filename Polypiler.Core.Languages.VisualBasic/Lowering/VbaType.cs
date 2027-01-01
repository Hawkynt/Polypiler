using System;
using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>The kinds of value of the subset.</summary>
internal enum VbaKind { Boolean, Byte, Integer, Long, LongLong, Single, Double, String, Record, Array, Variant, Currency, Date, Object }

/// <summary>
/// A type of the subset: a scalar, a user-defined type, or an array of one with its lower bound,
/// which Visual Basic carries with the array and the IR's arrays, all starting at 0, do not.
/// </summary>
internal sealed record VbaType(VbaKind Kind, IrStructType? Record = null, VbaType? Element = null, int LowerBound = 0) {

  /// <summary>The class of a reference to an object, or <see langword="null"/> for <c>Nothing</c>, which names no class.</summary>
  public IrClassType? Class { get; init; }

  /// <summary>A reference to an object of a class of the module, or <c>Nothing</c> for <see langword="null"/>.</summary>
  public static VbaType ObjectOf(IrClassType? type) => new(VbaKind.Object) { Class = type };

  public bool IsObject => this.Kind == VbaKind.Object;

  public static VbaType Boolean { get; } = new(VbaKind.Boolean);

  public static VbaType Byte { get; } = new(VbaKind.Byte);

  public static VbaType Integer { get; } = new(VbaKind.Integer);

  public static VbaType Long { get; } = new(VbaKind.Long);

  public static VbaType LongLong { get; } = new(VbaKind.LongLong);

  public static VbaType Single { get; } = new(VbaKind.Single);

  public static VbaType Double { get; } = new(VbaKind.Double);

  public static VbaType String { get; } = new(VbaKind.String);

  /// <summary><c>Currency</c>: ten thousandths in an <c>i64</c>.</summary>
  public static VbaType Currency { get; } = new(VbaKind.Currency);

  /// <summary><c>Date</c>: days since 1899-12-30 in an <c>f64</c>, the time as the fraction.</summary>
  public static VbaType Date { get; } = new(VbaKind.Date);

  /// <summary>A <c>Variant</c> the inference could not give one type: the IR's dynamic type.</summary>
  public static VbaType Variant { get; } = new(VbaKind.Variant);

  public bool IsVariant => this.Kind == VbaKind.Variant;

  public static VbaType ArrayOf(VbaType element, int lowerBound) => new(VbaKind.Array, null, element, lowerBound);

  /// <summary>
  /// The number of dimensions of an array (#1871): one for the IR's own arrays. An array of more holds
  /// its elements in one IR array, the first index fastest, as Visual Basic lays them out.
  /// </summary>
  public int Dimensions { get; init; } = 1;

  /// <summary>
  /// The lengths of the dimensions of a fixed array of more than one, which the type carries; a dynamic
  /// one has <see langword="null"/> and carries them in the array, a <c>Variant</c> each before the
  /// elements, as the <c>ReDim</c> that made it gave them.
  /// </summary>
  public IReadOnlyList<int>? Extents { get; init; }

  /// <summary>Whether the array has more than one dimension.</summary>
  public bool IsMultidimensional => this.Dimensions > 1;

  /// <summary>The elements before the first element: the lengths of a dynamic array of more than one dimension.</summary>
  public int Header => this.IsMultidimensional && this.Extents is null ? this.Dimensions : 0;

  public bool IsInteger => this.Kind is VbaKind.Byte or VbaKind.Integer or VbaKind.Long or VbaKind.LongLong;

  public bool IsFloat => this.Kind is VbaKind.Single or VbaKind.Double;

  /// <summary>Whether arithmetic takes the type: the numbers, <c>Currency</c>, <c>Date</c> and <c>Boolean</c>, which counts as an <c>Integer</c>.</summary>
  public bool IsNumeric => this.IsInteger || this.IsFloat || this.Kind is VbaKind.Boolean or VbaKind.Currency or VbaKind.Date;

  /// <summary>Whether the type is <c>Currency</c> or <c>Date</c>, whose IR values are no plain numbers of their type.</summary>
  public bool IsScaled => this.Kind is VbaKind.Currency or VbaKind.Date;

  public bool IsArray => this.Kind == VbaKind.Array;

  /// <summary>The IR type that carries a value; a <c>Currency</c> and a <c>Date</c> carry their logical type (ADR 0011).</summary>
  public IrType Ir => this.Kind switch {
    VbaKind.Boolean => IrType.Bool,
    VbaKind.Byte => IrType.U8,
    VbaKind.Integer => IrType.I16,
    VbaKind.Long => IrType.I32,
    VbaKind.LongLong => IrType.I64,
    VbaKind.Single => IrType.F32,
    VbaKind.Double => IrType.F64,
    VbaKind.Date => IrType.F64.As(IrLogicalType.Date),
    VbaKind.Currency => IrType.I64.As(IrLogicalType.Currency),
    VbaKind.String => IrType.String,
    VbaKind.Record => IrType.Struct(this.Record!),
    VbaKind.Variant => IrType.Variant,
    VbaKind.Object => IrType.Object(this.Class ?? IrVariants.RootObject),
    _ => IrType.Array(this.Element!.Ir)
  };

  /// <summary>The name Visual Basic gives the type.</summary>
  public override string ToString() => this.Kind switch {
    VbaKind.Record => this.Record!.Name,
    VbaKind.Object => this.Class?.Name ?? "Nothing",
    VbaKind.Array => this.Element + "()",
    _ => this.Kind.ToString()
  };

  /// <summary>The rank of a number in the widening order Byte, Integer, Long, LongLong, Single, Double, Currency, Date.</summary>
  public int Rank => this.Kind switch {
    VbaKind.Byte => 1,
    VbaKind.Boolean or VbaKind.Integer => 2,
    VbaKind.Long => 3,
    VbaKind.LongLong => 4,
    VbaKind.Single => 5,
    VbaKind.Double => 6,
    VbaKind.Currency => 7,
    VbaKind.Date => 8,
    _ => throw new InvalidOperationException($"'{this}' is no number")
  };

}

/// <summary>
/// The kinds of value a <c>Variant</c> may hold, as the inference collects them: <c>Empty</c>,
/// <c>Null</c> and one flag per scalar type.
/// </summary>
[Flags]
internal enum VbaTags {
  None = 0,
  Empty = 1,
  Null = 2,
  Boolean = 4,
  Byte = 8,
  Integer = 16,
  Long = 32,
  LongLong = 64,
  Single = 128,
  Double = 256,
  String = 512,

  /// <summary>The numbers and <c>Boolean</c>, on which arithmetic works.</summary>
  Numeric = Boolean | Byte | Integer | Long | Single | Double,

  /// <summary>The integers and <c>Boolean</c>, whose arithmetic promotes on overflow.</summary>
  Integral = Boolean | Byte | Integer | Long,

  /// <summary>The floating-point numbers, whose text Visual Basic writes by the locale.</summary>
  Float = Single | Double,

  /// <summary>Whatever a value from outside the procedure may hold: a parameter, a call's result, a module variable.</summary>
  Any = Empty | Null | Numeric | String | Date,

  /// <summary><c>Currency</c>, which a value from outside may hold as well.</summary>
  Currency = 4096,

  /// <summary><c>Date</c>.</summary>
  Date = 8192,

  /// <summary>A reference to an object, or <c>Nothing</c>: <c>VarType</c> 9.</summary>
  Object = 16384,

  /// <summary>An array of <c>Variant</c>s that starts at 0, as <c>Array(…)</c> under <c>Option Base 0</c> gives one.</summary>
  ArrayFrom0 = 1024,

  /// <summary>An array of <c>Variant</c>s that starts at 1.</summary>
  ArrayFrom1 = 2048
}

/// <summary>
/// A lowered expression with its Visual Basic type. A value of a <c>Variant</c> - a dynamic one, of
/// the type <see cref="VbaType.Variant"/>, or one the inference gave a fixed type - carries the kinds
/// it may hold in <see cref="Tags"/>, and its arithmetic follows the rules of <c>Variant</c>s.
/// </summary>
internal readonly record struct VbaValue(IrExpr Expr, VbaType Type) {

  /// <summary>
  /// The expression, computed on its representation: a <c>Currency</c> or a <c>Date</c> read from a
  /// place of its logical type is retagged to its <c>i64</c> or <c>f64</c>, which the operators and the
  /// helpers take; <see cref="VbaLowerer"/> tags it again where it is stored (ADR 0011).
  /// </summary>
  public IrExpr Expr { get; init; } = Expr.Type.Logical is null ? Expr : new IrConvert(Expr.Type.Representation, Expr);

  /// <summary>The kinds the value may hold when it is one of a <c>Variant</c>; <see cref="VbaTags.None"/> for a typed value.</summary>
  public VbaTags Tags { get; init; }

  /// <summary>Whether the value is one of a <c>Variant</c>: its arithmetic promotes, its type is that of its tag.</summary>
  public bool IsVariant => this.Tags != VbaTags.None || this.Type.IsVariant;

  /// <summary>
  /// For the result of one arithmetic operation of <c>Variant</c>s computed exactly as a <c>Double</c>:
  /// the type it promotes from, which with the value gives its tag. <see langword="null"/> for every other value.
  /// </summary>
  public VbaType? Promoted { get; init; }

}
