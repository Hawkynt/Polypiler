using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Python.Model;

/// <summary>The shapes a static type of the import can have.</summary>
internal enum PyKind {

  /// <summary>Not known yet: the inference has not reached a value of the variable.</summary>
  Unknown,

  /// <summary>A <c>bool</c>.</summary>
  Bool,

  /// <summary>An <c>int</c>: exact, of any magnitude.</summary>
  Int,

  /// <summary>A <c>float</c>: an IEEE 754 binary64 number.</summary>
  Float,

  /// <summary><c>None</c>: the result of a function that returns nothing, or the constant itself.</summary>
  None,

  /// <summary>A <c>str</c>: a sequence of code points, held as UTF-16 code units.</summary>
  Str,

  /// <summary>A <c>bytes</c>: an immutable array of integers 0 to 255.</summary>
  Bytes,

  /// <summary>A <c>bytearray</c>: a mutable array of integers 0 to 255 of a fixed length.</summary>
  ByteArray,

  /// <summary>A <c>list</c> whose elements all have one type.</summary>
  List,

  /// <summary>A <c>tuple</c> of a fixed length, each position with its own type.</summary>
  Tuple,

  /// <summary>A reference to an object of a class of the module, or to an exception.</summary>
  Object,

  /// <summary>A member of an <c>Enum</c> or <c>IntEnum</c> of the module.</summary>
  Enum,

  /// <summary>A value of a type, or <c>None</c>.</summary>
  Optional,

  /// <summary>A generator: the values a function with <c>yield</c> produces, once.</summary>
  Iterator,

  /// <summary>A table of the module: a list or tuple of numbers a module-level name holds and nothing changes.</summary>
  Table,

  /// <summary>A <c>dict</c> whose keys all have one type and whose values all have one type, in the order the keys were first inserted.</summary>
  Dict,

  /// <summary>A <c>set</c> whose elements all have one type.</summary>
  Set,

  /// <summary>
  /// A value of several of the types <c>None</c>, <c>bool</c>, <c>int</c>, <c>float</c> and <c>str</c>:
  /// the IR's variant, computed by Python's semantics table and its helpers and typed by the shared
  /// framework where the program proves one type or a few (#1594).
  /// </summary>
  Variant,

  /// <summary>A file object of <c>open()</c> (#1761): its element is <c>str</c> for a text file, <c>bytes</c> for a binary one.</summary>
  File,

  /// <summary>The iterator <c>iter(x)</c> makes (#1870): the IR's cursor, which <c>next</c> steps and no loop closes.</summary>
  Cursor,

  /// <summary>
  /// A <c>range</c> (#1870): iterable anew by every <c>for</c>, and no iterator, so <c>next</c> of one is
  /// CPython's <c>TypeError</c>. Held as its start, stop and step (#780), from which its length, items,
  /// slices and membership are computed. Its element is <c>int</c>.
  /// </summary>
  Range,

  /// <summary>
  /// A function a callback parameter holds (#1911): the types of its parameters, its result, and the
  /// functions of the import that reach it, which a call through it passes its arguments' types to.
  /// </summary>
  Function,

  /// <summary>
  /// The class <c>type(x)</c> gives (#1927), which the import holds only as its text,
  /// <c>&lt;class 'name'&gt;</c>, for the places that read nothing but that text.
  /// </summary>
  Class,

  /// <summary>A <c>time.struct_time</c> (#2069): nine <c>int</c> fields, and what its origin tells of its zone.</summary>
  StructTime,

  /// <summary>
  /// A place that a list and a range reach (#2170): a closed union of the frontend (ADR 0300 level 5),
  /// held as the kind of the sequence it holds - <see cref="SequenceKinds"/> - and the one list it is,
  /// so that a list keeps its identity. Every read dispatches on the kind; nothing writes through it.
  /// </summary>
  SequenceOf,

