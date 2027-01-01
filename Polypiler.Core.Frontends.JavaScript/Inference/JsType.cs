using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>The kinds of value the importer tells apart.</summary>
internal enum JsKind {

  /// <summary>Nothing is known yet: no value has reached the place.</summary>
  Unknown,

  /// <summary>No value: what a function returns that returns nothing.</summary>
  Undefined,

  /// <summary>A truth value.</summary>
  Boolean,

  /// <summary>A number: a double, or an integer the program proves.</summary>
  Number,

  /// <summary>A <c>BigInt</c>.</summary>
  BigInt,

  /// <summary>An array.</summary>
  Array,

  /// <summary>An object literal of fixed shape that is never written, compared or extended: a value record.</summary>
  Record,

  /// <summary>A string: a sequence of UTF-16 code units.</summary>
  String,

  /// <summary>A reference to an object of a class of the file.</summary>
  Object,

  /// <summary>
  /// An absent value only - <c>null</c>, <c>undefined</c> or both, which <see cref="JsType.MayBeNull"/>
  /// and <see cref="JsType.MayBeUndefined"/> say. Joined with a value it is that value, which may then
  /// be absent: an optional value of the IR for a scalar, <c>null</c> for a reference.
  /// </summary>
  Null,

  /// <summary>Values of two kinds reach the place, which no type of the IR holds.</summary>
  Conflict,

  /// <summary>A <c>Map</c>: keys of <see cref="JsType.Key"/>, values of <see cref="JsType.Element"/> (#1328).</summary>
  Map,

  /// <summary>A <c>Set</c> of elements of <see cref="JsType.Element"/> (#1328).</summary>
  Set,

  /// <summary>A function value: one of the functions of a <see cref="FunctionShape"/>.</summary>
  Function,

  /// <summary>A generator object, which yields values of <see cref="JsType.Element"/> once (#1327).</summary>
  Sequence

}

/// <summary>
/// What is proven about the values of an expression or a variable. A number is a double unless every
/// value is an integer of a known range; the range of an integer is the range of the IR type that
/// produced it, never a guess from the values a program happens to use. A literal alone commits to
/// no width: it takes the type of whatever it is joined with, when that type holds it.
/// </summary>
internal sealed record JsType {

  private static readonly IrType[] _words = [IrType.U8, IrType.I8, IrType.U16, IrType.I16, IrType.I32, IrType.U32];
  private static readonly IrType[] _longs = [IrType.I64, IrType.U64];

  private JsType(JsKind kind) => this.Kind = kind;

  /// <summary>The kind of the values.</summary>
  public JsKind Kind { get; }

  /// <summary>Whether a number is not a proven integer: 32 for a binary32 number, 64 for a double, 0 for an integer.</summary>
  public int Float { get; private init; }

  /// <summary>The smallest value of an integer or a bounded <c>BigInt</c>.</summary>
  public Int128 Low { get; private init; }

  /// <summary>The largest value of an integer or a bounded <c>BigInt</c>.</summary>
  public Int128 High { get; private init; }

  /// <summary>Whether the range comes from literals only, which fit any type that holds them.</summary>
  public bool IsLiteral { get; private init; }

  /// <summary>
  /// Whether a double is proven whole (#1413): every value but a NaN is an integer from <see cref="Low"/>
  /// to <see cref="High"/> - what <c>parseInt</c> yields of a text of a bounded length and proven digits.
  /// </summary>
  public bool IsWhole { get; private init; }

  /// <summary>
  /// Whether an integer element JSDoc states as <c>T[]</c> takes a whole double of its range (#1413): the
  /// store converts it, trapping on a NaN, which the Array JavaScript fills would keep.
  /// </summary>
  public bool AdmitsWhole { get; private init; }

  /// <summary>
  /// Whether an integer that admits whole doubles is a contract (<c>--jsdoc-contracts</c>): it takes an exact integer of any range
  /// as well, checked where it is stored (#1416). A JSDoc type is a hint otherwise, and a wider value widens the place (#2450).
  /// </summary>
  public bool Checks { get; private init; }

  /// <summary>The type with every integer that admits whole doubles a contract (<see cref="Checks"/>), an element of an array included.</summary>
  public JsType Contract()
    => this.AdmitsWhole ? this with { Checks = true }
      : this.Element is { } element && element.Contract() is var contracted && contracted != element ? this with { Element = contracted } : this;

  /// <summary>A double whose every value but a NaN is an integer of a range (#1413).</summary>
  /// <param name="low">The smallest integer.</param>
  /// <param name="high">The largest integer.</param>
  /// <returns>The type.</returns>
  /// <param name="mayBeNaN">Whether a NaN is among the values; an exact integer by construction - a sum, a difference, a product of integers below 2^53 (#1416) - is never one.</param>
  public static JsType Whole(Int128 low, Int128 high, bool mayBeNaN = true) => new(JsKind.Number) { Float = 64, Low = low, High = high, IsWhole = true, MayBeNaN = mayBeNaN };

  /// <summary>A Number that is an integer of a range of 32 bits.</summary>
  /// <param name="low">The smallest integer.</param>
  /// <param name="high">The largest integer.</param>
  /// <returns>The type.</returns>
  public static JsType Integer(Int128 low, Int128 high) => new(JsKind.Number) { Low = low, High = high };

  /// <summary>Whether a whole double may be a NaN; one that is never a NaN is an integer a double holds exactly (#1416).</summary>
  public bool MayBeNaN { get; private init; }

  /// <summary>The type of a value read from a place: an integer that takes no whole double of its own (#1416).</summary>
  public JsType Read => this.AdmitsWhole ? this with { AdmitsWhole = false, Checks = false } : this;

  /// <summary>
  /// Whether the values are integers and no NaN (#1416): an integer, or a whole double that is never a NaN -
  /// a sum, a difference, a product of integers, which a double computes as JavaScript does, past 2^53 too.
  /// </summary>
  public bool IsExactInteger => this.IsInteger || (this.IsWhole && !this.MayBeNaN && !this.IsAbsent);

  /// <summary>A stated integer as one that takes an exact integer of any range and a whole double of its own, converted with a check (#1416); any other type as it is.</summary>
  public JsType Admitting() => this is { IsInteger: true, IsAbsent: false, Enum: null } ? this with { AdmitsWhole = true } : this;

  /// <summary>The stated array as one whose integer elements take whole doubles of their range (#1413); any other type as it is.</summary>
  public JsType AdmittingWhole()
    => this.Element is { IsInteger: true } element ? this with { Element = element with { AdmitsWhole = true } } : this;

