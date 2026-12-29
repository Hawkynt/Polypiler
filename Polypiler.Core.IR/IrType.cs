using System;
using System.Linq;
using Polypiler.Core.IR.Strings;

namespace Polypiler.Core.IR;

/// <summary>The shapes a value of the prototype IR can have.</summary>
public enum IrTypeKind {

  /// <summary>No value; only the return type of a function.</summary>
  Void,

  /// <summary>A truth value.</summary>
  Bool,

  /// <summary>A signed 8-bit integer. It is storage only: arithmetic happens on 32-bit values.</summary>
  I8,

  /// <summary>An unsigned 8-bit integer. It is storage only: arithmetic happens on 32-bit values.</summary>
  U8,

  /// <summary>A signed 16-bit integer. It is storage only: arithmetic happens on 32-bit values.</summary>
  I16,

  /// <summary>An unsigned 16-bit integer; also a UTF-16 code unit. It is storage only, like the other narrow types.</summary>
  U16,

  /// <summary>A signed 32-bit integer in two's complement that wraps around.</summary>
  I32,

  /// <summary>An unsigned 32-bit integer that wraps around.</summary>
  U32,

  /// <summary>A signed 64-bit integer in two's complement that wraps around.</summary>
  I64,

  /// <summary>An unsigned 64-bit integer that wraps around.</summary>
  U64,

  /// <summary>An IEEE 754 binary32 number; every operation rounds its result to binary32.</summary>
  F32,

  /// <summary>An IEEE 754 binary64 number.</summary>
  F64,

  /// <summary>A one-dimensional, zero-based array of numbers or of structs with a fixed length.</summary>
  Array,

  /// <summary>A record of named fields that is copied by value: an <see cref="IrStructType"/>.</summary>
  Struct,

  /// <summary>
  /// A writable view of a run of elements of numbers: an array, the first element and a length. It lives on
  /// the stack only: it is a local, a parameter or a result, never stored in an array, a field or a constant.
  /// </summary>
  Span,

  /// <summary>A view like <see cref="Span"/> whose elements are only read.</summary>
  ReadOnlySpan,

  /// <summary>An immutable sequence of UTF-16 code units, compared and searched by code unit; a reference that may be null (#1370).</summary>
  String,

  /// <summary>
  /// A reference to an object of a class, an <see cref="IrClassType"/>, or of a class that implements an
  /// <see cref="IrInterfaceType"/>, or <c>null</c>: the object has an identity, and every copy of the
  /// reference names the same object.
  /// </summary>
  Object,

  /// <summary>
  /// An optional value <c>T?</c>: a value of its <see cref="IrType.Underlying"/> type, or none. Lifted
  /// operations are no part of the type: the IR spells them out with <see cref="IrIsNone"/>,
  /// <see cref="IrUnwrap"/> and <see cref="IrSome"/>.
  /// </summary>
  Optional,

  /// <summary>
  /// A growable list of elements with an identity: <c>List&lt;T&gt;</c> of C#, an <c>Array</c> of
  /// JavaScript that changes its length. What its operations mean is stated at <see cref="IrCollectionOp"/>.
  /// </summary>
  List,

  /// <summary>
  /// A map from keys to values with an identity and an order of enumeration (<see cref="IrType.Order"/>):
  /// <c>Dictionary&lt;TKey, TValue&gt;</c> of C#, <c>Map</c> of JavaScript.
  /// </summary>
  Map,

  /// <summary>A set of keys with an identity and an order of enumeration: <c>HashSet&lt;T&gt;</c> of C#, <c>Set</c> of JavaScript.</summary>
  Set,

  /// <summary>
  /// A function value: a closure over variables, a function of the module or a method bound to its
  /// receiver, of an <see cref="IrFunctionType"/>; or <c>null</c>. It is a reference: every copy names
  /// the same function and the same captured variables.
  /// </summary>
  Function,

  /// <summary>
  /// A writable view of a run of elements of numbers, like <see cref="Span"/>, that may be stored: in a field
  /// of a class, as well as in a local, a parameter or a result. Its elements are reached through the
  /// <see cref="Span"/> it gives (#1325).
  /// </summary>
  Memory,

  /// <summary>A view like <see cref="Memory"/> whose elements are only read.</summary>
  ReadOnlyMemory,

  /// <summary>
  /// A lazy sequence of values of its <see cref="IrType.Element"/> type, which an iterator function
  /// produces on demand: <see cref="IrType.Restartable"/> says whether every enumeration starts anew
  /// (C#'s <c>IEnumerable&lt;T&gt;</c> of an iterator method) or all of them share one cursor (a
  /// JavaScript generator object). A sequence is a reference that is never <c>null</c>.
  /// </summary>
  Sequence,