  /// <summary>
  /// A tuple of any length whose items have one type, <c>tuple[T, ...]</c> (#780): a list of the IR
  /// that nothing writes. It reads as a tuple - its length, an index with the tuple's
  /// <c>IndexError</c>, slices that are tuples again, iteration, <c>in</c> and <c>==</c> - and never
  /// passes for a list.
  /// </summary>
  TupleOf

}

/// <summary>The kinds of sequence a <see cref="PyKind.SequenceOf"/> holds, as its tag field holds them.</summary>
internal static class SequenceKinds {

  /// <summary>A <c>list</c>.</summary>
  public const long List = 0;

  /// <summary>A <c>range</c>, its items the start, stop and step.</summary>
  public const long Range = 2;

}

/// <summary>Where a <c>time.struct_time</c> comes from, which decides what the import knows of its zone (#2069).</summary>
internal enum TimeOrigin {

  /// <summary>Not a <c>struct_time</c>.</summary>
  None,

  /// <summary>Made from a sequence of nine values: <c>tm_gmtoff</c> and <c>tm_zone</c> are <c>None</c>.</summary>
  Sequence,

  /// <summary>Of <c>gmtime</c>: <c>tm_isdst</c> 0, <c>tm_gmtoff</c> 0, <c>tm_zone</c> <c>'GMT'</c>.</summary>
  Utc,

  /// <summary>Of <c>localtime</c>: <c>tm_gmtoff</c> is the offset of the zone; its DST flag and its name the IR does not know (#2077).</summary>
  Local

}

/// <summary>
/// The static type of a Python value as the import knows it. <see cref="Int"/> is Python's unbounded
/// <c>int</c>, carried as the IR's arbitrary-precision integer: every operation gives the exact result.
/// A type compares by its structure.
/// </summary>
internal sealed class PyType : IEquatable<PyType> {

  private PyType(PyKind kind, PyType? element = null, IReadOnlyList<PyType>? items = null, ClassModel? @class = null, PyType? key = null, IReadOnlyList<FunctionModel>? targets = null, IReadOnlyList<PyNode>? lambdas = null, bool frozen = false, TimeOrigin origin = TimeOrigin.None) {
    this.Kind = kind;
    this.Origin = origin;
    this.Element = element;
    this.Items = items ?? [];
    this.Class = @class;
    this.Key = key;
    this.Targets = targets ?? [];
    this.Lambdas = lambdas ?? [];
    this.Required = this.Items.Count;
    this.IsFrozen = frozen;
  }

  /// <summary>The functions of the import a function value can be, in the order they were met; empty for every other type.</summary>
  public IReadOnlyList<FunctionModel> Targets { get; }

  /// <summary>The parameters of a function value a call must give (#2065): those before the first with a default; every other type all its items.</summary>
  public int Required { get; private init; }

  /// <summary>The type of each value a function value's <c>*args</c> takes (#2065); <see langword="null"/> where it has none.</summary>
  public PyType? Rest { get; private init; }

  /// <summary>The type of each value a function value's <c>**kwargs</c> takes (#2065); <see langword="null"/> where it has none.</summary>
  public PyType? Keywords { get; private init; }

  /// <summary>The names of a function value's parameters, by which a call gives them as keywords (#2065); empty where they are not known.</summary>
  public IReadOnlyList<string> Names { get; private init; } = [];

  /// <summary>Whether a call of a function value takes more than its parameters by position: defaults, <c>*args</c> or <c>**kwargs</c> (#2065).</summary>
  public bool IsVariadic => this.Required < this.Items.Count || this.Rest is not null || this.Keywords is not null;

  /// <summary>The lambdas a function value can be (#1920), in the order they were met; empty for every other type.</summary>
  public IReadOnlyList<PyNode> Lambdas { get; }

  /// <summary>The shape.</summary>
  public PyKind Kind { get; }

  /// <summary>The element type of a list, an iterator, a table or a set, the value type of a dict, the type an optional holds; otherwise <see langword="null"/>.</summary>
  public PyType? Element { get; }