  /// <summary>Whether a <c>BigInt</c> has no bound, so that no type of the IR holds it.</summary>
  public bool IsUnbounded { get; private init; }

  /// <summary>The type of the elements of an array.</summary>
  public JsType? Element { get; private init; }

  /// <summary>Whether an array is a JavaScript <c>Array</c>, which stores a value as it is, rather than a typed array, which converts it.</summary>
  public bool IsPlain { get; private init; }

  /// <summary>
  /// Whether JSDoc states the array as <c>T[]</c> of numbers, which says what its elements are but not
  /// whether it is an <c>Array</c> or a typed array (#1374): the calls of the file say that, and where
  /// none passes one, whether the function itself requires an <c>Array</c>. Of a <c>BigInt</c>, whether
  /// JSDoc states <c>int64</c> or <c>uint64</c>, which says the range but not whether the place holds
  /// Numbers or BigInts (#1401): the values that reach it say that, and where none does, it is a <c>BigInt</c>.
  /// </summary>
  public bool IsStated { get; private init; }

  /// <summary>The array of the elements JSDoc states, of no kind decided yet: a typed array until something decides; the 64-bit integer JSDoc states, a <c>BigInt</c> until something decides.</summary>
  public JsType AsStated() => this with { IsStated = true };

  /// <summary>The stated type as the one it is where nothing else decides: a typed array, a <c>BigInt</c> of the stated range.</summary>
  public JsType Decided => this with { IsStated = false };

  /// <summary>
  /// The stated array as the kind of array an argument is: an <c>Array</c> - a list where the argument
  /// is one - or a typed array, of the stated elements, decided; <see langword="null"/> for an argument that is no array.
  /// The stated 64-bit integer as the kind of integer an argument is: the Number it is, or the stated <c>BigInt</c>.
  /// </summary>
  public JsType? ShapedAs(JsType argument)
    // A stated 64-bit integer is a Number where a Number is passed, the stated BigInt where a BigInt is (#1401), which the call then keeps or is refused for.
    => this.Kind == JsKind.BigInt ? (argument.Kind == JsKind.Number ? argument : argument.Kind == JsKind.BigInt ? this.Decided : null)
    // A view of the stated elements is a view: the place takes the whole typed array as a view of all of it as well (#2757).
    : argument is { Kind: JsKind.Array, IsView: true, IsStated: false } && this.Element?.Ir is { IsNumeric: true } viewed && viewed == argument.Element!.Ir ? argument
    // A stated Array of numbers nothing has decided, of a function outside callers reach, whose elements the stated ones do not hold, is
    // an Array, whose stated elements join the ones stated here (#3540): ml-kem's uncalled ntt(poly) of int32[] into CopyArray's uint8[].
    : argument is { Kind: JsKind.Array, IsView: false, IsStated: true, Element: { Kind: JsKind.Number } given } && this.Element is { Kind: JsKind.Number } stated
      && Join(stated, given) is var joined && joined.Ir != stated.Ir ? ArrayOf(joined, true)
    // Any other argument that is a stated array nothing has decided either decides nothing.
    : argument.Kind != JsKind.Array || argument.IsView || argument.IsStated ? null
      : argument.IsGrowable ? ListOf(this.InnerShapedAs(argument))
      : argument.IsPlain ? ArrayOf(this.InnerShapedAs(argument), true)
      // An Array of BigInts JSDoc states is the BigInt64Array or BigUint64Array passed, which wraps what is stored into it (#2527).
      : this.Element is { Kind: JsKind.BigInt } && argument.Element is { Kind: JsKind.BigInt } ? argument
      : this.Decided;

  /// <summary>The stated elements of an array of arrays as the kind of array the argument's elements are: a list where they grow (#2431).</summary>
  private JsType InnerShapedAs(JsType argument)
    // Views of the stated elements stay the stated arrays: a function that only reads them takes copies, any other is refused (#2839).
    => this.Element is { Kind: JsKind.Array } inner && argument.Element is { Kind: JsKind.Array } given && inner.ShapedAs(given) is { IsView: false } shaped ? shaped : this.Element!;

  /// <summary>The keys and value types of a record.</summary>
  public RecordShape? Shape { get; private init; }

  /// <summary>The class of a reference to an object.</summary>
  public ClassModel? Class { get; private init; }

  /// <summary>Whether <c>null</c> reaches the place as well.</summary>
  public bool MayBeNull { get; private init; }

  /// <summary>Whether <c>undefined</c> reaches the place as well: <c>undefined</c>, <c>void 0</c>, <c>return;</c>, the end of a function, a missing argument.</summary>
  public bool MayBeUndefined { get; private init; }

  /// <summary>Whether an absent value reaches the place.</summary>
  public bool IsAbsent => this.MayBeNull || this.MayBeUndefined;

  /// <summary>The type without its absent values: what ToNumber or a test leaves of a value that is present.</summary>
  public JsType Present => this with { MayBeNull = false, MayBeUndefined = false, IsHole = false };

  /// <summary>
  /// Whether an element of a list may be a hole that a store past its length left (#2732), which reads <c>undefined</c>: a list of
  /// such numbers is one of optional doubles, where a list of doubles <c>undefined</c> reaches otherwise stays one of doubles. In a
  /// list of arrays it is the null reference (#3952).
  /// </summary>
  public bool IsHole { get; private init; }

  /// <summary>The type of an element of a list of numbers or arrays a store past its length may leave holes in (#2732, #3952).</summary>
  /// <param name="element">The type of the elements stored.</param>
  /// <returns>The type, which <c>undefined</c> reaches as well.</returns>
  public static JsType Holed(JsType element) => Join(element, UndefinedValue) with { IsHole = true };

  /// <summary>
  /// The type of an optional key of a typedef (#1409): its stated type, or <c>undefined</c> where a value
  /// leaves the key out. An integer stays one: an operator that computes with it unchecked sees a NaN
  /// where it is undefined, a test that proves it present the integer.
  /// </summary>
  public JsType OrUndefined() => this with { MayBeUndefined = true };

  /// <summary>
  /// The type of an optional parameter null reaches as well (#2936): its stated type still, also a string's, whose caller from
  /// outside passes a string. What tells the two absent values apart sees that both reach it.
  /// </summary>
  public JsType OrNull() => this with { MayBeNull = true };

  /// <summary>The type with the absent values that reach another place.</summary>
  public JsType AbsentAs(JsType other) => this with { MayBeNull = other.MayBeNull, MayBeUndefined = other.MayBeUndefined };