  /// A bounded pointer of unsafe code (#1331): a region of memory - an array, a view, a <c>stackalloc</c>
  /// or a local - and a byte offset in it, through which values of its <see cref="IrType.Element"/> type, a
  /// number or <c>void</c>, are read and written. It lives on the stack only, like a span, and is never a
  /// result. <c>docs/reference/pointers.md</c> states what its operations mean.
  /// </summary>
  Pointer,

  /// <summary>
  /// The result of an async function, <c>async&lt;T&gt;</c> (#1330): C#'s <c>Task&lt;T&gt;</c> and
  /// JavaScript's <c>Promise</c> of a value of its <see cref="IrType.Element"/> type, or of none for
  /// <c>async&lt;void&gt;</c>. It is no value of its own: it is awaited where it is created, or handed
  /// directly to <see cref="IrAsyncOp.WhenAll"/>. <c>docs/reference/async.md</c> states why.
  /// </summary>
  Async,

  /// <summary>
  /// An exact integer of any magnitude, as Python's <c>int</c> is: its arithmetic never wraps and never
  /// overflows. What its operations mean is stated at <see cref="IrBigInts"/>.
  /// </summary>
  BigInt,

  /// <summary>
  /// A dynamically typed value: a tag (<see cref="IrVariantTag"/>) and a payload of the tag's type, as
  /// Visual Basic's <c>Variant</c> and COM's <c>VARIANT</c> are. What its operations mean is stated at
  /// <see cref="IrVariants"/>.
  /// </summary>
  Variant,

  /// <summary>
  /// A closed tagged union of two to four member types (<see cref="IrUnionType"/>): a value is one
  /// member, with the member's index as its tag. What its operations mean is stated at <see cref="IrUnions"/>.
  /// </summary>
  Union,

  /// <summary>
  /// An immutable string of code units of an encoding, <c>string&lt;enc&gt;</c> (#379): its
  /// <see cref="IrType.Encoding"/> says what the units are and <see cref="IrType.Validated"/> whether the
  /// units are known to be well formed. It is a value, never <c>null</c>; every index and length of it
  /// names its unit. <c>docs/reference/encoded-strings.md</c> states what its operations mean.
  /// </summary>
  EncodedString,

  /// <summary>
  /// A cursor (#1870), <c>cursor&lt;T&gt;</c>: a reference to one position in a lazy sequence of
  /// values of its <see cref="IrType.Element"/> type, which stays where the last step left it and which
  /// no loop closes (<see cref="IrCursorOp"/>). C#'s <c>IEnumerator&lt;T&gt;</c>, an iterator object of
  /// ECMA-262. A cursor is a reference that is never <c>null</c>.
  /// </summary>
  Cursor,

  /// <summary>
  /// A stream (#378), <c>stream&lt;T, caps&gt;</c>: a sequential source or sink of values of its
  /// <see cref="IrType.Element"/> type whose <see cref="IrType.Capabilities"/> say what may be done with
  /// it - read, write, seek and know its length. C#'s <c>Stream</c>, Rust's <c>Read</c> and
  /// <c>Write</c>. A stream is a reference that is never <c>null</c>; <c>docs/reference/streams.md</c>
  /// states what its operations (<see cref="IrStreams"/>) mean.
  /// </summary>
  Stream
}

/// <summary>
/// A type a program observes that shares its representation with another (ADR 0011): a tag on an
/// <see cref="IrType"/>, whose <see cref="IrType.Representation"/> says how its values are stored and
/// computed.
/// </summary>
public enum IrLogicalType {

  /// <summary>Visual Basic's <c>Currency</c>: an <c>i64</c> of ten-thousandths.</summary>
  Currency,

  /// <summary>Visual Basic's <c>Date</c>: an <c>f64</c> of days since 1899-12-30.</summary>
  Date,

  /// <summary>C#'s <c>char</c>: a <c>u16</c>, a UTF-16 code unit.</summary>
  Char,

  /// <summary>
  /// Packed binary-coded decimal, <c>bcd8</c> (#375): a <c>u8</c> of two decimal digits, one per nibble, so
  /// that a byte with a nibble above 9 is no value of it.
  /// </summary>
  Bcd

}

/// <summary>
/// A type of the prototype IR. Two types are equal when kind, element type and logical tag are, and
/// for a declared type when the declaration is the same one: declared types are nominal.
/// </summary>
public sealed record IrType {

  private IrType(IrTypeKind kind, IrType? element) : this(kind, element, null) { }

  private IrType(IrTypeKind kind, IrType? element, IrTypeDeclaration? declaration) {
    this.Kind = kind;
    this.Element = element;
    this.Declaration = declaration;
  }

  private IrType(IrType underlying, IrTypeKind kind) : this(kind, null, null) => this.Underlying = underlying;