  /// <summary>The key type of a dict; otherwise <see langword="null"/>.</summary>
  public PyType? Key { get; }

  /// <summary>Whether a set is a <c>frozenset</c>, which nothing changes; a frozenset and a set are two types.</summary>
  public bool IsFrozen { get; }

  /// <summary>The types of the positions of a tuple; empty for every other type.</summary>
  public IReadOnlyList<PyType> Items { get; }

  /// <summary>The class of an object or an enum; otherwise <see langword="null"/>.</summary>
  public ClassModel? Class { get; }

  /// <summary>Where a <c>struct_time</c> comes from; <see cref="TimeOrigin.None"/> for every other type.</summary>
  public TimeOrigin Origin { get; }

  /// <summary>Not known yet.</summary>
  public static PyType Unknown { get; } = new(PyKind.Unknown);

  /// <summary>A <c>bool</c>.</summary>
  public static PyType Bool { get; } = new(PyKind.Bool);

  /// <summary>An <c>int</c>.</summary>
  public static PyType Int { get; } = new(PyKind.Int);

  /// <summary>A <c>float</c>.</summary>
  public static PyType Float { get; } = new(PyKind.Float);

  /// <summary><c>None</c>.</summary>
  public static PyType None { get; } = new(PyKind.None);

  /// <summary>A <c>str</c>.</summary>
  public static PyType Str { get; } = new(PyKind.Str);

  /// <summary>A <c>bytes</c>.</summary>
  public static PyType Bytes { get; } = new(PyKind.Bytes);

  /// <summary>A <c>bytearray</c>.</summary>
  public static PyType ByteArray { get; } = new(PyKind.ByteArray);

  /// <summary>
  /// A list of elements of a type. A list of an optional <c>bool</c>, <c>int</c>, <c>float</c> or <c>str</c>
  /// holds its items as variants, as no collection of the IR holds an optional (#2139, ADR 0300).
  /// </summary>
  public static PyType List(PyType element)
    => new(PyKind.List, element is { Kind: PyKind.Optional, Element.Kind: PyKind.Bool or PyKind.Int or PyKind.Float or PyKind.Str } ? Variant : element);

  /// <summary>A tuple of values of the types, in order.</summary>
  public static PyType Tuple(IReadOnlyList<PyType> items) => new(PyKind.Tuple, items: items);

  /// <summary>A reference to an object of a class.</summary>
  public static PyType Object(ClassModel type) => new(PyKind.Object, @class: type);

  /// <summary>A member of an enum.</summary>
  public static PyType Enum(ClassModel type) => new(PyKind.Enum, @class: type);

  /// <summary>A value of a type, or <c>None</c>.</summary>
  public static PyType Optional(PyType underlying) => underlying.Kind == PyKind.Optional ? underlying : new(PyKind.Optional, underlying);

  /// <summary>The values a generator produces.</summary>
  public static PyType Iterator(PyType element) => new(PyKind.Iterator, element);

  /// <summary>The iterator <c>iter(x)</c> makes of values of a type.</summary>
  public static PyType Cursor(PyType element) => new(PyKind.Cursor, element);

  /// <summary>A <c>range</c> of ints.</summary>
  public static PyType Range { get; } = new(PyKind.Range, Int);

  /// <summary>A place that a list and a range of elements of a type reach (#2170).</summary>
  public static PyType SequenceOf(PyType element) => new(PyKind.SequenceOf, element);
  /// <summary>A tuple of any length whose items have one type, <c>tuple[T, ...]</c> (#780).</summary>
  public static PyType TupleOf(PyType element) => new(PyKind.TupleOf, element);

  /// <summary>A table of numbers of the module.</summary>
  public static PyType Table(PyType element) => new(PyKind.Table, element);

  /// <summary>A dict from keys of a type to values of a type.</summary>
  public static PyType Dict(PyType key, PyType value) => new(PyKind.Dict, value, key: key);