  /// <summary>The functions a function value may be.</summary>
  public FunctionShape? Callable { get; private init; }

  /// <summary>The type of the values of a shape of functions.</summary>
  public static JsType Function(FunctionShape shape) => new(JsKind.Function) { Callable = shape.Root };

  /// <summary>
  /// The enum every value is a member of, for an integer that only members of one enum object reach
  /// (and literals equal to a member); otherwise <see langword="null"/>.
  /// </summary>
  public IrEnumType? Enum { get; private init; }

  /// <summary>The type of a member of an enum object: the literal of its value, which stays the enum's while only members join it.</summary>
  /// <param name="type">The enum.</param>
  /// <param name="value">The value of the member.</param>
  /// <returns>The type.</returns>
  public static JsType Member(IrEnumType type, long value) => new(JsKind.Number) { Low = value, High = value, IsLiteral = true, Enum = type };

  /// <summary>The type without the enum: the integers it holds.</summary>
  public JsType Plain => this.Enum is null ? this : this with { Enum = null };

  /// <summary>The two kinds of a conflict, as a diagnostic names them.</summary>
  public (string First, string Second) Kinds { get; private init; }

  /// <summary>
  /// Whether a conflict joins values a variant holds - numbers, truth values, strings, <c>null</c> and
  /// <c>undefined</c> - which the place then holds as a <c>variant</c> under JavaScript's semantics
  /// table (#1593).
  /// </summary>
  public bool IsDynamic { get; private init; }

  /// <summary>
  /// For a conflict of BigInts and Numbers, as an Array of BigInts a helper clears with the Number 0 holds (#3015): the BigInts and the
  /// Numbers, each joined over the values of its kind, which a closed union of the IR holds together; <see langword="null"/> otherwise.
  /// </summary>
  public (JsType Big, JsType Number)? Parts { get; private init; }

  /// <summary>Whether the values are BigInts and Numbers, a closed union of the IR (<see cref="Parts"/>).</summary>
  public bool IsBigOrNumber => this.Parts is not null;

  /// <summary>The values of BigInts and Numbers both reach, each kind joined on its own.</summary>
  private static JsType BigOrNumber(JsType big, JsType number) => new(JsKind.Conflict) { Kinds = ("bigint", "number"), Parts = (big, number) };

  /// <summary>The part of a <see cref="IsBigOrNumber"/> type of the kind of another type, or <see langword="null"/> where that is of neither kind.</summary>
  public JsType? PartLike(JsType other) => other.Kind switch {
    JsKind.BigInt => this.Parts!.Value.Big,
    JsKind.Number => this.Parts!.Value.Number,
    _ => null
  };

  /// <summary>A value of any of the kinds a variant holds: what an operator on one gives where the table states nothing narrower.</summary>
  public static JsType Dynamic { get; } = new(JsKind.Conflict) { Kinds = ("number", "string"), IsDynamic = true };

  /// <summary>Whether a variant holds every value of the type: a number, a truth value, a string, an absent value or a variant.</summary>
  public bool IsVariantable => this.Kind is JsKind.Number or JsKind.Boolean or JsKind.String or JsKind.Undefined or JsKind.Null || this.IsDynamic;

  /// <summary>
  /// Whether a variant may hold a BigInt (#4184): a place a BigInt and a value of another kind reach. Its arithmetic and bitwise
  /// operators give a variant, a BigInt where both operands are one; a variant that never holds one keeps the Number they give.
  /// </summary>
  public bool MayBeBig { get; private init; }

  /// <summary>Whether a value of the type may be a BigInt: a BigInt, or a variant that may hold one.</summary>
  public bool MayHoldBig => this.Kind == JsKind.BigInt || this.IsBigOrNumber || this.MayBeBig;

  /// <summary>Whether a variant holds the values of the type: those <see cref="IsVariantable"/> says, and a BigInt (#4184), which no typed operator mixes with them.</summary>
  public bool IsHeld => this.IsVariantable || this.Kind == JsKind.BigInt || this.IsBigOrNumber;

  /// <summary>A value of any kind a variant holds, a BigInt included: what an operator on a variant that may hold one gives.</summary>
  public static JsType DynamicBig { get; } = new(JsKind.Conflict) { Kinds = ("number", "bigint"), IsDynamic = true, MayBeBig = true };

  /// <summary>Nothing known yet.</summary>
  public static JsType Unknown { get; } = new(JsKind.Unknown);

  /// <summary>No value.</summary>
  public static JsType Undefined { get; } = new(JsKind.Undefined);

  /// <summary>A truth value.</summary>
  public static JsType Boolean { get; } = new(JsKind.Boolean);

  /// <summary>A double.</summary>
  public static JsType F64 { get; } = new(JsKind.Number) { Float = 64 };

  /// <summary>A binary32 number.</summary>
  public static JsType F32 { get; } = new(JsKind.Number) { Float = 32 };

  /// <summary>A signed 32-bit integer.</summary>
  public static JsType I32 { get; } = Of(IrType.I32);

  /// <summary>An unsigned 32-bit integer.</summary>
  public static JsType U32 { get; } = Of(IrType.U32);

  /// <summary>A string.</summary>
  public static JsType String { get; } = new(JsKind.String);

  /// <summary><c>null</c>.</summary>
  public static JsType Null { get; } = new(JsKind.Null) { MayBeNull = true };

  /// <summary><c>undefined</c> as a value: the literal, <c>void 0</c>, a <c>return;</c> or the end of a function that returns a value elsewhere.</summary>
  public static JsType UndefinedValue { get; } = new(JsKind.Null) { MayBeUndefined = true };

  /// <summary>A reference to an object of a class.</summary>
  public static JsType Object(ClassModel type) => new(JsKind.Object) { Class = type };

  /// <summary>A <c>BigInt</c> without a bound.</summary>
  public static JsType UnboundedBigInt { get; } = new(JsKind.BigInt) { IsUnbounded = true };