  private IrType(IrTypeKind kind, IrType? key, IrType element, MapOrder order) : this(kind, element, null) {
    this.Key = key;
    this.Order = order;
  }

  /// <summary>The shape of the type.</summary>
  public IrTypeKind Kind { get; }

  /// <summary>The element type of an array, otherwise <see langword="null"/>.</summary>
  public IrType? Element { get; }

  /// <summary>The declaration of a declared type, such as a struct; otherwise <see langword="null"/>.</summary>
  public IrTypeDeclaration? Declaration { get; }

  /// <summary>
  /// The type a program observes when it is not the representation itself, for example
  /// <see cref="IrLogicalType.Currency"/> on an <c>i64</c>; otherwise <see langword="null"/>. It is part
  /// of the identity of the type: a tagged type is not equal to its <see cref="Representation"/>.
  /// </summary>
  public IrLogicalType? Logical { get; init; }

  /// <summary>
  /// Whether every load and store through a pointer or view of this type is a volatile access (#146): it
  /// happens exactly as written, once each, in order, at its width. A qualifier of the type, as C's
  /// <c>volatile int*</c>, and part of its identity; only pointers and views carry it.
  /// </summary>
  public bool IsVolatile { get; private init; }

  /// <summary>The type without its <see cref="Logical"/> tag and its <see cref="IsVolatile"/> qualifier: how its values are stored and computed.</summary>
  public IrType Representation => this.Logical is null && !this.IsVolatile ? this : this with { Logical = null, IsVolatile = false };

  /// <summary>The type without its <see cref="IsVolatile"/> qualifier.</summary>
  public IrType Unqualified => this.IsVolatile ? this with { IsVolatile = false } : this;

  /// <summary>The pointer or view type whose accesses are volatile (#146).</summary>
  /// <returns>The qualified type.</returns>
  /// <exception cref="ArgumentException">The type is no pointer and no view.</exception>
  public IrType Volatile() => this.IsPointer || this.IsView
    ? this with { IsVolatile = true }
    : throw new ArgumentException($"Only a pointer or a view is volatile, not {this}.");

  /// <summary>The type with this representation that a program observes as <paramref name="logical"/>.</summary>
  /// <param name="logical">The logical type.</param>
  /// <returns>The tagged type.</returns>
  public IrType As(IrLogicalType logical) => this.Logical == logical ? this : this with { Logical = logical };

  /// <summary>No value.</summary>
  public static IrType Void { get; } = new(IrTypeKind.Void, null);

  /// <summary>A truth value.</summary>
  public static IrType Bool { get; } = new(IrTypeKind.Bool, null);

  /// <summary>A signed 8-bit integer.</summary>
  public static IrType I8 { get; } = new(IrTypeKind.I8, null);

  /// <summary>An unsigned 8-bit integer.</summary>
  public static IrType U8 { get; } = new(IrTypeKind.U8, null);

  /// <summary>A signed 16-bit integer.</summary>
  public static IrType I16 { get; } = new(IrTypeKind.I16, null);

  /// <summary>An unsigned 16-bit integer.</summary>
  public static IrType U16 { get; } = new(IrTypeKind.U16, null);

  /// <summary>A signed 32-bit integer.</summary>
  public static IrType I32 { get; } = new(IrTypeKind.I32, null);

  /// <summary>An unsigned 32-bit integer.</summary>
  public static IrType U32 { get; } = new(IrTypeKind.U32, null);

  /// <summary>A signed 64-bit integer.</summary>
  public static IrType I64 { get; } = new(IrTypeKind.I64, null);

  /// <summary>An unsigned 64-bit integer.</summary>
  public static IrType U64 { get; } = new(IrTypeKind.U64, null);

  /// <summary>An IEEE 754 binary32 number.</summary>
  public static IrType F32 { get; } = new(IrTypeKind.F32, null);

  /// <summary>An IEEE 754 binary64 number.</summary>
  public static IrType F64 { get; } = new(IrTypeKind.F64, null);

  /// <summary>An exact integer of any magnitude, written <c>bigint</c> (<see cref="IrBigInts"/>).</summary>
  public static IrType BigInt { get; } = new(IrTypeKind.BigInt, null);

  /// <summary>Whether the type is the arbitrary-precision integer.</summary>
  public bool IsBigInt => this.Kind == IrTypeKind.BigInt;

  /// <summary>The dynamic type, written <c>variant</c> (<see cref="IrVariants"/>).</summary>
  public static IrType Variant { get; } = new(IrTypeKind.Variant, null);

  /// <summary>Whether the type is the dynamic type.</summary>
  public bool IsVariant => this.Kind == IrTypeKind.Variant;