  /// <summary>A set of elements of a type, or a <c>frozenset</c> of them.</summary>
  public static PyType Set(PyType element, bool frozen = false) => new(PyKind.Set, element, frozen: frozen);

  /// <summary>A function taking values of the parameter types and returning one of the result type, one of the targets or of the lambdas.</summary>
  public static PyType Function(IReadOnlyList<PyType> parameters, PyType result, IReadOnlyList<FunctionModel> targets, IReadOnlyList<PyNode>? lambdas = null)
    => new(PyKind.Function, result, parameters, targets: targets, lambdas: lambdas);

  /// <summary>
  /// A function value that a call may give fewer parameters than it has, more by <c>*args</c> or more by
  /// keywords by <c>**kwargs</c> (#2065): the first <paramref name="required"/> parameters it must give.
  /// </summary>
  public static PyType Function(IReadOnlyList<PyType> parameters, PyType result, IReadOnlyList<FunctionModel> targets, IReadOnlyList<PyNode> lambdas, int required, PyType? rest, PyType? keywords, IReadOnlyList<string> names)
    => new(PyKind.Function, result, parameters, targets: targets, lambdas: lambdas) { Required = required, Rest = rest, Keywords = keywords, Names = names };

  /// <summary>The class <c>type(x)</c> gives, held as its text.</summary>
  public static PyType ClassOfValue { get; } = new(PyKind.Class);

  /// <summary>A value of several scalar types.</summary>
  public static PyType Variant { get; } = new(PyKind.Variant);

  /// <summary>A file object of a text mode, which reads and writes <c>str</c>.</summary>
  public static PyType TextFile { get; } = new(PyKind.File, Str);

  /// <summary>A file object of a binary mode, which reads and writes <c>bytes</c>.</summary>
  public static PyType BinaryFile { get; } = new(PyKind.File, Bytes);

  /// <summary>A <c>time.struct_time</c> of an origin (#2069).</summary>
  public static PyType StructTime(TimeOrigin origin) => new(PyKind.StructTime, origin: origin);

  /// <summary>Whether the type is a number: <c>bool</c>, <c>int</c> or <c>float</c>.</summary>
  public bool IsNumber => this.Kind is PyKind.Bool or PyKind.Int or PyKind.Float;

  /// <summary>Whether the type is an array of bytes: <c>bytes</c> or <c>bytearray</c>.</summary>
  public bool IsBytes => this.Kind is PyKind.Bytes or PyKind.ByteArray;

  /// <summary>Whether a value of the type is a sequence read by index: a list, a tuple, a str, bytes or a table.</summary>
  public bool IsSequence => this.Kind is PyKind.List or PyKind.Str or PyKind.Bytes or PyKind.ByteArray or PyKind.Table or PyKind.Tuple or PyKind.TupleOf;

  /// <summary>Whether the type, or a type inside it, is not known yet.</summary>
  public bool IsIncomplete => this.Kind == PyKind.Unknown || (this.Element?.IsIncomplete ?? false) || (this.Key?.IsIncomplete ?? false) || this.Items.Any(item => item.IsIncomplete)
    || (this.Rest?.IsIncomplete ?? false) || (this.Keywords?.IsIncomplete ?? false);

  /// <inheritdoc/>
  public bool Equals(PyType? other)
    => other is not null && this.Kind == other.Kind && Equals(this.Element, other.Element) && Equals(this.Key, other.Key) && ReferenceEquals(this.Class, other.Class) && this.Items.SequenceEqual(other.Items)
      && this.Targets.Count == other.Targets.Count && this.Targets.All(target => other.Targets.Contains(target))
      && this.Lambdas.Count == other.Lambdas.Count && this.Lambdas.All(lambda => other.Lambdas.Contains(lambda))
      && this.Required == other.Required && Equals(this.Rest, other.Rest) && Equals(this.Keywords, other.Keywords) && this.Names.SequenceEqual(other.Names)
      && this.IsFrozen == other.IsFrozen && this.Origin == other.Origin;