  /// <summary>The type of the values an IR type holds; an array of it is a typed array, and a value of an enum is one of its members' type.</summary>
  public static JsType Of(IrType type) => type.EnumType is { } named ? new(JsKind.Number) { Low = IrOperators.Minimum(type), High = IrOperators.Maximum(type), Enum = named } : type.Kind switch {
    IrTypeKind.Optional => Of(type.Underlying!) with { MayBeNull = true },
    IrTypeKind.Void => Undefined,
    IrTypeKind.Bool => Boolean,
    IrTypeKind.F32 => F32,
    IrTypeKind.F64 => F64,
    IrTypeKind.String => String,
    // An array of strings or of truth values is a JavaScript Array: no typed array holds either (#2655).
    IrTypeKind.Array => ArrayOf(Of(type.Element!), type.Element!.IsString || type.Element == IrType.Bool),
    IrTypeKind.Span or IrTypeKind.ReadOnlySpan => ViewOf(Of(type.Element!)),
    IrTypeKind.Sequence => SequenceOf(Of(type.Element!)),
    IrTypeKind.BigInt => UnboundedBigInt,
    // A union of a BigInt and a Number is the values of both (#3015); no other union comes from JavaScript.
    IrTypeKind.Union when type.UnionType!.Members is [var one, var other] && Of(one) is var first && Of(other) is var second && first.Kind != second.Kind
      => first.Kind == JsKind.BigInt ? BigOrNumber(first, second) : BigOrNumber(second, first),
    _ => new(type.IsLong ? JsKind.BigInt : JsKind.Number) { Low = IrOperators.Minimum(type), High = IrOperators.Maximum(type) }
  };

  /// <summary>The type of a numeric literal: an integer when it is one of 32 bits, otherwise a double. The negative zero is a double.</summary>
  public static JsType Literal(double value)
    => value == Math.Floor(value) && value >= int.MinValue && value <= uint.MaxValue && !(value == 0 && double.IsNegative(value))
      ? new(JsKind.Number) { Low = (Int128)value, High = (Int128)value, IsLiteral = true }
      : F64;

  /// <summary>A <c>BigInt</c> between two bounds a 64-bit integer holds.</summary>
  public static JsType BigWhole(Int128 low, Int128 high) => new(JsKind.BigInt) { Low = low, High = high };

  /// <summary>The type of a <c>BigInt</c> literal: bounded when 64 bits hold it.</summary>
  public static JsType BigLiteral(System.Numerics.BigInteger value)
    => value >= long.MinValue && value <= ulong.MaxValue
      ? new(JsKind.BigInt) { Low = (Int128)value, High = (Int128)value, IsLiteral = true }
      : UnboundedBigInt;

  /// <summary>A view of the elements of a typed array: what <c>subarray</c> makes, a <c>Span</c> of the IR (#1325).</summary>
  /// <param name="element">The type of every element.</param>
  /// <returns>The view type.</returns>
  public static JsType ViewOf(JsType element) => new(JsKind.Array) { Element = element, IsView = true };

  /// <summary>Whether the value is a view of a typed array, made by <c>subarray</c>, rather than an array of its own.</summary>
  public bool IsView { get; private init; }

  /// <summary>
  /// Whether an Array and a typed array of one array type of the IR both reach the place (#2344): it is the
  /// Array, and what tells the two apart - <c>Array.isArray</c>, a method whose result is of the receiver's
  /// kind or that only one of them has - is refused of it.
  /// </summary>
  public bool IsMixed { get; private init; }

  /// <summary>
  /// The element type of the typed arrays a list of the elements of both a list and a typed array may be (#2688): such a typed array wraps a
  /// store - a <c>Uint8Array</c> keeps 300 as 44 - where an Array keeps it, so a store into the list must store what that type holds unchanged.
  /// <see langword="null"/> where no typed array reaches the list.
  /// </summary>
  public IrType? Wrapped { get; private init; }

  /// <summary>
  /// Whether a view escapes the stack of the function that holds it: it is stored into a field, or reaches a
  /// place a stored view reaches. Such a view is a <c>Memory</c> of the IR (#1325), every other one a <c>Span</c>.
  /// </summary>
  public bool IsMemory { get; private init; }

  /// <summary>The type of a value stored into a field: a view that escapes, which is a memory; any other type as it is.</summary>
  public JsType Stored() => this.IsView ? this with { IsMemory = true } : this;

  /// <summary>An array type.</summary>
  public static JsType ArrayOf(JsType element, bool plain)
    // An Array of objects, of arrays or of collections is a list (#1365): no array of the IR holds a reference.
    => plain && element.Kind is JsKind.Object or JsKind.Array or JsKind.Map or JsKind.Set ? ListOf(element) : new(JsKind.Array) { Element = element, IsPlain = plain };

  /// <summary>
  /// Whether a JavaScript <c>Array</c> changes its length - <c>push</c>, <c>pop</c>, <c>splice</c>, a
  /// write of <c>length</c> or at <c>a[a.length]</c> - so that it is a list of the IR (#1328); an array
  /// whose length never changes stays an array.
  /// </summary>
  public bool IsGrowable { get; private init; }

  /// <summary>The type of the keys of a <c>Map</c>.</summary>
  public JsType? Key { get; private init; }

  /// <summary>A <c>Map</c> type.</summary>
  public static JsType MapOf(JsType key, JsType value) => new(JsKind.Map) { Key = key, Element = value };

  /// <summary>A <c>Set</c> type.</summary>
  public static JsType SetOf(JsType element) => new(JsKind.Set) { Element = element };

  /// <summary>The type of a generator object that yields values of a type.</summary>
  public static JsType SequenceOf(JsType element) => new(JsKind.Sequence) { Element = element };

  /// <summary>The IR type of a key, a value or an element of a map or a set: what the values reaching it are, a double where nothing reached it.</summary>
  private static IrType Held(JsType type) => type.Ir is { } held && (held.IsNumeric || held == IrType.Bool || held.IsString || held.IsObject || held.IsStruct || held.IsCollection) ? held : IrType.F64;

  /// <summary>The type of a JavaScript <c>Array</c> that changes its length.</summary>
  public static JsType ListOf(JsType element) => new(JsKind.Array) { Element = element, IsPlain = true, IsGrowable = true };

  /// <summary>
  /// The list of the elements of both a list and a typed array that reach a place that only reads them (#2431): the typed
  /// array enters as a copy, which nobody writes, and what tells the two apart is refused of it, as of any place both reach.
  /// </summary>
  /// <param name="element">The type of every element.</param>
  /// <returns>The list type.</returns>
  public static JsType MixedListOf(JsType element) => ListOf(element) with { IsMixed = true };

  /// <summary>
  /// The Array of a fixed length of one array type of the IR that an Array and a typed array of it reach (#2344): what the place they
  /// join to holds, and the copy <c>slice</c> makes of it, a new one of the kind it holds. The copy keeps what a typed array it may be
  /// wraps, as a store into it reaches no typed array the inference could see.
  /// </summary>
  /// <param name="copied">The type of the place copied.</param>
  /// <returns>The array type.</returns>
  public static JsType MixedArrayOf(JsType copied) => ArrayOf(copied.Element!, true) with { IsMixed = true, Wrapped = copied.Wrapped ?? copied.Element!.Ir };