  /// <summary>An immutable sequence of UTF-16 code units, written <c>str</c>: a reference, which may be <c>null</c> (#1370).</summary>
  public static IrType String { get; } = new(IrTypeKind.String, null);

  /// <summary>An immutable string of code units of an encoding (<see cref="IrTypeKind.EncodedString"/>): <c>string&lt;utf8&gt;</c>, or <c>string&lt;utf16le&gt;[unvalidated]</c> when its units need not be well formed.</summary>
  /// <param name="encoding">The encoding.</param>
  /// <param name="validated">Whether every value of the type is well formed in the encoding.</param>
  /// <returns>The type.</returns>
  public static IrType EncodedString(TextEncoding encoding, bool validated) => new(IrTypeKind.EncodedString, null) { Encoding = encoding, Validated = validated };

  /// <summary>The encoding of an <see cref="IrTypeKind.EncodedString"/>, otherwise <see langword="null"/>.</summary>
  public TextEncoding? Encoding { get; private init; }

  /// <summary>Whether every value of an <see cref="IrTypeKind.EncodedString"/> is well formed; <see langword="false"/> of every other type.</summary>
  public bool Validated { get; private init; }

  /// <summary>Whether the type is a string of an encoding (<see cref="IrTypeKind.EncodedString"/>), not the UTF-16 <see cref="String"/>.</summary>
  public bool IsEncodedString => this.Kind == IrTypeKind.EncodedString;

  /// <summary>The array type with the given element type.</summary>
  /// <param name="element">The type of every element.</param>
  /// <returns>The array type.</returns>
  public static IrType Array(IrType element) => new(IrTypeKind.Array, element);

  /// <summary>The type of a writable view of elements of a number type.</summary>
  /// <param name="element">The type of every element.</param>
  /// <returns>The view type.</returns>
  public static IrType Span(IrType element) => new(IrTypeKind.Span, element);

  /// <summary>The type of a read-only view of elements of a number type.</summary>
  /// <param name="element">The type of every element.</param>
  /// <returns>The view type.</returns>
  public static IrType ReadOnlySpan(IrType element) => new(IrTypeKind.ReadOnlySpan, element);

  /// <summary>The type of a writable view of elements of a number type that may be stored in a field.</summary>
  /// <param name="element">The type of every element.</param>
  /// <returns>The memory type.</returns>
  public static IrType Memory(IrType element) => new(IrTypeKind.Memory, element);

  /// <summary>The type of a read-only view of elements of a number type that may be stored in a field.</summary>
  /// <param name="element">The type of every element.</param>
  /// <returns>The memory type.</returns>
  public static IrType ReadOnlyMemory(IrType element) => new(IrTypeKind.ReadOnlyMemory, element);

  /// <summary>The type of a bounded pointer to values of a number type or to <c>void</c>, written <c>T*</c>.</summary>
  /// <param name="element">The type pointed to: a number or <see cref="Void"/>.</param>
  /// <returns>The pointer type.</returns>
  public static IrType Pointer(IrType element) => new(IrTypeKind.Pointer, element);

  /// <summary>Whether the type is a pointer.</summary>
  public bool IsPointer => this.Kind == IrTypeKind.Pointer;

  /// <summary>The result of an async function (<see cref="IrTypeKind.Async"/>): a value of a type, or none for <see cref="Void"/>.</summary>
  /// <param name="result">The type of the value the function returns, or <see cref="Void"/>.</param>
  /// <param name="valueTask">Whether the source declared it as C#'s <c>ValueTask&lt;T&gt;</c>, which a profile that has it writes again.</param>
  /// <returns>The async type.</returns>
  public static IrType Async(IrType result, bool valueTask = false) => new(IrTypeKind.Async, result) { IsValueTask = valueTask };

  /// <summary>Whether the type is the result of an async function.</summary>
  public bool IsAsync => this.Kind == IrTypeKind.Async;

  /// <summary>Whether an async type was declared as C#'s <c>ValueTask&lt;T&gt;</c>; <see langword="false"/> for every other type.</summary>
  public bool IsValueTask { get; private init; }

  /// <summary>Whether the type is a memory, a view that may be stored, writable or read-only.</summary>
  public bool IsMemory => this.Kind is IrTypeKind.Memory or IrTypeKind.ReadOnlyMemory;

  /// <summary>A lazy sequence of values of a type (<see cref="IrTypeKind.Sequence"/>).</summary>
  /// <param name="element">The type of the values.</param>
  /// <param name="restartable">Whether every enumeration runs the producer anew from the values of its call; otherwise every enumeration continues one cursor.</param>
  /// <returns>The sequence type.</returns>
  public static IrType Sequence(IrType element, bool restartable) => new(IrTypeKind.Sequence, element) { Restartable = restartable };