  /// <inheritdoc/>
  public override bool Equals(object? obj) => this.Equals(obj as PyType);

  /// <inheritdoc/>
  public override int GetHashCode() => HashCode.Combine(this.Kind, this.Element, this.Class, this.Items.Count);

  /// <summary>Two types are the same type.</summary>
  public static bool operator ==(PyType? left, PyType? right) => Equals(left, right);

  /// <summary>Two types are different types.</summary>
  public static bool operator !=(PyType? left, PyType? right) => !Equals(left, right);

  /// <summary>The name of the type as Python writes it, for example <c>list[int]</c>.</summary>
  public override string ToString() => this.Kind switch {
    PyKind.Bool => "bool",
    PyKind.Int => "int",
    PyKind.Float => "float",
    PyKind.None => "None",
    PyKind.Str => "str",
    PyKind.Bytes => "bytes",
    PyKind.ByteArray => "bytearray",
    PyKind.List => $"list[{this.Element}]",
    PyKind.Tuple => $"tuple[{string.Join(", ", this.Items)}]",
    PyKind.Object or PyKind.Enum => this.Class!.Name,
    PyKind.Optional => $"{this.Element} | None",
    PyKind.Iterator => $"Iterator[{this.Element}]",
    PyKind.Cursor => $"iter[{this.Element}]",
    PyKind.Range => "range",
    PyKind.TupleOf => $"tuple[{this.Element}, ...]",
    PyKind.Table => $"tuple[{this.Element}, ...]",
    PyKind.Dict => $"dict[{this.Key}, {this.Element}]",
    PyKind.Set => $"{(this.IsFrozen ? "frozenset" : "set")}[{this.Element}]",
    PyKind.Variant => "None | bool | int | float | str",
    PyKind.File => this.Element!.Kind == PyKind.Bytes ? "BufferedIOBase" : "TextIOWrapper",
    PyKind.Function => $"Callable[[{string.Join(", ", this.Items)}], {this.Element}]",
    PyKind.Class => "type",
    PyKind.StructTime => "time.struct_time",
    PyKind.SequenceOf => $"list[{this.Element}] | range",
    _ => "unknown"
  };

}

/// <summary>The rules of the types: their IR type and how two of them join.</summary>
internal static class PyTypes {

  /// <summary>
  /// The IR parameters of a function type: one for each of its parameters, then a list of the values of its
  /// <c>*args</c>, a dict of its <c>**kwargs</c> and, where some have defaults, the bits of those a call gave
  /// (#2065), so that the function fills the others from the defaults it was made with.
  /// </summary>
  public static List<IrType> Parameters(PyType function) {
    var parameters = function.Items.Select(Ir).ToList();
    if (function.Rest is { } rest)
      parameters.Add(Ir(PyType.TupleOf(rest)));

    if (function.Keywords is { } keywords)
      parameters.Add(Ir(PyType.Dict(PyType.Str, keywords)));

    if (function.Required < function.Items.Count)
      parameters.Add(IrType.I32);

    return parameters;
  }


  /// <summary>
  /// The fields of a <c>struct_time</c> as the IR holds them (#2069): the nine of the tuple, then
  /// <c>tm_gmtoff</c>, each an <c>i64</c> as every <c>int</c> a tuple holds.
  /// </summary>
  public static PyType StructTimeFields { get; } = PyType.Tuple([.. Enumerable.Repeat(PyType.Int, 10)]);