  /// <summary>The same array as one that changes its length.</summary>
  public JsType Grown => ListOf(this.Element!) with { MayBeNull = this.MayBeNull, MayBeUndefined = this.MayBeUndefined };

  /// <summary>The same array holding elements of another type (#4156).</summary>
  /// <param name="element">The type of every element.</param>
  /// <returns>The array type.</returns>
  public JsType Holding(JsType element) => this with { Element = element };

  /// <summary>The same array as a list whose elements may be holes (#3952).</summary>
  public JsType WithHoles => ListOf(Holed(this.Element!)) with { MayBeNull = this.MayBeNull, MayBeUndefined = this.MayBeUndefined };

  /// <summary>The type of a record of a shape.</summary>
  public static JsType Record(RecordShape shape) => new(JsKind.Record) { Shape = shape };

  /// <summary>Whether the type is a record or holds one, as an element or a value: such a type has its struct only once the shapes are named.</summary>
  public bool HasRecord => this.Kind == JsKind.Record || this.Element is { HasRecord: true } || this.Key is { HasRecord: true };

  /// <summary>Whether the values are proven integers. An absent value is no integer, but null is 0 to every operator that computes with it.</summary>
  public bool IsInteger => this.Kind == JsKind.Number && this.Float == 0 && !this.MayBeUndefined;

  /// <summary>Whether the values are integers that one of the two 32-bit types holds.</summary>
  public bool IsWord => this.IsInteger && (this.Within(IrType.I32) || this.Within(IrType.U32));

  /// <summary>Whether every value is a value of an integer type.</summary>
  public bool Within(IrType type) => this.Low >= IrOperators.Minimum(type) && this.High <= IrOperators.Maximum(type);

  /// <summary>
  /// The IR type that holds the values, or <see langword="null"/> when there is none: for an
  /// unbounded <c>BigInt</c>, a conflict, and a place nothing has reached.
  /// </summary>
  public IrType? Ir => this.IsAbsent && (this.Kind is JsKind.Number or JsKind.Boolean or JsKind.BigInt || this is { Kind: JsKind.Array, IsView: true, MayBeUndefined: false })
    // A place both absent values reach keeps them apart: an optional of both (#2029). A view that may be null is an optional memory,
    // where a span could be of the stack (#2848).
    ? ((this.IsView ? this.Present.Stored() : this.Present).Ir is { } present ? IrType.Optional(present, this.MayBeNull && this.MayBeUndefined ? IrMissing.Null | IrMissing.Undefined : IrMissing.Null) : null)
    : this.Kind switch {
      JsKind.Undefined => IrType.Void,
      JsKind.Boolean => IrType.Bool,
      JsKind.Number when this.Float == 32 => IrType.F32,
      JsKind.Number when this.Float == 64 => IrType.F64,
      JsKind.Number when this.Enum is { } named => named.Type,
      JsKind.Number => (this.IsLiteral ? _words.Skip(4) : _words).First(this.Within),
      JsKind.BigInt when !this.IsUnbounded => _longs.FirstOrDefault(this.Within) ?? IrType.BigInt,
      JsKind.BigInt => IrType.BigInt,
      JsKind.String => IrType.String,
      JsKind.Array when this.IsView => this.IsMemory ? IrType.Memory(this.ViewedElement) : IrType.Span(this.ViewedElement),
      // A list only absent values reach holds the widest optional number, which any number stored later fits; a list of optional
      // integers is one of the IR (#2676), and so is one of numbers with holes (#2732); one of doubles that may be absent otherwise
      // stays a list of doubles, as it was before.
      JsKind.Array when this.IsGrowable && this.Element!.Kind == JsKind.Null
        => IrType.List(IrType.Optional(IrType.F64, this.Element.MayBeNull && this.Element.MayBeUndefined ? IrMissing.Null | IrMissing.Undefined : IrMissing.Null)),
      JsKind.Array when this.IsGrowable => IrType.List(this.Element!.Ir is { } listed && (listed.IsNumeric || listed == IrType.Bool || listed.IsBigInt || listed.IsStruct || listed.IsString || listed.IsObject || listed.IsCollection || listed.IsArray || listed.IsFunction || listed.IsUnion || listed == IrType.Variant || listed.IsOptional && (listed.Underlying!.IsInteger || this.Element.IsHole)) ? listed : IrType.F64),
      JsKind.Array => IrType.Array(this.Element!.Ir is { } element && (element.IsNumeric || element == IrType.Bool || element.IsBigInt || element.IsStruct || element.IsString || element.IsFunction || element.IsUnion || element == IrType.Variant) ? element : IrType.F64),
      JsKind.Function => this.Callable!.Signature,
      JsKind.Record => IrType.Struct(this.Shape!.Registry.Declare(this.Shape)),
      JsKind.Map => IrType.Map(Held(this.Key!), Held(this.Element!), MapOrder.Insertion),
      JsKind.Set => IrType.Set(Held(this.Element!), MapOrder.Insertion),
      JsKind.Object => IrType.Object(this.Class!.Ir),
      JsKind.Sequence => this.Element!.Ir is { } produced ? (IrSequences.IsElement(produced) ? IrType.Sequence(produced, false) : null) : this.Element.Kind == JsKind.Unknown ? IrType.Sequence(IrType.F64, false) : null,
      JsKind.Conflict when this.IsDynamic => IrType.Variant,
      JsKind.Conflict when this.Parts is { Big.Ir: { } big, Number.Ir: { } number } => IrType.Union(big, number),
      _ => null
    };

  /// <summary>The IR type of the elements of a view: a number type, a double where nothing better is known.</summary>
  private IrType ViewedElement => this.Element!.Ir is { IsNumeric: true } viewed ? viewed : IrType.F64;