  /// <summary>Whether a sequence starts anew for every enumeration; <see langword="false"/> for a single-pass sequence and for every other type.</summary>
  public bool Restartable { get; private init; }

  /// <summary>A cursor in a sequence of values of a type (<see cref="IrTypeKind.Cursor"/>).</summary>
  /// <param name="element">The type of the values.</param>
  /// <returns>The cursor type.</returns>
  public static IrType Cursor(IrType element) => new(IrTypeKind.Cursor, element);

  /// <summary>Whether the type is a cursor (<see cref="IrTypeKind.Cursor"/>).</summary>
  public bool IsCursor => this.Kind == IrTypeKind.Cursor;

  /// <summary>A stream of values of a type that can do what its capabilities say (<see cref="IrTypeKind.Stream"/>, #378).</summary>
  /// <param name="element">The type of the values, a number type.</param>
  /// <param name="capabilities">What the stream may be used for.</param>
  /// <returns>The stream type.</returns>
  public static IrType Stream(IrType element, IrStreamCapabilities capabilities) => new(IrTypeKind.Stream, element) { Capabilities = capabilities };

  /// <summary>What a stream type may be used for; <see cref="IrStreamCapabilities.None"/> for every other type.</summary>
  public IrStreamCapabilities Capabilities { get; private init; }

  /// <summary>Whether the type is a stream (<see cref="IrTypeKind.Stream"/>).</summary>
  public bool IsStream => this.Kind == IrTypeKind.Stream;

  /// <summary>Whether the type is a lazy sequence (<see cref="IrTypeKind.Sequence"/>), not an array or a view.</summary>
  public bool IsLazySequence => this.Kind == IrTypeKind.Sequence;

  /// <summary>Whether the type is a view of elements, writable or read-only.</summary>
  public bool IsView => this.Kind is IrTypeKind.Span or IrTypeKind.ReadOnlySpan;

  /// <summary>Whether the elements of a value of the type can be written: an array or a writable view.</summary>
  public bool IsWritableSequence => this.Kind is IrTypeKind.Array or IrTypeKind.Span;

  /// <summary>Whether the type is an array or a view, whose elements are read by index.</summary>
  public bool IsSequence => this.IsArray || this.IsView;

  /// <summary>The type of the values of a struct.</summary>
  /// <param name="declaration">The struct.</param>
  /// <returns>The struct type.</returns>
  public static IrType Struct(IrStructType declaration) => new(IrTypeKind.Struct, null, declaration);

  /// <summary>The struct of a struct type, otherwise <see langword="null"/>.</summary>
  public IrStructType? StructType => this.Declaration as IrStructType;

  /// <summary>The type of the references to objects of a class.</summary>
  /// <param name="declaration">The class.</param>
  /// <returns>The reference type.</returns>
  public static IrType Object(IrClassType declaration) => new(IrTypeKind.Object, null, declaration);

  /// <summary>The class of a reference type, otherwise <see langword="null"/>.</summary>
  public IrClassType? ClassType => this.Declaration as IrClassType;

  /// <summary>The type of the references to objects of the classes that implement an interface.</summary>
  /// <param name="declaration">The interface.</param>
  /// <returns>The reference type.</returns>
  public static IrType Object(IrInterfaceType declaration) => new(IrTypeKind.Object, null, declaration);

  /// <summary>The interface of a reference type, otherwise <see langword="null"/>.</summary>
  public IrInterfaceType? InterfaceType => this.Declaration as IrInterfaceType;

  /// <summary>
  /// Whether a value of this type is a value of another without a conversion: the same type, or a
  /// reference to a class that converts to its base class or an interface it implements (an upcast,
  /// which has no effect).
  /// </summary>
  /// <param name="target">The type the value goes to.</param>
  /// <returns><see langword="true"/> when the value can stand where the target type is expected.</returns>
  public bool IsAssignableTo(IrType? target) {
    // A pointer or view gains the volatile qualifier where it is assigned, as in C; it never loses it (#146).
    if (this == target || target is { IsVolatile: true } && this == target.Unqualified)
      return true;

    if (!this.IsObject || target is not { IsObject: true })
      return false;

    if (this.ClassType is { } type)
      return target.ClassType is { } ancestor ? type.DerivesFrom(ancestor) : type.AllInterfaces.Contains(target.InterfaceType!);

    return target.InterfaceType is { } other && this.InterfaceType!.Closure.Contains(other);
  }

  /// <summary>Whether the type is a reference to an object of a class, which may be <c>null</c>.</summary>
  public bool IsObject => this.Kind == IrTypeKind.Object;

  /// <summary>The type of the value an optional type holds when it holds one, otherwise <see langword="null"/>.</summary>
  public IrType? Underlying { get; }