  /// <summary>The IR type of a Python type.</summary>
  public static IrType Ir(PyType type) => type.Kind switch {
    PyKind.Bool => IrType.Bool,
    PyKind.Int => IrType.BigInt,
    PyKind.Float => IrType.F64,
    PyKind.None => IrType.Void,
    PyKind.Str => IrType.String,
    PyKind.Bytes or PyKind.ByteArray => IrType.Array(IrType.U8),
    PyKind.List => IrType.List(Ir(type.Element!)),
    PyKind.Tuple => Tuples.Of(type),
    // A tuple of any length is a list nothing writes (#780).
    PyKind.TupleOf => IrType.List(Ir(type.Element!)),
    PyKind.Object => type.Class!.Reference,
    PyKind.Enum => type.Class!.EnumType!.Type,
    PyKind.Optional => IsReference(type.Element!) ? Ir(type.Element!) : IrType.Optional(Held(type.Element!)),
    PyKind.Iterator => IrType.Sequence(Ir(type.Element!), false),
    PyKind.Cursor => IrType.Cursor(Ir(type.Element!)),
    // A range as a value is its start, stop and step (#780).
    PyKind.Range => IrType.List(IrType.BigInt),
    PyKind.Table => IrType.Array(Held(type.Element!)),
    // A key and an element of a set are held as a field holds them: the IR keeps no bigint key.
    PyKind.Dict => IrType.Map(Held(type.Key!), Ir(type.Element!), MapOrder.Insertion),
    PyKind.Set => IrType.Set(Held(type.Element!), MapOrder.Insertion),
    PyKind.Variant => IrType.Variant,
    PyKind.File => IrType.Object(PyFileClass.Of(type.Element!.Kind == PyKind.Bytes).Type),
    PyKind.Function => IrType.Function(new IrFunctionType(Parameters(type), Ir(type.Element!))),
    PyKind.StructTime => Tuples.Of(StructTimeFields),
    PyKind.SequenceOf => IrType.Object(Tuples.Sequence(type.Element!)),
    _ => throw new ArgumentOutOfRangeException(nameof(type), type, "An unknown type has no IR type.")
  };

  /// <summary>
  /// The IR type of a value held in a field, a tuple, an optional or a table, where the IR keeps no
  /// arbitrary-precision integer: an <c>int</c> there is an <c>i64</c>, and storing one beyond 64 bits
  /// raises <c>OverflowError</c> (<c>py-int-held-64</c>).
  /// </summary>
  public static IrType Held(PyType type) => type.Kind == PyKind.Int ? IrType.I64 : Ir(type);

  /// <summary>Whether a value of the type is a reference the IR writes <c>null</c> for, so that an optional of it is the reference itself.</summary>
  public static bool IsReference(PyType type) => type.Kind is PyKind.Object or PyKind.File || type.Kind == PyKind.Tuple && !Tuples.IsStruct(type);

  /// <summary>Whether a type can be the type an optional holds: a number, a tuple, an enum member or an object.</summary>
  public static bool Optionable(PyType type) => type.IsNumber || type.Kind is PyKind.Tuple or PyKind.Enum or PyKind.Object;

  /// <summary>
  /// Whether a type can be a key of a dict or an element of a set: an <c>int</c> (held as an <c>i64</c>),
  /// a <c>bool</c>, a <c>str</c>, or an object of a plain class without <c>__eq__</c>, which Python hashes
  /// by its identity. A <c>float</c> is none - Python tells two NaNs apart by identity, the IR does not -
  /// nor is a tuple, which the IR keeps no key of, nor an object a dataclass compares by its fields.
  /// </summary>
  public static bool Keyable(PyType type)
    => type.Kind is PyKind.Int or PyKind.Bool or PyKind.Str
      || (type.Kind == PyKind.Object && type.Class!.Kind == ClassKind.Plain && type.Class.Method("__eq__") is null);

  /// <summary>Whether a type can be a value of a dict: anything a list can hold but an optional, <c>None</c>, a generator and a range.</summary>
  public static bool Mappable(PyType type) => type.Kind is not (PyKind.Optional or PyKind.None or PyKind.Iterator or PyKind.Range or PyKind.Unknown);

  /// <summary>Whether a type is a number: <c>bool</c>, <c>int</c> or <c>float</c>.</summary>
  public static bool IsNumber(PyType type) => type.IsNumber;