  /// <summary>The type as a diagnostic names it: the kind, and for an array its elements.</summary>
  public string Describe() => this.Kind != JsKind.Null && this.IsAbsent ? $"{this.Present.Describe()} or {Absence(this)}" : this.Kind switch {
    JsKind.Undefined => "undefined",
    JsKind.Boolean => "boolean",
    JsKind.Number => "number",
    JsKind.BigInt => "bigint",
    JsKind.String => "string",
    JsKind.Array when this.IsGrowable => $"a list of {this.Element!.Describe()}",
    JsKind.Array => this.Element!.HasRecord ? $"{this.Element.Describe()}[]" : Spell(this.Ir!),
    JsKind.Record => this.Shape!.ToString(),
    JsKind.Map => $"a Map of {this.Key!.Describe()} to {this.Element!.Describe()}",
    JsKind.Set => $"a Set of {this.Element!.Describe()}",
    // An object of the class made for a literal is named as the literal is (#1388).
    JsKind.Object => this.Class!.RecordKeys is { } keys ? $"{{ {string.Join(", ", keys)} }}" : this.Class.Name,
    JsKind.Null => Absence(this),
    JsKind.Function => "a function",
    JsKind.Sequence => $"a generator of {this.Element!.Describe()}",
    JsKind.Conflict when this.IsDynamic => "a variant",
    JsKind.Conflict when this.IsBigOrNumber => "bigint or number",
    _ => "nothing"
  };

  /// <summary>The absent values that reach a place, as a diagnostic names them.</summary>
  private static string Absence(JsType type) => type.MayBeNull && type.MayBeUndefined ? "null or undefined" : type.MayBeUndefined ? "undefined" : "null";

  /// <summary>The JSDoc spelling of an IR type.</summary>
  public static string Spell(IrType type) => type.Kind switch {
    IrTypeKind.Void => "void",
    IrTypeKind.Bool => "boolean",
    IrTypeKind.I8 => "int8",
    IrTypeKind.U8 => "uint8",
    IrTypeKind.I16 => "int16",
    IrTypeKind.U16 => "uint16",
    IrTypeKind.I32 => "int32",
    IrTypeKind.U32 => "uint32",
    IrTypeKind.I64 => "int64",
    IrTypeKind.U64 => "uint64",
    IrTypeKind.F32 => "float32",
    IrTypeKind.F64 => "float64",
    IrTypeKind.BigInt => "bigint",
    IrTypeKind.Struct => type.Declaration!.Name,
    IrTypeKind.Span or IrTypeKind.ReadOnlySpan or IrTypeKind.Memory or IrTypeKind.ReadOnlyMemory => Spell(type.Element!) + " view",
    IrTypeKind.String => "string",
    IrTypeKind.List => Spell(type.Element!) + " list",
    IrTypeKind.Map => $"Map<{Spell(type.Key!)}, {Spell(type.Element!)}>",
    IrTypeKind.Set => $"Set<{Spell(type.Element!)}>",
    IrTypeKind.Object => type.Declaration!.Name,
    IrTypeKind.Sequence => $"Generator<{Spell(type.Element!)}>",
    // A stated int|null is an optional value (#1377): its spelling, which a JSDoc reason names, is the one JSDoc writes.
    IrTypeKind.Optional => Spell(type.Underlying!) + "|null",
    IrTypeKind.Function => type.Signature!.ToString(),
    // A value of any kind (ADR 0300), which a field values of two kinds reach holds.
    IrTypeKind.Variant => "any value",
    // A BigInt or a Number (#3015), as JSDoc writes a union.
    IrTypeKind.Union => string.Join("|", type.UnionType!.Members.Select(Spell)),
    _ => Spell(type.Element!) + "[]"
  };