  /// <summary>
  /// The optional type over a type: a scalar - a truth value or a number - or a struct
  /// (<see cref="IsOptionalValue"/>), or a reference of any kind (<see cref="IsOptionalReference"/>,
  /// #1756), whose none is the target's absent reference and whose value is the reference itself.
  /// </summary>
  /// <param name="underlying">The type of the value it holds when it holds one.</param>
  /// <returns>The optional type <c>T?</c>.</returns>
  public static IrType Optional(IrType underlying) => new(underlying, IrTypeKind.Optional) { Missing = IrMissing.Null };

  /// <summary>
  /// The optional type over a type that holds one of a set of missing values when it holds no value
  /// (#2029): <c>null</c> and <c>undefined</c> of JavaScript, <c>Empty</c> and <c>Null</c> of Visual
  /// Basic. Of <see cref="IrMissing.Null"/> alone it is <see cref="Optional(IrType)"/>.
  /// </summary>
  /// <param name="underlying">The type of the value it holds when it holds one.</param>
  /// <param name="missing">The missing values, at least one.</param>
  /// <returns>The optional type.</returns>
  public static IrType Optional(IrType underlying, IrMissing missing)
    => missing != IrMissing.None && IrMissings.IsDefined(missing)
      ? new(underlying, IrTypeKind.Optional) { Missing = missing }
      : throw new System.ArgumentOutOfRangeException(nameof(missing), missing, "An optional type holds at least one missing value, and only those that exist.");

  /// <summary>The missing values an optional type may hold (#2029); <see cref="IrMissing.None"/> for any other type. Part of the identity of the type.</summary>
  public IrMissing Missing { get; private init; }

  /// <summary>Whether the type is an optional value <c>T?</c>.</summary>
  public bool IsOptional => this.Kind == IrTypeKind.Optional;

  /// <summary>
  /// Whether a type may be the underlying type of an optional one: a truth value, a number, an arbitrary-precision
  /// integer (#2850), a struct, or a memory, the view a variable or a field keeps (#2848, ADR 0305).
  /// A span is no optional value: it may be of the stack.
  /// </summary>
  public bool IsOptionalValue => this == Bool || this.IsNumeric || this.IsStruct || this.IsBigInt || this.IsMemory;

  /// <summary>
  /// Whether a type is a reference an optional may hold (#1756): a map, a list, an array, an object, a
  /// string or a function value. Some of it never copies the reference, so aliasing is kept.
  /// </summary>
  public bool IsOptionalReference => this.Kind == IrTypeKind.Map || this.IsList || this.IsArray || this.IsObject || this.IsString || this.IsFunction;

  /// <summary>Whether a type may be the underlying type of an optional one: a value (<see cref="IsOptionalValue"/>) or a reference (<see cref="IsOptionalReference"/>).</summary>
  public bool IsOptionalUnderlying => this.IsOptionalValue || this.IsOptionalReference;

  /// <summary>The list type with the given element type.</summary>
  /// <param name="element">The type of every element.</param>
  /// <returns>The list type.</returns>
  public static IrType List(IrType element) => new(IrTypeKind.List, null, element, MapOrder.Insertion);

  /// <summary>The map type with the given key and value types and order of enumeration.</summary>
  /// <param name="key">The type of the keys.</param>
  /// <param name="value">The type of the values, which <see cref="Element"/> gives.</param>
  /// <param name="order">The order the entries are enumerated in.</param>
  /// <returns>The map type.</returns>
  public static IrType Map(IrType key, IrType value, MapOrder order) => new(IrTypeKind.Map, key, value, order);

  /// <summary>The set type with the given element type and order of enumeration.</summary>
  /// <param name="element">The type of every element.</param>
  /// <param name="order">The order the elements are enumerated in.</param>
  /// <returns>The set type.</returns>
  public static IrType Set(IrType element, MapOrder order) => new(IrTypeKind.Set, null, element, order);

  /// <summary>The type of the keys of a map, otherwise <see langword="null"/>.</summary>
  public IrType? Key { get; }

  /// <summary>The order a map or a set enumerates in; <see cref="MapOrder.Insertion"/> for every other type.</summary>
  public MapOrder Order { get; }

  /// <summary>Whether the type is a list, a map or a set.</summary>
  public bool IsCollection => this.Kind is IrTypeKind.List or IrTypeKind.Map or IrTypeKind.Set;

  /// <summary>Whether the type is a list.</summary>
  public bool IsList => this.Kind == IrTypeKind.List;

  /// <summary>Whether a value of the type is a reference that may be <c>null</c>: an object, an array, a list (#1403), a string (#1370) or a function value.</summary>
  public bool IsNullable => this.IsObject || this.IsArray || this.IsList || this.IsString || this.IsFunction;