  /// <summary>
  /// Whether an object of a class is held where one of its base is: one of a plain class (#1933), and an
  /// exception of the module or a built-in one (#2116).
  /// </summary>
  public static bool Upcasts(ClassModel model) => model.Kind is ClassKind.Plain or ClassKind.Exception or ClassKind.BuiltinException;

  /// <summary>
  /// The type that holds the values of two types: the wider of two numbers, since a <c>bool</c> is an
  /// <c>int</c> and an <c>int</c> converts to a <c>float</c>; an optional of a type and <c>None</c>;
  /// a list or tuple whose unknown parts the other one knows. <see langword="null"/> where no type holds both.
  /// </summary>
  public static PyType? Join(PyType first, PyType second) {
    if (first.Kind == PyKind.Unknown || first == second)
      return second;

    if (second.Kind == PyKind.Unknown)
      return first;

    if (first.IsNumber && second.IsNumber)
      return first.Kind > second.Kind ? first : second;

    if (first.Kind == PyKind.None)
      return Optionable(second) ? PyType.Optional(second) : second.Kind == PyKind.Optional ? second : null;

    if (second.Kind == PyKind.None)
      return Join(second, first);

    if (first.Kind == PyKind.Optional || second.Kind == PyKind.Optional) {
      var inner = Join(first.Kind == PyKind.Optional ? first.Element! : first, second.Kind == PyKind.Optional ? second.Element! : second);
      return inner is not null && Optionable(inner) ? PyType.Optional(inner) : null;
    }

    // A list and a range in one place are their sequence union (#2170), of the elements both have.
    if (SequenceElement(first) is { } left && SequenceElement(second) is { } right && (first.Kind != second.Kind || first.Kind == PyKind.SequenceOf))
      return Exact(left, right) is { } shared ? PyType.SequenceOf(shared) : null;

    // A tuple whose items have one type joins a tuple of any length of that type (#780).
    if (first.Kind == PyKind.Tuple && second.Kind == PyKind.TupleOf || first.Kind == PyKind.TupleOf && second.Kind == PyKind.Tuple) {
      var (fixedLength, any) = first.Kind == PyKind.Tuple ? (first, second) : (second, first);
      return fixedLength.Items.All(item => item == any.Element) ? any : null;
    }

    if (first.Kind != second.Kind)
      return null;

    // Two objects of one hierarchy of plain classes, or two exceptions: of the nearest class both derive from (#1933, #2116).
    if (first.Kind == PyKind.Object && Upcasts(first.Class!) && Upcasts(second.Class!))
      return first.Class!.Lineage.FirstOrDefault(second.Class!.DerivesFrom) is { } common ? PyType.Object(common) : null;

    switch (first.Kind) {
      case PyKind.List or PyKind.Iterator or PyKind.Table or PyKind.Cursor or PyKind.TupleOf:
        // Elements are never converted: a list of int is no list of float.
        return Exact(first.Element!, second.Element!) is { } element ? first.Kind switch {
          PyKind.List => PyType.List(element),
          PyKind.TupleOf => PyType.TupleOf(element),
          PyKind.Iterator => PyType.Iterator(element),
          PyKind.Cursor => PyType.Cursor(element),
          _ => PyType.Table(element)
        } : null;
      case PyKind.Set when first.IsFrozen == second.IsFrozen:
        return Exact(first.Element!, second.Element!) is { } member ? PyType.Set(member, first.IsFrozen) : null;
      case PyKind.Dict:
        return Exact(first.Key!, second.Key!) is { } key && Exact(first.Element!, second.Element!) is { } value ? PyType.Dict(key, value) : null;
      case PyKind.Tuple when first.Items.Count == second.Items.Count:
        var items = new List<PyType>();
        foreach (var (a, b) in first.Items.Zip(second.Items)) {
          if (Exact(a, b) is not { } item)
            return null;

          items.Add(item);
        }

        return PyType.Tuple(items);
      case PyKind.Function when first.Items.Count == second.Items.Count && first.Required == second.Required
          && (first.Rest is null) == (second.Rest is null) && (first.Keywords is null) == (second.Keywords is null):
        // Two functions of one signature: a call through the value may call either.
        var parameters = new List<PyType>();
        foreach (var (a, b) in first.Items.Zip(second.Items)) {
          if (Exact(a, b) is not { } parameter)
            return null;

          parameters.Add(parameter);
        }

        if (Exact(first.Element!, second.Element!) is not { } result)
          return null;

        if (!first.IsVariadic)
          return PyType.Function(parameters, result, [.. first.Targets.Union(second.Targets)], [.. first.Lambdas.Union(second.Lambdas)]);

        // Of defaults, *args and **kwargs (#2065): the values they take joined, the names where both have the same.
        PyType? rest = null, keywords = null;
        if (first.Rest is not null && (rest = Exact(first.Rest, second.Rest!)) is null)
          return null;

        if (first.Keywords is not null && (keywords = Exact(first.Keywords, second.Keywords!)) is null)
          return null;

        return PyType.Function(parameters, result, [.. first.Targets.Union(second.Targets)], [.. first.Lambdas.Union(second.Lambdas)], first.Required, rest, keywords,
          first.Names.SequenceEqual(second.Names) ? first.Names : []);
      default:
        return null;
    }
  }