  /// <summary>
  /// The type of a place that values of both types reach. Integers join to the smallest integer type
  /// that holds both and, when 32 bits do not, to the whole doubles of both ranges (#3643): a double
  /// holds every 32-bit integer exactly.
  /// Two kinds join to a conflict, which stays one whatever else is joined.
  /// </summary>
  public static JsType Join(JsType first, JsType second) {
    // BigInts and Numbers join each to its own kind (#3015); anything else they meet is a conflict no union holds, which stays one.
    if ((first.IsBigOrNumber || second.IsBigOrNumber) && first is not { Kind: JsKind.Conflict, IsBigOrNumber: false } && second is not { Kind: JsKind.Conflict, IsBigOrNumber: false })
      return second.Kind == JsKind.Unknown ? first : first.Kind == JsKind.Unknown ? second : BigOrNumberJoin(first, second);

    // A variant joined to a value it does not hold is a conflict no variant holds either.
    if (first.Kind == JsKind.Conflict || second.Kind == JsKind.Unknown)
      return first.IsDynamic && second.Kind != JsKind.Unknown && !second.IsHeld ? Conflict(first, second) : Holding(first, second);

    if (second.Kind == JsKind.Conflict || first.Kind == JsKind.Unknown)
      return second.IsDynamic && first.Kind != JsKind.Unknown && !first.IsHeld ? Conflict(first, second) : Holding(second, first);

    // An absent value joins any value to that value, which may then be absent as well (#1322).
    if (first.IsAbsent || second.IsAbsent) {
      var isNull = first.MayBeNull || second.MayBeNull;
      var isUndefined = first.MayBeUndefined || second.MayBeUndefined;
      // The undefined of a function that returns nothing is one of the absent values where the other side may be undefined too (#2999).
      var present = first.Kind == JsKind.Null || (isUndefined && first.Kind == JsKind.Undefined && second.Kind != JsKind.Null) ? second.Present
        : second.Kind == JsKind.Null || (isUndefined && second.Kind == JsKind.Undefined) ? first.Present
        : Join(first.Present, second.Present);
      // A record that null reaches is an object of a class made for its keys, which may be null as a struct may not (#2793).
      if (isNull && present is { Kind: JsKind.Record, Shape: { } shape } && shape.Registry.Classes.Alone(shape) is { } made)
        present = Object(made);

      var absent = Absent(present, isNull, isUndefined);
      // A hole stays one whatever else an element is (#2732, #3952).
      return (first.IsHole || second.IsHole) && absent is { Kind: JsKind.Number or JsKind.Array, MayBeUndefined: true } ? absent with { IsHole = true } : absent;
    }

    if (first.Kind != second.Kind)
      return first.Kind == JsKind.BigInt && second.Kind == JsKind.Number ? BigOrNumber(first, second)
        : first.Kind == JsKind.Number && second.Kind == JsKind.BigInt ? BigOrNumber(second, first)
        : first.Kind == JsKind.Record && second.Kind == JsKind.Object ? Meet(first, second)
        : second.Kind == JsKind.Record && first.Kind == JsKind.Object ? Meet(second, first)
        : Conflict(first, second);

    switch (first.Kind) {
      case JsKind.Number when (first.Enum ?? second.Enum) is { } named:
        // Members of one enum, and literals that are members, stay the enum's; anything else joins as the numbers they are.
        bool Fits(JsType type) => type.Enum == named || (type.Enum is null && type.IsLiteral && type.Low == type.High && named.MemberOf((long)type.Low) is not null);
        return Fits(first) && Fits(second)
          ? new(JsKind.Number) { Low = Int128.Min(first.Low, second.Low), High = Int128.Max(first.High, second.High), IsLiteral = first.IsLiteral && second.IsLiteral, Enum = named }
          : Join(first.Plain, second.Plain);
      case JsKind.Number:
        // An integer element JSDoc states holds a whole double or an integer of its range as it is (#1413).
        if (first.AdmitsWhole || second.AdmitsWhole) {
          var (admitting, other) = first.AdmitsWhole ? (first, second) : (second, first);
          // An exact integer of a wider range as well where the type is a contract, a whole double or an integer: the store checks it (#1416).
          return (other.IsWhole || other.IsInteger) && other.Enum is null && (other.Within(admitting.Ir!) || (admitting.Checks && other.IsExactInteger))
            ? admitting : Join(admitting with { AdmitsWhole = false, Checks = false }, other with { AdmitsWhole = false, Checks = false });
        }

        if (first.Float != 0 || second.Float != 0) {
          // Whole doubles and integers join to the whole doubles of both ranges.
          if ((first.IsWhole || second.IsWhole) && (first.IsWhole || first.IsInteger) && (second.IsWhole || second.IsInteger))
            return Whole(Int128.Min(first.Low, second.Low), Int128.Max(first.High, second.High), first.MayBeNaN || second.MayBeNaN);

          return first.Float == 32 && second.Float == 32 ? F32 : F64;
        }

        // Integers no 32-bit word holds both of are the whole doubles of both ranges, never a NaN (#3643).
        return Hull(first, second, _words) ?? Whole(Int128.Min(first.Low, second.Low), Int128.Max(first.High, second.High), false);
      case JsKind.BigInt:
        return first.IsUnbounded || second.IsUnbounded ? UnboundedBigInt : Hull(first, second, _longs) ?? UnboundedBigInt;
      case JsKind.Array:
        // An array JSDoc states and nothing has decided yet is whatever array the program gives it (#1374);
        // one of elements no value has reached yet - new Array(n), [] - takes the stated elements (#1406).
        // One of whole doubles the stated integer elements hold takes them as well (#1413).
        if (first.IsStated != second.IsStated && !first.IsView && !second.IsView) {
          var (stated, given) = first.IsStated ? (first, second) : (second, first);
          var fits = given.IsPlain && given.Element!.IsWhole && stated.Element!.AdmitsWhole && Join(stated.Element, given.Element) == stated.Element;
          return given.Element!.Kind != JsKind.Unknown && !fits ? given
            : (given.IsGrowable ? ListOf(stated.Element!) : ArrayOf(stated.Element!, true)) with { MayBeNull = given.MayBeNull, MayBeUndefined = given.MayBeUndefined, IsMixed = given.IsMixed, Wrapped = given.Wrapped };
        }

        if (first.IsPlain && second.IsPlain) {
          if (!Narrower(first.Wrapped, second.Wrapped, out var held))
            return Conflict(first, second);

          // A copy of a place of both (#2344) whose elements outgrow its typed array is the list an Array and a typed array of other elements are (#2688).
          var element = Join(first.Element!, second.Element!);
          var outgrown = held is not null && element.Ir != held;
          return outgrown && !IsListed(held!) ? Conflict(first, second)
            : (first.IsGrowable || second.IsGrowable || outgrown ? ListOf(element) : ArrayOf(element, true)) with { IsMixed = first.IsMixed || second.IsMixed, Wrapped = held };
        }

        // A list and a typed array of numbers: the list of the elements of both (#2688).
        if (first.IsGrowable || second.IsGrowable)
          return Listed(first, second);

        // A view that escapes makes every view that reaches the same place one that escapes.
        // Two views otherwise join what they view and what they may be, whichever comes first: a join that kept one of them would
        // swap between two calls that pass views of different ranges, and the fixpoint would never end.
        if (first.IsView && second.IsView && first.ViewedElement == second.ViewedElement) {
          var (kept, other) = second.IsMemory && !first.IsMemory ? (second, first) : (first, second);
          return kept with { Element = Join(kept.Element!, other.Element!), MayBeNull = kept.MayBeNull || other.MayBeNull, MayBeUndefined = kept.MayBeUndefined || other.MayBeUndefined };
        }

        // A typed array and a view of the same elements: a view, the whole array a view of all of it, through which a write is seen
        // by the array as JavaScript sees it (#2757).
        if (first.IsView != second.IsView && !first.IsPlain && !second.IsPlain && first.Element!.Ir is { IsNumeric: true } viewed && viewed == second.Element!.Ir)
          return (first.IsView ? first : second) with { MayBeNull = first.MayBeNull || second.MayBeNull, MayBeUndefined = first.MayBeUndefined || second.MayBeUndefined };

        if (first.Ir == second.Ir && first.IsPlain == second.IsPlain)
          return first;

        // An Array and a typed array of one array type of the IR: the Array, which reads and stores of its
        // elements as the typed array does; a store of a value no element holds widens the Array apart (#2344).
        if (first.Ir == second.Ir && !first.IsView && !second.IsView)
          return (first.IsPlain ? first : second) with { IsMixed = true };

        // An Array and a typed array of other elements: the list of the elements of both, as a list and a typed array (#2688).
        return first.IsPlain != second.IsPlain ? Listed(first, second) : Conflict(first, second);
      case JsKind.Record:
        // Two shapes are one record with the keys of both, each value of one kind: the keys of the first, then those only the
        // second has; a key one of them lacks reads undefined on its values (#2385).
        var (a, b) = (first.Shape!, second.Shape!);
        var keys = a.Keys.Concat(b.Keys.Where(key => !a.Keys.Contains(key))).ToList();
        var joined = keys.Select(key => (a.TypeOf(key), b.TypeOf(key)) switch {
          (JsType both, JsType other) => Join(both, other),
          (JsType only, null) => Join(only, UndefinedValue),
          (null, JsType only) => Join(only, UndefinedValue),
          _ => Unknown
        }).ToList();
        var partial = a.IsPartial || b.IsPartial || !a.Keys.SequenceEqual(b.Keys);
        if (joined.Exists(type => type.Kind == JsKind.Conflict))
          return Conflict(first, second);

        if (!partial)
          return Record(new RecordShape(a.Registry, keys, joined) { Origin = a.Origin ?? b.Origin });

        // A partial shape keeps the shapes it joins, those of the same keys joined into one (#2406).
        var parts = new List<RecordShape>();
        foreach (var part in a.Parts.Concat(b.Parts))
          if (parts.FindIndex(known => known.Keys.SequenceEqual(part.Keys)) is var index and >= 0)
            parts[index] = Join(Record(parts[index]), Record(part)).Shape!;
          else
            parts.Add(part);

        return Record(new RecordShape(a.Registry, keys, joined, true, parts));
      case JsKind.Map:
        return MapOf(Join(first.Key!, second.Key!), Join(first.Element!, second.Element!));
      case JsKind.Set:
        return SetOf(Join(first.Element!, second.Element!));
      case JsKind.Sequence:
        return SequenceOf(Join(first.Element!, second.Element!));
      case JsKind.Function:
        // A value that reaches both places is a member of either shape: they are one.
        return Function(FunctionShape.Merge(first.Callable!, second.Callable!));
      case JsKind.Object:
        // Objects of several classes are objects of the nearest class of the file they all derive from.
        return first.Class!.Lineage.FirstOrDefault(second.Class!.Lineage.Contains) is { } common ? Object(common) : Conflict(first, second);
      default:
        return first;
    }
  }