  /// <summary>The type of the function values of a signature.</summary>
  /// <param name="signature">The parameters and the result.</param>
  /// <returns>The function type.</returns>
  public static IrType Function(IrFunctionType signature) => new(IrTypeKind.Function, null) { Signature = signature };

  /// <summary>The type of the function values that take parameters of the given types and return a value of another.</summary>
  /// <param name="result">The type of the result, or <see cref="Void"/>.</param>
  /// <param name="parameters">The types of the parameters, in call order.</param>
  /// <returns>The function type.</returns>
  public static IrType Function(IrType result, params IrType[] parameters) => Function(new IrFunctionType(parameters, result));

  /// <summary>The signature of a function type, otherwise <see langword="null"/>.</summary>
  public IrFunctionType? Signature { get; private init; }

  /// <summary>
  /// The closed tagged union of member types, written <c>union&lt;i32, str&gt;</c>: the members in
  /// their canonical order (<see cref="IrUnionType"/>), which the verifier checks (<see cref="IrUnions"/>).
  /// </summary>
  /// <param name="members">The member types, in any order.</param>
  /// <returns>The union type.</returns>
  public static IrType Union(params IrType[] members) => new(IrTypeKind.Union, null) { UnionType = new IrUnionType(members) };

  /// <summary>The members of a union type, otherwise <see langword="null"/>.</summary>
  public IrUnionType? UnionType { get; private init; }

  /// <summary>Whether the type is a closed tagged union.</summary>
  public bool IsUnion => this.Kind == IrTypeKind.Union;

  /// <summary>Whether the type is a function type, whose values may be <c>null</c>.</summary>
  public bool IsFunction => this.Kind == IrTypeKind.Function;

  /// <summary>
  /// The type of the values of an enum: of the kind of its underlying integer type, whose width, sign
  /// and arithmetic it has, and with the enum as its declaration, which makes it a type of its own.
  /// </summary>
  /// <param name="declaration">The enum.</param>
  /// <returns>The enum type.</returns>
  public static IrType Enum(IrEnumType declaration) => new(declaration.Underlying.Kind, null, declaration);

  /// <summary>The enum of an enum type, otherwise <see langword="null"/>.</summary>
  public IrEnumType? EnumType => this.Declaration as IrEnumType;

  /// <summary>Whether the type is an enum, an integer type with names.</summary>
  public bool IsEnum => this.Declaration is IrEnumType;

  /// <summary>The integer type of the values of an enum type, the <see cref="Representation"/> of a logical type; any other type itself.</summary>
  public IrType Integral => this.Declaration is IrEnumType declared ? declared.Underlying : this.Representation;

  /// <summary>Whether the type is the string type <c>str</c>.</summary>
  public bool IsString => this.Kind == IrTypeKind.String;

  /// <summary>Whether the type is a struct, which is copied by value.</summary>
  public bool IsStruct => this.Kind == IrTypeKind.Struct;

  /// <summary>Whether values of the type are integers of any width.</summary>
  public bool IsInteger => this.Kind is >= IrTypeKind.I8 and <= IrTypeKind.U64;

  /// <summary>Whether the type is one of the two 32-bit integer types.</summary>
  public bool IsWord => this.Kind is IrTypeKind.I32 or IrTypeKind.U32;

  /// <summary>Whether the type is one of the two 64-bit integer types.</summary>
  public bool IsLong => this.Kind is IrTypeKind.I64 or IrTypeKind.U64;

  /// <summary>Whether integer arithmetic is defined on the type: it is an integer of 32 or 64 bits.</summary>
  public bool IsWideInteger => this.IsWord || this.IsLong;

  /// <summary>Whether the type is an integer that has negative values.</summary>
  public bool IsSigned => this.Kind is IrTypeKind.I8 or IrTypeKind.I16 or IrTypeKind.I32 or IrTypeKind.I64;

  /// <summary>The width of an integer type in bits; 0 for every other type.</summary>
  public int Bits => this.Kind switch {
    IrTypeKind.I8 or IrTypeKind.U8 => 8,
    IrTypeKind.I16 or IrTypeKind.U16 => 16,
    IrTypeKind.I32 or IrTypeKind.U32 => 32,
    IrTypeKind.I64 or IrTypeKind.U64 => 64,
    _ => 0
  };

  /// <summary>The number of bytes a value of a number type takes in memory: 1, 2, 4 or 8; 0 for every other type.</summary>
  public int Size => this.Kind switch {
    IrTypeKind.F32 => 4,
    IrTypeKind.F64 => 8,
    _ => this.Bits / 8
  };

  /// <summary>Whether values of the type are floating-point numbers.</summary>
  public bool IsFloat => this.Kind is IrTypeKind.F32 or IrTypeKind.F64;