  /// <summary>
  /// The type that holds the values of two types where a value may be of several: their join, else
  /// a variant where both are <c>None</c>, <c>bool</c>, <c>int</c>, <c>float</c>, <c>str</c>, an
  /// optional of one of them or a variant; <see langword="null"/> where no type holds both. An element of
  /// a list, a dict or a set never becomes a variant: its container would change what it aliases.
  /// </summary>
  public static PyType? Unite(PyType first, PyType second)
    => Join(first, second) ?? (Dynamic(first) && Dynamic(second) ? PyType.Variant : null);

  /// <summary>
  /// The type of a value that is one of two operands as it stands, as <c>a or b</c> gives (#1985):
  /// numbers of two types are no wider number but a variant, since the operand keeps its own type
  /// (<c>n &gt; 2 and n * 2</c> is <c>False</c> or an <c>int</c>); else as <see cref="Unite"/>.
  /// </summary>
  public static PyType? Either(PyType first, PyType second)
    => Numeric(first) is { } a && Numeric(second) is { } b && a != b && Dynamic(first) && Dynamic(second) ? PyType.Variant : Unite(first, second);

  /// <summary>The element of a type a sequence union holds a value of (#2170): a list, a range or the union itself; <see langword="null"/> for any other type.</summary>
  private static PyType? SequenceElement(PyType type) => type.Kind is PyKind.List or PyKind.Range or PyKind.SequenceOf ? type.Element : null;

  /// <summary>The number a type holds, itself or as an optional; <see langword="null"/> for any other type.</summary>
  private static PyType? Numeric(PyType type) => (type.Kind == PyKind.Optional ? type.Element! : type) is { IsNumber: true } number ? number : null;

  /// <summary>Whether a value of the type can be held in a variant: a scalar, a str, an optional of one or a variant.</summary>
  public static bool Dynamic(PyType type)
    => type.Kind is PyKind.None or PyKind.Bool or PyKind.Int or PyKind.Float or PyKind.Str or PyKind.Variant
      || (type.Kind == PyKind.Optional && type.Element!.Kind is PyKind.Bool or PyKind.Int or PyKind.Float);

  /// <summary>The type two element types have where neither is converted: the same, or the one known.</summary>
  private static PyType? Exact(PyType first, PyType second) {
    if (first.IsIncomplete || second.IsIncomplete)
      return Join(first, second);

    return first == second ? first : null;
  }

  /// <summary>The name of a type as Python writes it.</summary>
  public static string Name(PyType type) => type.ToString();

}