  /// <summary>
  /// A type that absent values reach as well. A number that <c>undefined</c> reaches is a double:
  /// <c>ToNumber(undefined)</c> is a NaN, which no integer holds. A conflict stays one.
  /// </summary>
  private static JsType Absent(JsType present, bool isNull, bool isUndefined) {
    if (present.Kind is JsKind.Conflict or JsKind.Unknown && present.Kind != JsKind.Null)
      return present.Kind == JsKind.Unknown ? new(JsKind.Null) { MayBeNull = isNull, MayBeUndefined = isUndefined } : present;

    // A string both reach is a reference with one null, which cannot say which it holds: a variant (ADR 0300, #2029).
    if (isNull && isUndefined && present.Kind == JsKind.String)
      return new(JsKind.Conflict) { Kinds = ("string", "null and undefined"), IsDynamic = true };

    var widened = isUndefined && present.Kind == JsKind.Number && present.Float == 0 ? F64 : present;
    return widened with { MayBeNull = isNull, MayBeUndefined = isUndefined };
  }

  /// <summary>
  /// A record where objects of a class are kept (#1388): the literals of its shape are objects of the
  /// class synthesized for it, and the place holds objects of the nearest class both derive from.
  /// </summary>
  private static JsType Meet(JsType record, JsType instance)
    => record.Shape!.Registry.Classes.Meet(record.Shape, instance.Class!) is { } made && made.Lineage.FirstOrDefault(instance.Class!.Lineage.Contains) is { } common
      ? Object(common)
      : Conflict(instance, record);

  /// <summary>
  /// The list of the elements of both an Array and a typed array of numbers (#2688), into which the typed array is copied where nothing else
  /// holds it. A store into the list stores what the typed array's elements hold unchanged, as the typed array would wrap it; a view, which
  /// another holder sees through, is no list.
  /// </summary>
  private static JsType Listed(JsType first, JsType second) {
    var (plain, typed) = first.IsPlain ? (first, second) : (second, first);
    return plain.IsPlain && typed is { IsPlain: false, IsView: false, Element.Kind: JsKind.Number, Ir.Element: { } wraps } && IsListed(wraps)
      && plain.Element!.Kind == JsKind.Number && Narrower(plain.Wrapped, wraps, out var narrower)
      ? ListOf(Join(plain.Element, typed.Element)) with { IsMixed = true, Wrapped = narrower }
      : Conflict(first, second);
  }

  /// <summary>Whether a list may hold the elements of a typed array beside others (#2688): integers of up to 32 bits and doubles, not floats, which round a double.</summary>
  private static bool IsListed(IrType wraps) => !wraps.IsLong && (wraps.IsInteger || wraps == IrType.F64);

  /// <summary>
  /// The narrower of the element types of the typed arrays two places may be (#2688), which holds every value the wider one holds
  /// unchanged; false where neither holds the other's values, as a store would then have to fit both.
  /// </summary>
  private static bool Narrower(IrType? first, IrType? second, out IrType? narrower) {
    // A Float64Array holds every number of a narrower typed array as it is.
    narrower = first is null || second is null || first == second ? first ?? second
      : first == IrType.F64 ? second : second == IrType.F64 ? first
      : IrOperators.Contains(first, second) ? second : IrOperators.Contains(second, first) ? first : null;
    return narrower is not null || first is null && second is null;
  }

  /// <summary>Two types of which one holds BigInts and Numbers: the join of each part, or a conflict where a value of another kind comes in.</summary>
  private static JsType BigOrNumberJoin(JsType first, JsType second) {
    JsType? Part(JsType type, JsKind kind) => type.Parts is { } parts ? (kind == JsKind.BigInt ? parts.Big : parts.Number) : type.Kind == kind && !type.IsAbsent ? type : null;
    bool Fits(JsType type) => type.IsBigOrNumber || (type.Kind is JsKind.BigInt or JsKind.Number && !type.IsAbsent);
    if (!Fits(first) || !Fits(second))
      return Conflict(first, second);

    JsType Joined(JsKind kind) => Part(first, kind) is { } one && Part(second, kind) is { } other ? Join(one, other) : (Part(first, kind) ?? Part(second, kind))!;

    return BigOrNumber(Joined(JsKind.BigInt), Joined(JsKind.Number));
  }

  private static JsType Conflict(JsType first, JsType second) {
    var dynamic = first.IsHeld && second.IsHeld;
    return new(JsKind.Conflict) { Kinds = (first.Describe(), second.Describe()), IsDynamic = dynamic, MayBeBig = dynamic && (first.MayHoldBig || second.MayHoldBig) };
  }

  /// <summary>A variant that a value of another type joins: one that may hold a BigInt where the value may be one (#4184).</summary>
  private static JsType Holding(JsType variant, JsType joined)
    => variant.IsDynamic && !variant.MayBeBig && joined.MayHoldBig ? variant with { MayBeBig = true } : variant;

  /// <summary>The range that holds both ranges: of literals as it is, otherwise widened to the smallest type that holds it; nothing when no type does.</summary>
  private static JsType? Hull(JsType first, JsType second, IrType[] types) {
    var low = Int128.Min(first.Low, second.Low);
    var high = Int128.Max(first.High, second.High);
    var holder = types.FirstOrDefault(type => low >= IrOperators.Minimum(type) && high <= IrOperators.Maximum(type));
    if (holder is null)
      return null;

    return first.IsLiteral && second.IsLiteral ? new(first.Kind) { Low = low, High = high, IsLiteral = true } : Of(holder);
  }

}