  /// <summary>Whether values of the type are numbers.</summary>
  public bool IsNumeric => this.IsInteger || this.IsFloat;

  /// <summary>Whether arithmetic is defined on the type; the narrow integers are widened first.</summary>
  public bool IsArithmetic => this.IsWideInteger || this.IsFloat;

  /// <summary>Whether the type is an array.</summary>
  public bool IsArray => this.Kind == IrTypeKind.Array;

  /// <summary>
  /// Whether the type can be the type of a local: not void, an array only of numbers, of structs, of
  /// strings, of arbitrary-precision integers, of the dynamic type, of a union (#3015) or of references - objects, arrays,
  /// lists and references that may be null (#2568) -, a view, a memory or a stream only of numbers, a pointer only to a number or to <c>void</c>,
  /// and a union, whose members the verifier checks with reasons of their own (<see cref="IrUnions.Problems"/>).
  /// </summary>
  public bool IsStorable => this.IsOptional ? this.Underlying!.IsOptionalValue || this.Underlying.IsOptionalReference && this.Underlying.IsStorable
    : this.IsPointer ? this.Element!.IsNumeric || this.Element == Void
    : this.IsCollection ? IrCollections.IsElement(this)
    : this.IsLazySequence || this.IsCursor ? IrSequences.IsElement(this.Element!)
    : this.IsStream ? this.Element!.IsNumeric
    : this.IsAsync ? false
    : this.IsUnion ? true
    : this.Kind != IrTypeKind.Void && (this.Element is null || this.Element.IsNumeric || (this.IsArray && this.Element == Bool) || (!this.IsView && !this.IsMemory && (this.Element.IsStruct || this.Element.IsBigInt || this.Element.IsString || this.Element.IsFunction || (this.IsArray && (this.Element.IsVariant || this.Element.IsUnion || this.Element.IsObject || (this.Element.IsArray || this.Element.IsCollection) && this.Element.IsStorable || this.Element.IsOptional && this.Element.Underlying!.IsOptionalReference && this.Element.IsStorable)))));

  /// <summary>Whether the type is an array of references - of objects, arrays, lists or references that may be null (#2568) - which a typed array of the target cannot hold.</summary>
  public bool IsReferenceArray => this.IsArray && this.Element is { IsObject: true } or { IsArray: true } or { IsCollection: true } or { IsOptional: true };

  /// <summary>The name of the type as the IR writes it, for example <c>i32</c>, <c>u8[]</c>, <c>str</c>, <c>i32?</c>, <c>f64?{null|undefined}</c>, <c>i64'Currency</c> or the name of a struct.</summary>
  public override string ToString()
    => this.IsVolatile ? $"volatile {this.Unqualified}"
      : this.Logical is { } logical ? $"{this.Representation}'{logical}"
      : this.Underlying is { } underlying ? (this.Missing == IrMissing.Null ? $"{underlying}?" : $"{underlying}?{{{IrMissings.Spell(this.Missing)}}}")
      : this.Declaration is { } declaration ? declaration.Name
      : this.Signature is { } signature ? signature.ToString()
      : this.UnionType is { } union ? union.ToString()
      : this.IsString ? "str"
      : this.Encoding is { } encoding ? $"string<{TextEncodings.Name(encoding)}>{(this.Validated ? "" : "[unvalidated]")}"
      : this.Element is null ? this.Kind.ToString().ToLowerInvariant()
      : this.Kind == IrTypeKind.Span ? $"span<{this.Element}>"
      : this.Kind == IrTypeKind.ReadOnlySpan ? $"readonly span<{this.Element}>"
      : this.Kind == IrTypeKind.List ? $"list<{this.Element}>"
      : this.Kind == IrTypeKind.Map ? $"map<{this.Key}, {this.Element}, {this.Order.ToString().ToLowerInvariant()}>"
      : this.Kind == IrTypeKind.Set ? $"set<{this.Element}, {this.Order.ToString().ToLowerInvariant()}>"
      : this.Kind == IrTypeKind.Memory ? $"memory<{this.Element}>"
      : this.Kind == IrTypeKind.ReadOnlyMemory ? $"readonly memory<{this.Element}>"
      : this.Kind == IrTypeKind.Sequence ? (this.Restartable ? $"seq<{this.Element}>" : $"seq<{this.Element}, single-pass>")
      : this.Kind == IrTypeKind.Cursor ? $"cursor<{this.Element}>"
      : this.Kind == IrTypeKind.Stream ? IrStreams.Spell(this)
      : this.Kind == IrTypeKind.Pointer ? $"{this.Element}*"
      : this.Kind == IrTypeKind.Async ? (this.IsValueTask ? $"async<{this.Element}, value task>" : $"async<{this.Element}>")
      : $"{this.Element}[]";

}
