using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The collections of Kotlin's standard library and its pairs: <c>List</c>, <c>MutableList</c> and
/// <c>ArrayList</c> are a list of the IR, <c>Set</c> and <c>Map</c> with their mutable and linked
/// kinds a set and a map that keep the order of insertion, as <c>LinkedHashSet</c> and
/// <c>LinkedHashMap</c> - what <c>setOf</c> and <c>mapOf</c> make - do. A <c>HashSet</c> and a
/// <c>HashMap</c> enumerate in the JVM's order of hashes, which no target keeps, and are refused.
/// Elements compare as Kotlin's <c>equals</c> does; a set and a map take only keys whose equality the
/// IR's has: integers, truth values, strings, entries of an enum and objects that are no data class.
/// <c>Pair</c> and <c>Triple</c> are a data class of the module for each combination of types.
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>The names of the helper functions of the collections, by what they do and for which type.</summary>
  private readonly Dictionary<string, string> _collectionHelpers = new(StringComparer.Ordinal);

  /// <summary>The classes of the pairs and triples, by the types of their components.</summary>
  private readonly Dictionary<string, Container> _tuples = new(StringComparer.Ordinal);

  /// <summary>The functions of the constructors of the pairs and triples, which no probe forgets.</summary>
  private readonly List<IrFunction> _tupleConstructors = [];

  private static readonly string[] _components = ["first", "second", "third"];

  /// <summary>The properties of an entry of a map, <see cref="Entry"/>.</summary>
  private static readonly string[] _entryComponents = ["key", "value"];

  /// <summary>The classes of entries of maps among the tuples (<see cref="Entry"/>).</summary>
  private readonly HashSet<Container> _entries = [];

  #region Types

  /// <summary>The name of a type of the standard library without its package.</summary>
  private static string Unqualified(string name) {
    foreach (var package in (string[])["kotlin.collections.", "java.util.", "kotlin."])
      if (name.StartsWith(package, StringComparison.Ordinal))
        return name[package.Length..];

    return name;
  }

  /// <summary>The collection type or the pair a type of the standard library is, or <see langword="null"/> for any other type.</summary>
  private IrType? LibraryType(KTypeRef type) {
    var name = Unqualified(type.Name);
    IrType Argument(int index) {
      var argument = type.Arguments[index];
      if (Unqualified(argument.Name) == "Result" && this.TypeNamed("Result") is null && !this._classTemplates.ContainsKey("Result"))
        throw Refuse(KotlinFrontend.Type, argument, $"a Result as a type argument of {name} is outside the imported subset");

      if (Unqualified(argument.Name) == "Char")
        this.RequireChars(argument);

      return this.TypeOf(argument);
    }

    IrType? made = (name, type.Arguments.Count) switch {
      ("List" or "MutableList" or "ArrayList" or "ArrayDeque" or "Collection" or "MutableCollection" or "Iterable" or "MutableIterable", 1) => IrType.List(Argument(0)),
      // One a HashMap or a HashSet in the JVM's order reaches keeps that order (#2796).
      ("Set" or "MutableSet", 1) when this.JavaOrdered.Contains(type.At) && this.HasJavaHash(Argument(0)) => IrType.Set(Argument(0), MapOrder.JavaHash),
      ("Map" or "MutableMap", 2) when this.JavaOrdered.Contains(type.At) && this.HasJavaHash(Argument(0)) => IrType.Map(Argument(0), Argument(1), MapOrder.JavaHash),
      ("Set" or "MutableSet" or "LinkedHashSet", 1) => IrType.Set(Argument(0), MapOrder.Insertion),
      ("Map" or "MutableMap" or "LinkedHashMap", 2) => IrType.Map(Argument(0), Argument(1), MapOrder.Insertion),
      ("Result", 1) when this.TypeNamed("Result") is null => this.ResultTypeOf(type),
      ("Pair", 2) => IrType.Object(this.Tuple([Argument(0), Argument(1)], type).Type!),
      ("Triple", 3) => IrType.Object(this.Tuple([Argument(0), Argument(1), Argument(2)], type).Type!),
      ("HashMap", 2) when this._unorderedHashes.Contains(type) => IrType.Map(Argument(0), Argument(1), MapOrder.Insertion),
      ("HashSet", 1) when this._unorderedHashes.Contains(type) => IrType.Set(Argument(0), MapOrder.Insertion),
      // One whose order the program may read keeps the JVM's (#2777).
      ("HashMap", 2) => IrType.Map(Argument(0), Argument(1), this.HashOrder(Argument(0), name, type)),
      ("HashSet", 1) => IrType.Set(Argument(0), this.HashOrder(Argument(0), name, type)),
      (ConcurrentMap or "concurrent." + ConcurrentMap, 2) when name != ConcurrentMap || this.ImportsConcurrentMap() => this.ConcurrentMapType(type, Argument(0), Argument(1)),
      _ => null
    };
    if (made is { Order: MapOrder.Insertion } && name is "Map" or "MutableMap" or "Set" or "MutableSet")
      this._declaredCollections[made] = type;

    return made is null ? null : this.Checked(made, type);
  }

  /// <summary>A collection type, refused where the IR's collections cannot hold its elements or compare its keys as Kotlin does.</summary>
  private IrType Checked(IrType type, KNode at) {
    if (!type.IsCollection)
      return type;

    if (!type.IsStorable)
      throw Refuse(KotlinFrontend.Type, at, $"{this.An(type)} of nullable elements is outside the imported subset");

    var key = type.Key ?? (type.IsList ? null : type.Element);
    // A nullable key is compared by its value, and null is one key more (#4345).
    key = key?.Underlying ?? key;
    if (key is not null && this._declaredKeys is { } pending && this.DataClassOf(key) is not null) {
      pending.Add((type, at));
      return type;
    }

    if (key is not null && !this.IsPlainKey(key))
      throw Refuse(KotlinFrontend.Type, at, $"{this.An(type)} of keys of the type {this.Spelled(key)}, which Kotlin compares by equals and hashCode as the translated code does not, is outside the imported subset");

    return type;
  }

  /// <summary>
  /// Whether two values of a type are equal as a key of a set or a map of the IR when they are equal as Kotlin's equals and hashCode say:
  /// a data class, a pair or a triple too, which the IR compares by its value equality (#2817), unless it declares an equality of its own,
  /// is a MatchGroup, whose class has no value (#3865), or has a property its equality does not compare as Kotlin's does.
  /// </summary>
  private bool IsPlainKey(IrType type) => this.IsPlainKey(type, []);

  private bool IsPlainKey(IrType type, HashSet<IrType> visiting) {
    if (this.IsPlainElement(type))
      return true;

    if (!type.IsObject || this.DataClassOf(type) is not { } data || this.HasOwnEquality(type) || this.IsGroup(type))
      return false;

    // A data class that holds itself, through a nullable property, is compared by the fields of each level.
    return !visiting.Add(type) || data.Fields.All(field => this.IsPlainPart(field.Type, visiting));
  }

  /// <summary>
  /// Whether the equality of a data class (<see cref="Same"/>) compares a property of a type as Kotlin does: a range by its ends (#4328),
  /// a collection by its elements; not an object of a type above a data class, which is compared by identity.
  /// </summary>
  private bool IsPlainPart(IrType type, HashSet<IrType> visiting) => type switch {
    { IsOptional: true } => this.IsPlainPart(type.Underlying!, visiting),
    { IsCollection: true } => (type.Key is null || this.IsPlainPart(type.Key, visiting)) && this.IsPlainPart(type.Element!, visiting),
    { IsObject: true } => this.IsProgression(type) || !this.IsAboveDataClass(type) && this.IsPlainKey(type, visiting),
    _ => true
  };

  /// <summary>Whether a class below a type is a data class, whose objects Kotlin compares by value and hashes by their properties.</summary>
  private bool IsAboveDataClass(IrType type)
    => this._byType.Keys.Any(declared => IrType.Object(declared) is var below && below != type && below.IsAssignableTo(type) && this.DataClassOf(below) is not null);

  /// <summary>
  /// The collections keyed by a data class that a declaration names before every class has its fields, checked by
  /// <see cref="CheckDeclaredKeys"/> once they do; <see langword="null"/> from then on.
  /// </summary>
  private List<(IrType Collection, KNode At)>? _declaredKeys = [];

  /// <summary>The data classes that key a <c>HashMap</c> or a <c>HashSet</c> a declaration names before every class has its properties, whose hash <see cref="CheckDeclaredKeys"/> checks.</summary>
  private readonly List<(IrType Key, string Name, KNode At)> _declaredOrders = [];

  /// <summary>Refuses the keys of the collections the declarations named that the IR does not compare, or order, as Kotlin does.</summary>
  private void CheckDeclaredKeys() {
    var declared = this._declaredKeys!;
    this._declaredKeys = null;
    foreach (var (collection, at) in declared)
      this.Guard(at, () => this.Checked(collection, at));

    foreach (var (key, name, at) in this._declaredOrders)
      this.Guard(at, () => this.HashOrder(key, name, at));
  }

  /// <summary>Whether the IR's search of a list (<see cref="IrCollectionOp.ListIndexOfEquals"/>), which compares objects by identity, finds a value as Kotlin's <c>equals</c> does.</summary>
  private bool IsPlainElement(IrType type)
    => type.IsInteger || type == IrType.Bool || type.IsString || type.IsEnum || type.IsObject && this.DataClassOf(type) is null && !this.HasOwnEquality(type) && !this.IsJavaFile(type) && !this.IsByteBuffer(type) && !this.IsBufferView(type) && !this.IsJavaProperties(type) && !this.IsByteOrder(type) && !this.IsCharset(type) && !this.IsStringBuilder(type)
      && !this.IsProgression(type) && !this.IsNodeList(type);

  #endregion

  #region Pairs

  /// <summary>
  /// The class of a pair or a triple of the types: a data class of the module with the properties
  /// <c>first</c>, <c>second</c> and <c>third</c>, made once for the types.
  /// </summary>
  private Container Tuple(IReadOnlyList<IrType> types, KNode at, bool entry = false) {
    var key = (entry ? "entry " : "") + string.Join(",", types);
    if (this._tuples.TryGetValue(key, out var made))
      return made;

    var kind = entry ? "Entry" : types.Count == 2 ? "Pair" : "Triple";
    var components = entry ? _entryComponents : _components;
    var container = new Container(kind, this._file);
    var parameters = types.Select((type, index) => new KClassParameter(components[index], "val", new KTypeRef("?", [], false) { At = at.At }, null) { At = at.At }).ToList();
    container.Class = new KClass(kind, [], parameters, [], [], []) { At = at.At, Modifiers = ["data"] };
    container.Type = new IrClassType(this.TakeName($"{kind}_{string.Join("_", types.Select(TypeKey))}")) { IsSealed = true };
    for (var index = 0; index < types.Count; ++index)
      this.AddMember(container, components[index], types[index], false, false, false, at);

    container.Type.Define(container.Fields);
    var creator = new IrConstructor(this.TakeName(container.Type.Name + ".ctor"));
    container.Type.DefineMembers([creator], [], container.IrProperties, []);
    var self = new IrLocal("this", IrType.Object(container.Type));
    var values = types.Select((type, index) => new IrLocal(components[index], type)).ToList();
    this._tupleConstructors.Add(new IrFunction(creator.Function, true, IrType.Void, [self, .. values], [],
      new IrBlock([.. container.Fields.Select((field, index) => (IrStmt)new IrFieldStore(new IrLocalRef(self), field, new IrLocalRef(values[index])))])));
    this.Register(container);
    this._tuples[key] = container;
    if (entry)
      this._entries.Add(container);

    return container;
  }

  /// <summary>
  /// The class of an entry of a map of the types, <c>Map.Entry&lt;K, V&gt;</c>, as a lambda over the map's
  /// entries takes it (#2798): a data class of the module with the properties <c>key</c> and <c>value</c>,
  /// destructured to them, written <c>key=value</c> as Kotlin writes an entry.
  /// </summary>
  private Container Entry(IrType key, IrType value, KNode at) => this.Tuple([key, value], at, entry: true);

  /// <summary>A type as a part of the name of a function or a class of the module, spelled by the IR's names, which the output keeps.</summary>
  private static string TypeKey(IrType type) => new([.. KeyText(type).Select(character => char.IsAsciiLetterOrDigit(character) ? character : '_')]);

  private static string KeyText(IrType type) => type.Kind switch {
    IrTypeKind.List => $"List<{KeyText(type.Element!)}>",
    IrTypeKind.Set => $"Set<{KeyText(type.Element!)}>",
    IrTypeKind.Map => $"Map<{KeyText(type.Key!)}, {KeyText(type.Element!)}>",
    _ when type.IsOptional => KeyText(type.Underlying!) + "?",
    _ => type.ToString()
  };

  /// <summary>Whether a class is a pair or a triple.</summary>
  private bool IsTuple(Container container) => this._tuples.ContainsValue(container);

  /// <summary><c>a to b</c>, <c>Pair(a, b)</c> and <c>Triple(a, b, c)</c>: a new instance of the class of the types the parts have, or of the expected one.</summary>
  private IrExpr NewTuple(IReadOnlyList<KExpression> parts, IrType? expected, KNode at) {
    if (parts.Any(part => part is KNamedArgument))
      throw Refuse(KotlinFrontend.Function, at, "a named argument of a Pair or a Triple is outside the imported subset");

    var wanted = (expected?.IsOptional == true ? expected.Underlying : expected) is { } type && this.ContainerOf(type) is { } container && this.IsTuple(container)
      && container.Fields.Count == parts.Count ? container : null;
    var values = new List<IrExpr>();
    for (var index = 0; index < parts.Count; ++index) {
      var part = this.Expression(parts[index], wanted?.Fields[index].Type);
      if (this.IsChar(part) && wanted is null)
        this.RequireChars(parts[index], "a Pair");

      values.Add(wanted is null ? part : this.Coerce(part, wanted.Fields[index].Type, parts[index]));
    }

    wanted ??= this.Tuple([.. values.Select(value => value.Type)], at);
    return new IrNew(IrType.Object(wanted.Type!), wanted.Type!.Constructors[0], values);
  }

  /// <summary>
  /// The text of an instance of a data class as Kotlin's generated toString writes it,
  /// <c>Name(a=1, b=x)</c>, and of a pair, <c>(a, b)</c>, and a triple, <c>(a, b, c)</c>.
  /// </summary>
  private IrExpr DataText(Container data, IrExpr value, KNode at) => new IrCall(this.DataTextFunction(data, at), IrType.String, [value]);

  /// <summary>The function of the module that writes an instance of a data class, a pair or a triple as Kotlin's generated toString does.</summary>
  private string DataTextFunction(Container data, KNode at) {
    var tuple = this.IsTuple(data);
    var entry = this._entries.Contains(data);
    return this.Helper($"text {data.Type!.Name}", IrType.String, [new IrLocal("value", IrType.Object(data.Type))], parameters => {
      IrExpr text = new IrStrConst(entry ? "" : tuple ? "(" : data.SimpleName + "(");
      var properties = data.Class!.Constructor!;
      for (var index = 0; index < properties.Count; ++index) {
        var property = data.Members[properties[index].Name];
        text = Concat(text, new IrStrConst((index == 0 ? "" : entry ? "=" : ", ") + (tuple ? "" : property.Name + "=")));
        text = Concat(text, this.Text(new IrFieldLoad(new IrLocalRef(parameters[0]), property.Field!), at));
      }

      return [new IrReturn(entry ? text : Concat(text, new IrStrConst(")")))];
    });
  }

  #endregion

  #region Helpers

  /// <summary>
  /// A function of the module made once for what it does: its parameters and its body, which the
  /// function gets from the locals of the parameters. Its call evaluates every argument once, where it stands.
  /// </summary>
  private string Helper(string key, IrType result, IReadOnlyList<IrLocal> parameters, Func<IReadOnlyList<IrLocal>, List<IrStmt>> body) {
    if (!this._collectionHelpers.TryGetValue(key, out var name)) {
      name = this.TakeName("kotlin_" + new string([.. key.Select(character => char.IsAsciiLetterOrDigit(character) ? character : '_')]));
      this._collectionHelpers[key] = name;
    }

    if (!this._helpers.ContainsKey(name) && this._building.Add(name)) {
      try {
        var statements = body(parameters);
        this._helpers[name] = new IrFunction(name, false, result, parameters, [.. HelperLocals(statements)], new IrBlock(statements));
      } finally {
        this._building.Remove(name);
      }
    }

    return name;
  }

  /// <summary>The locals a helper's statements declare, its loops over collections take and its catches bind, at any depth.</summary>
  private static IEnumerable<IrLocal> HelperLocals(IEnumerable<IrStmt> statements)
    => statements.SelectMany(statement => (statement switch {
      IrDeclare declare => [declare.Local],
      IrForEachCollection loop => (IEnumerable<IrLocal>)[.. loop.Element is { } element ? [element] : (IrLocal[])[], .. loop.Value is { } value ? [value] : (IrLocal[])[]],
      IrTry attempt => attempt.Catches.Select(clause => clause.Local).OfType<IrLocal>(),
      _ => []
    }).Concat(IrTree.Blocks(statement).SelectMany(block => HelperLocals(block.Statements))));

  private static IrExpr Local(IrLocal local) => new IrLocalRef(local);

  private static IrExpr Count(IrExpr collection) => new IrCollection(collection.Type.Kind switch {
    IrTypeKind.List => IrCollectionOp.ListCount,
    IrTypeKind.Set => IrCollectionOp.SetCount,
    _ => IrCollectionOp.MapCount
  }, IrType.I32, [collection]);

  private static IrExpr Get(IrExpr list, IrExpr index) => new IrCollection(IrCollectionOp.ListGet, list.Type.Element!, [list, index]);

  private static IrExpr Integer(int value) => new IrConst(IrType.I32, value);

  private static IrExpr Not(IrExpr value) => new IrUnary(IrUnaryOp.LogicalNot, value);

  /// <summary>Whether an index is outside a list: below 0 or at its count and above.</summary>
  private static IrExpr Outside(IrExpr list, IrExpr index)
    => new IrBinary(IrBinaryOp.LogicalOr, new IrBinary(IrBinaryOp.Less, index, Integer(0)), new IrBinary(IrBinaryOp.GreaterOrEqual, index, Count(list)));

  /// <summary>The exception Kotlin's lists throw for an index outside them.</summary>
  private IrStmt IndexOutside() => new IrThrow(this.NewException(IrExceptionClass.IndexOutOfRangeException, "Index out of range"));

  /// <summary><c>list[index]</c>: the element, or <c>IndexOutOfBoundsException</c> outside the list as Kotlin's lists throw - not the IR's own trap of an argument.</summary>
  private IrExpr ListElement(IrExpr list, IrExpr index) {
    var name = this.Helper($"get {list.Type}", list.Type.Element!, [new IrLocal("list", list.Type), new IrLocal("index", IrType.I32)], parameters => [
      new IrIf(Outside(Local(parameters[0]), Local(parameters[1])), new IrBlock([this.IndexOutside()]), null),
      new IrReturn(Get(Local(parameters[0]), Local(parameters[1])))
    ]);
    return new IrCall(name, list.Type.Element!, [list, index]);
  }

  /// <summary><c>list[index] = value</c> and <c>list.set(index, value)</c>, which gives the element it replaced.</summary>
  private IrExpr ListStore(IrExpr list, IrExpr index, IrExpr value) {
    var element = list.Type.Element!;
    var name = this.Helper($"set {list.Type}", element, [new IrLocal("list", list.Type), new IrLocal("index", IrType.I32), new IrLocal("value", element)], parameters => {
      var old = new IrLocal("old", element);
      return [
        new IrIf(Outside(Local(parameters[0]), Local(parameters[1])), new IrBlock([this.IndexOutside()]), null),
        new IrDeclare(old, Get(Local(parameters[0]), Local(parameters[1]))),
        new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [Local(parameters[0]), Local(parameters[1]), Local(parameters[2])])),
        new IrReturn(Local(old))
      ];
    });
    return new IrCall(name, element, [list, index, value]);
  }

  /// <summary>
  /// Whether two values are equal as Kotlin's equals says: a number of floating point as
  /// <c>Double.equals</c> compares (NaN equal to NaN, -0.0 not to 0.0), a string by its characters, a
  /// data class and a collection by their contents, any other object by identity. Each value may be
  /// read twice.
  /// </summary>
  private IrExpr Same(IrExpr a, IrExpr b, IrType type) => type switch {
    { IsOptional: true } => new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.Equal, new IrIsNone(a), new IrIsNone(b)),
      new IrBinary(IrBinaryOp.LogicalOr, new IrIsNone(a), this.Same(new IrUnwrap(a) { IsTested = true }, new IrUnwrap(b) { IsTested = true }, type.Underlying!))),
    { IsFloat: true } => new IrConditional(new IrIntrinsic(IrIntrinsicOp.IsNaN, IrType.Bool, [a]), new IrIntrinsic(IrIntrinsicOp.IsNaN, IrType.Bool, [b]),
      new IrBinary(IrBinaryOp.Equal, Bits(a), Bits(b))),
    { IsString: true } => new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [a, b]),
    { IsEnum: true } => new IrBinary(IrBinaryOp.Equal, Ordinal(a), Ordinal(b)),
    { IsObject: true } when this.IsJavaProperties(type) => this.SameProperties(a, b),
    { IsObject: true } when this.IsByteBuffer(type) || this.IsBufferView(type) => new IrCall(this.BufferEquals(type), IrType.Bool, [a, b]),
    { IsObject: true } when this.IsNodeList(type) => this.NodeListEquals(a, b),
    { IsObject: true } when this.IsProgression(type) => new IrCall(this.ProgressionEquals(this._progressions[this.ProgressionElement(type)!.Kind].Class!, type), IrType.Bool, [a, b]),
    { IsObject: true } when this.AnyMember(type, "equals") is { } equals => this.CalledEquals(equals, a, b, equals.Declaration),
    { IsObject: true } => this.DataClassOf(type) is { } nested ? new IrCall(this.DataEquals(nested), IrType.Bool, [a, b]) : new IrReferenceEquals(a, b),
    { IsArray: true } => new IrReferenceEquals(a, b),
    { IsCollection: true } => new IrCall(this.CollectionEquals(type), IrType.Bool, [a, b]),
    // The IR compares integers of 32 bits and more, in which a Char, a Byte or a Short is the same value.
    { Kind: IrTypeKind.U16 or IrTypeKind.I16 or IrTypeKind.U8 or IrTypeKind.I8 } => new IrBinary(IrBinaryOp.Equal, Widen(a, IrType.I32), Widen(b, IrType.I32)),
    _ => new IrBinary(IrBinaryOp.Equal, a, b)
  };

  /// <summary>
  /// The function that compares two collections of a type as Kotlin's equals does: lists element by
  /// element in order, sets by their elements in any order, maps by their keys and the value of each.
  /// </summary>
  private string CollectionEquals(IrType type) => this.Helper($"equals {type}", IrType.Bool, [new IrLocal("a", type), new IrLocal("b", type)], parameters => {
    var (a, b) = (Local(parameters[0]), Local(parameters[1]));
    IrStmt False() => new IrReturn(new IrConst(IrType.Bool, 0));
    var body = new List<IrStmt> { new IrIf(new IrBinary(IrBinaryOp.NotEqual, Count(a), Count(b)), new IrBlock([False()]), null) };
    switch (type.Kind) {
      case IrTypeKind.List: {
        var index = new IrLocal("index", IrType.I32);
        body.Add(new IrDeclare(index, Integer(0)));
        body.Add(new IrFor(new IrBinary(IrBinaryOp.Less, Local(index), Count(a)),
          new IrBlock([new IrIf(Not(this.Same(Get(a, Local(index)), Get(b, Local(index)), type.Element!)), new IrBlock([False()]), null)]),
          new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, Local(index), Integer(1)))])));
        break;
      }
      case IrTypeKind.Set: {
        var element = new IrLocal("element", type.Element!);
        body.Add(new IrForEachCollection(a, EnumerationMode.Checked, element, null,
          new IrBlock([new IrIf(Not(new IrCollection(IrCollectionOp.SetContains, IrType.Bool, [b, Local(element)])), new IrBlock([False()]), null)])));
        break;
      }
      default: {
        var (key, value) = (new IrLocal("key", type.Key!), new IrLocal("value", type.Element!));
        var other = new IrCollection(IrCollectionOp.MapGet, type.Element!, [b, Local(key)]);
        body.Add(new IrForEachCollection(a, EnumerationMode.Checked, key, value, new IrBlock([
          new IrIf(Not(new IrCollection(IrCollectionOp.MapContainsKey, IrType.Bool, [b, Local(key)])), new IrBlock([False()]), null),
          new IrIf(Not(this.Same(Local(value), other, type.Element!)), new IrBlock([False()]), null)
        ])));
        break;
      }
    }

    body.Add(new IrReturn(new IrConst(IrType.Bool, 1)));
    return body;
  });

  /// <summary>The text of a collection as Kotlin's toString writes it: <c>[a, b]</c> for a list and a set, <c>{k=v, l=w}</c> for a map.</summary>
  private IrExpr CollectionText(IrExpr collection, KNode at) {
    var type = collection.Type;
    var name = this.Helper($"text {type}", IrType.String, [new IrLocal("collection", type)], parameters => {
      var text = new IrLocal("text", IrType.String);
      var first = new IrLocal("first", IrType.Bool);
      var element = type.Kind == IrTypeKind.Map ? new IrLocal("key", type.Key!) : new IrLocal("element", type.Element!);
      var value = type.Kind == IrTypeKind.Map ? new IrLocal("value", type.Element!) : null;
      IrExpr part = this.Text(Local(element), at);
      if (value is not null)
        part = Concat(Concat(part, new IrStrConst("=")), this.Text(Local(value), at));

      return [
        new IrDeclare(text, new IrStrConst(type.Kind == IrTypeKind.Map ? "{" : "[")),
        new IrDeclare(first, new IrConst(IrType.Bool, 1)),
        new IrForEachCollection(Local(parameters[0]), EnumerationMode.Checked, element, value, new IrBlock([
          new IrIf(Not(Local(first)), new IrBlock([new IrAssign(text, Concat(Local(text), new IrStrConst(", ")))]), null),
          new IrAssign(first, new IrConst(IrType.Bool, 0)),
          new IrAssign(text, Concat(Local(text), part))
        ])),
        new IrReturn(Concat(Local(text), new IrStrConst(type.Kind == IrTypeKind.Map ? "}" : "]")))
      ];
    });
    return new IrCall(name, IrType.String, [collection]);
  }

  /// <summary>A new list or set of the elements of a list or a set, in their order: <c>toList()</c>, <c>toSet()</c>, <c>ArrayList(c)</c>.</summary>
  private IrExpr Copy(IrExpr source, IrType target, int capacity = 16) {
    // A set in the JVM's order is made of an initial capacity (#2777).
    var java = target.Order == MapOrder.JavaHash;
    IReadOnlyList<IrLocal> locals = [new IrLocal("source", source.Type), .. java ? (IrLocal[])[new IrLocal("capacity", IrType.I32)] : []];
    var name = this.Helper($"copy {source.Type} {target}", target, locals, parameters => {
      var copy = new IrLocal("copy", target);
      var element = new IrLocal("element", source.Type.Element!);
      var add = target.IsList ? IrCollectionOp.ListAdd : IrCollectionOp.SetAdd;
      return [
        new IrDeclare(copy, new IrCollection(target.IsList ? IrCollectionOp.ListNew : IrCollectionOp.SetNew, target, java ? [Local(parameters[1])] : [])),
        new IrForEachCollection(Local(parameters[0]), EnumerationMode.Checked, element, null,
          new IrBlock([new IrExprStmt(new IrCollection(add, target.IsList ? IrType.Void : IrType.Bool, [Local(copy), Local(element)]))])),
        new IrReturn(Local(copy))
      ];
    });
    return new IrCall(name, target, [source, .. java ? (IrExpr[])[Integer(capacity)] : []]);
  }

  /// <summary>Whether the files write <c>LinkedHashSet</c> or <c>linkedSetOf</c>, without which no expression is of that type.</summary>
  public bool NamesLinkedHashSet { get; init; }

  /// <summary>
  /// Whether an expression is a call of the library that makes a new collection and gives it as a <c>List</c> or a <c>Set</c>,
  /// so surely no <c>LinkedHashSet</c>: the IR has one type for every set in the order of insertion.
  /// </summary>
  private static bool IsMadeByTheLibrary(KExpression? made) {
    var maker = made is KCall { Callee: var callee } ? callee switch { KName name => name.Name, KMember member => member.Name, _ => null } : null;
    return maker is not (null or "linkedSetOf") && _freshCollections.Contains(maker);
  }

  /// <summary>
  /// <c>xs.reversed()</c> of a list or a set (#4370): a new list of the elements in the reverse order of
  /// iteration, a list read from its last index down, a set through a list of its elements.
  /// </summary>
  private IrExpr Reversed(IrExpr source, KCall call) {
    // LinkedHashSet has a reversed() of its own since JDK 21, a view of the set, which Kotlin calls instead of the library's.
    if (!source.Type.IsList && this.NamesLinkedHashSet && !IsMadeByTheLibrary((call.Callee as KMember)?.Receiver))
      throw Refuse(KotlinFrontend.Memory, call, "reversed() of a set that may be a LinkedHashSet is outside the imported subset: the JDK gives a view that follows the set; copy the elements first, s.toList().reversed()");

    var target = IrType.List(source.Type.Element!);
    var list = source.Type.IsList ? source : this.Copy(source, target);
    var name = this.Helper($"reversed {target}", target, [new IrLocal("source", target)], parameters => {
      var made = new IrLocal("made", target);
      var index = new IrLocal("index", IrType.I32);
      var items = Local(parameters[0]);
      return [
        new IrDeclare(made, new IrCollection(IrCollectionOp.ListNew, target, [])),
        new IrDeclare(index, new IrBinary(IrBinaryOp.Subtract, Count(items), Integer(1))),
        new IrFor(new IrBinary(IrBinaryOp.GreaterOrEqual, Local(index), Integer(0)),
          new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(made), Get(items, Local(index))]))]),
          new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Subtract, Local(index), Integer(1)))])),
        new IrReturn(Local(made))
      ];
    });
    return new IrCall(name, target, [list]);
  }

  /// <summary>
  /// <c>xs.chunked(size)</c> of a list or a set (#4136): a new list of lists of <c>size</c> elements in the order of
  /// <c>xs</c>, the last one holding what remains, each a copy. A size of 0 or less throws the library's
  /// <c>IllegalArgumentException</c> before any element is read.
  /// </summary>
  private IrExpr Chunked(IrExpr receiver, IrExpr size, KCall call) {
    var chunk = IrType.List(receiver.Type.Element!);
    var result = IrType.List(chunk);
    var name = this.Helper($"chunked {receiver.Type}", result, [new IrLocal("source", receiver.Type), new IrLocal("size", IrType.I32)], parameters => {
      var chunks = new IrLocal("chunks", result);
      var current = new IrLocal("chunk", chunk);
      var element = new IrLocal("element", receiver.Type.Element!);
      var message = Concat(Concat(new IrStrConst("size "), this.Text(Local(parameters[1]), call)), new IrStrConst(" must be greater than zero."));
      IrStmt Add(IrLocal list, IrLocal item) => new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(list), Local(item)]));
      return [
        new IrIf(new IrBinary(IrBinaryOp.LessOrEqual, Local(parameters[1]), Integer(0)), new IrBlock([new IrThrow(this.NewException(IrExceptionClass.ArgumentException, message))]), null),
        new IrDeclare(chunks, new IrCollection(IrCollectionOp.ListNew, result, [])),
        new IrDeclare(current, new IrCollection(IrCollectionOp.ListNew, chunk, [])),
        new IrForEachCollection(Local(parameters[0]), EnumerationMode.Checked, element, null, new IrBlock([
          new IrIf(new IrBinary(IrBinaryOp.Equal, Count(Local(current)), Local(parameters[1])), new IrBlock([
            Add(chunks, current),
            new IrAssign(current, new IrCollection(IrCollectionOp.ListNew, chunk, []))
          ]), null),
          Add(current, element)
        ])),
        new IrIf(new IrBinary(IrBinaryOp.Greater, Count(Local(current)), Integer(0)), new IrBlock([Add(chunks, current)]), null),
        new IrReturn(Local(chunks))
      ];
    });
    return new IrCall(name, result, [receiver, size]);
  }

  /// <summary>
  /// <c>xs.distinct()</c> of a list or a set (#3566): a new list of the first occurrence of each element, in order,
  /// compared as Kotlin's equals compares them - through a set of the IR where its equality is Kotlin's, else by a
  /// search of the list made so far.
  /// </summary>
  private IrExpr Distinct(IrExpr source) {
    var element = source.Type.Element!;
    var target = IrType.List(element);
    if (this.IsPlainElement(element))
      return this.Copy(this.Copy(source, IrType.Set(element, MapOrder.Insertion)), target);

    var made = new IrLocal("made", target);
    var name = this.Helper($"distinct {source.Type}", target, [new IrLocal("source", source.Type)], parameters => {
      var item = new IrLocal("element", element);
      var seen = new IrBinary(IrBinaryOp.Less, this.IndexOf(Local(made), Local(item)), Integer(0));
      return [
        new IrDeclare(made, new IrCollection(IrCollectionOp.ListNew, target, [])),
        new IrForEachCollection(Local(parameters[0]), EnumerationMode.Checked, item, null,
          new IrBlock([new IrIf(seen, new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(made), Local(item)]))]), null)])),
        new IrReturn(Local(made))
      ];
    });
    return new IrCall(name, target, [source]);
  }

  /// <summary>
  /// <c>list.addAll(xs)</c> and <c>set.addAll(xs)</c> of a list or a set of the same elements: each element added in the
  /// order of <c>xs</c>; whether the receiver changed. A list's own elements, added to it, are those it had before.
  /// </summary>
  private IrExpr AddAll(IrExpr target, IrExpr source, KExpression at) {
    if (source.Type.IsMap() || !source.Type.IsCollection || source.Type.Element != target.Type.Element)
      throw Refuse(KotlinFrontend.Memory, at, $"addAll of {this.An(source)} to {this.An(target)} is outside the imported subset: it takes a list or a set of the same elements");

    var name = this.Helper($"addAll {target.Type} {source.Type}", IrType.Bool, [new IrLocal("target", target.Type), new IrLocal("source", source.Type)], parameters => {
      var element = target.Type.Element!;
      var changed = new IrLocal("changed", IrType.Bool);
      IrStmt Add(IrExpr value) => target.Type.IsList
        ? new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(parameters[0]), value]))
        : new IrIf(new IrCollection(IrCollectionOp.SetAdd, IrType.Bool, [Local(parameters[0]), value]), new IrBlock([new IrAssign(changed, new IrConst(IrType.Bool, 1))]), null);
      List<IrStmt> body = [new IrDeclare(changed, target.Type.IsList ? new IrBinary(IrBinaryOp.NotEqual, Count(Local(parameters[1])), Integer(0)) : new IrConst(IrType.Bool, 0))];
      if (source.Type.IsList) {
        var (count, index) = (new IrLocal("count", IrType.I32), new IrLocal("index", IrType.I32));
        body.Add(new IrDeclare(count, Count(Local(parameters[1]))));
        body.Add(new IrDeclare(index, Integer(0)));
        body.Add(new IrFor(new IrBinary(IrBinaryOp.Less, Local(index), Local(count)), new IrBlock([Add(Get(Local(parameters[1]), Local(index)))]),
          new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, Local(index), Integer(1)))])));
      } else {
        var item = new IrLocal("element", element);
        body.Add(new IrForEachCollection(Local(parameters[1]), EnumerationMode.Checked, item, null, new IrBlock([Add(Local(item))])));
      }

      body.Add(new IrReturn(Local(changed)));
      return body;
    });
    return new IrCall(name, IrType.Bool, [target, source]);
  }

  /// <summary><c>map.putAll(other)</c> of a map of the same keys and values: each entry put in the order of <c>other</c>.</summary>
  private IrExpr PutAll(IrExpr target, IrExpr source, KExpression at) {
    if (source.Type != target.Type)
      throw Refuse(KotlinFrontend.Memory, at, $"putAll of {this.An(source)} to {this.An(target)} is outside the imported subset: it takes a map of the same keys and values");

    var name = this.Helper($"putAll {target.Type}", IrType.Void, [new IrLocal("target", target.Type), new IrLocal("source", source.Type)], parameters => {
      var (key, value) = (new IrLocal("key", target.Type.Key!), new IrLocal("value", target.Type.Element!));
      return [
        new IrForEachCollection(Local(parameters[1]), EnumerationMode.Checked, key, value,
          new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [Local(parameters[0]), Local(key), Local(value)]))]))
      ];
    });
    return new IrCall(name, IrType.Void, [target, source]);
  }

  /// <summary>A new map of the keys and the values of two lists, in order, a later key replacing the value of an equal earlier one: <c>mapOf(k to v, …)</c>.</summary>
  private IrExpr MapOf(IrType type, IReadOnlyList<IrExpr> keys, IReadOnlyList<IrExpr> values) {
    if (type.Key!.IsOptional)
      return this.Filled(type, keys, values);

    var (keyList, valueList) = (IrType.List(type.Key!), IrType.List(type.Element!));
    // A map in the JVM's order is made of the capacity hashMapOf gives its entries (#2777).
    var java = type.Order == MapOrder.JavaHash;
    IReadOnlyList<IrLocal> locals = [new IrLocal("keys", keyList), new IrLocal("values", valueList), .. java ? (IrLocal[])[new IrLocal("capacity", IrType.I32)] : []];
    var name = this.Helper($"map {type}", type, locals, parameters => {
      var map = new IrLocal("map", type);
      var index = new IrLocal("index", IrType.I32);
      return [
        new IrDeclare(map, new IrCollection(IrCollectionOp.MapNew, type, java ? [Local(parameters[2])] : [])),
        new IrDeclare(index, Integer(0)),
        new IrFor(new IrBinary(IrBinaryOp.Less, Local(index), Count(Local(parameters[0]))),
          new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [Local(map), Get(Local(parameters[0]), Local(index)), Get(Local(parameters[1]), Local(index))]))]),
          new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, Local(index), Integer(1)))])),
        new IrReturn(Local(map))
      ];
    });
    return new IrCall(name, type, [ListOf(keyList, keys), ListOf(valueList, values), .. java ? (IrExpr[])[Integer(JavaCapacity(keys.Count))] : []]);
  }

  /// <summary>
  /// A new map or set of nullable keys (#4345), which no list of the IR holds: a function of the number of the keys takes each,
  /// followed by its value, and puts them in order.
  /// </summary>
  private IrExpr Filled(IrType type, IReadOnlyList<IrExpr> keys, IReadOnlyList<IrExpr>? values) {
    var locals = keys.SelectMany((_, index) => values is null ? [new IrLocal($"key{index}", type.Element!)]
      : (IrLocal[])[new IrLocal($"key{index}", type.Key!), new IrLocal($"value{index}", type.Element!)]).ToList();
    var step = values is null ? 1 : 2;
    var name = this.Helper($"filled {type} {keys.Count}", type, locals, parameters => {
      var made = new IrLocal("made", type);
      return [
        new IrDeclare(made, new IrCollection(values is null ? IrCollectionOp.SetNew : IrCollectionOp.MapNew, type, type.Order == MapOrder.JavaHash ? [Integer(JavaCapacity(keys.Count))] : [])),
        .. Enumerable.Range(0, keys.Count).Select(index => new IrExprStmt(values is null
          ? new IrCollection(IrCollectionOp.SetAdd, IrType.Bool, [Local(made), Local(parameters[index])])
          : new IrCollection(IrCollectionOp.MapPut, IrType.Void, [Local(made), Local(parameters[step * index]), Local(parameters[step * index + 1])]))),
        new IrReturn(Local(made))
      ];
    });
    return new IrCall(name, type, [.. keys.SelectMany((key, index) => values is null ? [key] : (IrExpr[])[key, values[index]])]);
  }

  /// <summary>
  /// The initial capacity Kotlin gives a <c>HashMap</c> or <c>HashSet</c> made of a number of
  /// elements (<c>hashMapOf</c>, <c>hashSetOf</c>): its <c>mapCapacity</c>, one more below three, else
  /// the count over three quarters, plus one, in single precision.
  /// </summary>
  private static int JavaCapacity(int count) => count < 3 ? count + 1 : count < 1 << 30 ? (int)(count / 0.75f + 1.0f) : int.MaxValue;

  /// <summary>
  /// The order of a <c>HashMap</c> or <c>HashSet</c> whose order the program may read (#2777): the
  /// JVM's for keys with a Java hash the IR has (strings, truth values, integers); the order of
  /// insertion for keys hashed by their identity - an enum entry, an instance of a class that is no
  /// data class, pair or triple and does not override <c>hashCode</c> - whose hashes differ from run to run of the JVM, so that every
  /// order is one the JVM may give, which the caveat <see cref="KotlinFrontend.IdentityHashOrder"/> of
  /// the module says; any other key is refused.
  /// </summary>
  private MapOrder HashOrder(IrType key, string name, KNode at) {
    if (this._declaredKeys is not null && this.DataClassOf(key.Underlying ?? key) is not null)
      this._declaredOrders.Add((key, name, at));

    if (this.HasJavaHash(key))
      return MapOrder.JavaHash;

    if (!key.IsEnum && !(key.ClassType is { } owner && this.IdentityHashed(key, owner)))
      throw Refuse(KotlinFrontend.Type, at, $"a {name} of keys of the type {this.Spelled(key)} enumerates in the order of their hashCode, which the translated code does not keep: a LinkedHash{(name.Contains("Map") ? "Map" : "Set")} keeps the order of insertion");

    // The order of insertion is one the JVM allows, not one it reproduces: the module says so.
    this._identityHashOrder = true;
    return MapOrder.Insertion;
  }

  /// <summary>
  /// Whether a key has the Java hash of <see cref="MapOrder.JavaHash"/> while the bodies are lowered, before the classes have
  /// their values: a type of <see cref="IrCollections.HasJavaHash(IrType)"/>, or a data class, a pair or a triple without an
  /// <c>equals</c> or <c>hashCode</c> of its own each of whose properties has one (#2817, <see cref="HasJavaPropertyHash"/>), so that its equality's fields are all its
  /// properties, from which the IR computes the hash Kotlin's generated <c>hashCode</c> does.
  /// </summary>
  /// <remarks>While the declarations are read, before the classes have their properties, every data class is taken to have one; <see cref="HashOrder"/> checks it once they do.</remarks>
  private bool HasJavaHash(IrType key) => key.IsOptional ? this.HasJavaHash(key.Underlying!)
    : this._declaredKeys is not null && this.DataClassOf(key) is not null || this.HasJavaHash(key, []);

  private bool HasJavaHash(IrType key, HashSet<Container> within) {
    if (!key.IsObject)
      return IrCollections.HasJavaHash(key);

    if (key.IsOptional || this.DataClassOf(key) is not { Class.Constructor: { } properties } data || this.HasOwnEquality(key) || !within.Add(data))
      return false;

    try {
      return properties.All(property => data.Members.TryGetValue(property.Name, out var member) && member.Field is { } field && this.HasJavaPropertyHash(field, within));
    } finally {
      within.Remove(data);
    }
  }

  /// <summary>
  /// Whether a property of a key has a Java hash: a type of <see cref="IrCollections.HasJavaFieldHash(IrType)"/> - a
  /// <c>Double</c>, a <c>Float</c>, a <c>Char</c> and a nullable one besides the key types - or a data class, a pair or a triple
  /// of <see cref="HasJavaHash(IrType)"/>, nullable or not. A <c>UShort</c> has none here, as no unsigned number has: the IR
  /// holds it as it does a <c>Char</c>, whose hash is its code, and Kotlin hashes it as the <c>Short</c> of its bits.
  /// </summary>
  private bool HasJavaPropertyHash(IrField property, HashSet<Container> within) {
    var present = property.Type.IsOptional ? property.Type.Underlying! : property.Type;
    return present.IsObject ? this.HasJavaHash(present, within)
      : (present != IrType.U16 || !this.NamesUShort || this._charFields.Contains(property)) && IrCollections.HasJavaFieldHash(property.Type);
  }

  /// <summary>Whether instances of a class are hashed by their identity: no data class, pair or triple, nor a class above one, and no class of its hierarchy overrides <c>hashCode</c>.</summary>
  private bool IdentityHashed(IrType key, IrClassType owner)
    => this.DataClassOf(key) is null && !this.IsAboveDataClass(key) && !(this.ContainerOf(key) is { } container && this.IsTuple(container))
      && !Hierarchy(owner).Any(type => type.Methods.Any(method => method.Name == "hashCode"));

  private static IEnumerable<IrClassType> Hierarchy(IrClassType type) {
    for (IrClassType? current = type; current is not null; current = current.Base)
      yield return current;
  }

  private static IrExpr ListOf(IrType type, IReadOnlyList<IrExpr> elements)
    => elements.Count == 0 ? new IrCollection(IrCollectionOp.ListNew, type, []) : new IrCollection(IrCollectionOp.ListOf, type, elements);

  /// <summary>
  /// The first index of an element equal to a value as Kotlin's equals says, or -1: the IR's own
  /// search where its equality is Kotlin's, else a loop that compares by <see cref="Same"/>.
  /// </summary>
  private IrExpr IndexOf(IrExpr list, IrExpr value) {
    var element = list.Type.Element!;
    if (this.IsPlainElement(element))
      return new IrCollection(IrCollectionOp.ListIndexOfEquals, IrType.I32, [list, value]);

    var name = this.Helper($"indexOf {list.Type}", IrType.I32, [new IrLocal("list", list.Type), new IrLocal("value", element)], parameters => {
      var index = new IrLocal("index", IrType.I32);
      return [
        new IrDeclare(index, Integer(0)),
        new IrFor(new IrBinary(IrBinaryOp.Less, Local(index), Count(Local(parameters[0]))),
          new IrBlock([new IrIf(this.Same(Get(Local(parameters[0]), Local(index)), Local(parameters[1]), element), new IrBlock([new IrReturn(Local(index))]), null)]),
          new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, Local(index), Integer(1)))])),
        new IrReturn(Integer(-1))
      ];
    });
    return new IrCall(name, IrType.I32, [list, value]);
  }

  /// <summary><c>value in collection</c>: an element of a list or a set, a key of a map.</summary>
  private IrExpr CollectionContains(IrExpr collection, IrExpr value, KNode at) {
    var key = collection.Type.Key ?? collection.Type.Element!;
    value = this.Coerce(this.ValueFor(value, key), key, at);
    return collection.Type.Kind switch {
      IrTypeKind.List => new IrBinary(IrBinaryOp.GreaterOrEqual, this.IndexOf(collection, value), Integer(0)),
      IrTypeKind.Set => new IrCollection(IrCollectionOp.SetContains, IrType.Bool, [collection, value]),
      _ => new IrCollection(IrCollectionOp.MapContainsKey, IrType.Bool, [collection, value])
    };
  }

  /// <summary><c>map[key]</c>: the value of the key, or <c>null</c> where it is absent.</summary>
  private IrExpr MapValue(IrExpr map, IrExpr key, KNode at) {
    var result = Nullable(map.Type.Element!, at);
    var name = this.Helper($"get {map.Type}", result, [new IrLocal("map", map.Type), new IrLocal("key", map.Type.Key!)], parameters => [
      new IrIf(new IrCollection(IrCollectionOp.MapContainsKey, IrType.Bool, [Local(parameters[0]), Local(parameters[1])]),
        new IrBlock([new IrReturn(new IrSome(new IrCollection(IrCollectionOp.MapGet, map.Type.Element!, [Local(parameters[0]), Local(parameters[1])])))]), null),
      new IrReturn(new IrNone(result))
    ]);
    return new IrCall(name, result, [map, this.Coerce(this.ValueFor(key, map.Type.Key!), map.Type.Key!, at)]);
  }

  /// <summary>
  /// <c>m.put(k, v)</c> and <c>m.remove(k)</c> as values (#2775): the value the key held before, as
  /// <c>V?</c>, <c>null</c> where it held none, read before the store or the removal.
  /// </summary>
  private IrExpr Previous(string member, IrExpr map, IReadOnlyList<IrExpr> operands, KNode at) {
    var type = map.Type;
    var result = Nullable(type.Element!, at);
    IReadOnlyList<IrLocal> locals = [new IrLocal("map", type), new IrLocal("key", type.Key!), .. member != "remove" ? (IrLocal[])[new IrLocal("value", type.Element!)] : []];
    var name = this.Helper($"{member} {type}", result, locals, parameters => {
      var previous = new IrLocal("previous", result);
      IrExpr change = member != "remove"
        ? new IrCollection(IrCollectionOp.MapPut, IrType.Void, [Local(parameters[0]), Local(parameters[1]), Local(parameters[2])])
        : new IrCollection(IrCollectionOp.MapRemove, IrType.Bool, [Local(parameters[0]), Local(parameters[1])]);
      // putIfAbsent stores where no value is, or null is, as the JDK's Map.putIfAbsent does (#3986).
      IrStmt changed = member == "putIfAbsent" ? new IrIf(new IrIsNone(Local(previous)), new IrBlock([new IrExprStmt(change)]), null) : new IrExprStmt(change);
      return [
        new IrDeclare(previous, new IrConditional(new IrCollection(IrCollectionOp.MapContainsKey, IrType.Bool, [Local(parameters[0]), Local(parameters[1])]),
          AsNullable(new IrCollection(IrCollectionOp.MapGet, type.Element!, [Local(parameters[0]), Local(parameters[1])]), result), new IrNone(result))),
        changed,
        new IrReturn(Local(previous))
      ];
    });
    return new IrCall(name, result, [map, .. operands]);
  }

  #endregion

  #region Construction

  /// <summary>The type of the elements a construction makes - of the keys of a map, or of its values for the argument 1 - as its type arguments say, else the expected collection's.</summary>
  private IrType? ElementWanted(KCall call, IrType? expected, IrTypeKind kind, int argument = 0) {
    if (call.TypeArguments.Count > argument) {
      var written = call.TypeArguments[argument];
      if (Unqualified(written.Name) == "Char")
        this.RequireChars(written);

      return this.TypeOf(written);
    }

    var wanted = expected?.IsOptional == true ? expected.Underlying : expected;
    if (wanted?.Kind != kind)
      return null;

    return kind == IrTypeKind.Map && argument == 0 ? wanted.Key : wanted.Element;
  }

  /// <summary>The elements of a construction, each of the element type: the expected one, else the first element's.</summary>
  private (List<IrExpr> Values, IrType? Element) Elements(IEnumerable<KExpression> arguments, IrType? element) {
    var lowered = new List<(IrExpr Value, KExpression Argument)>();
    foreach (var argument in arguments) {
      if (argument is KNamedArgument)
        throw Refuse(KotlinFrontend.Function, argument, "a named argument of a collection's construction is outside the imported subset");

      var value = this.Expression(argument, element ?? lowered.FirstOrDefault().Value?.Type);
      if (this.IsChar(value))
        this.RequireChars(argument);

      lowered.Add((value, argument));
    }

    // Objects of several classes have the first supertype of the first that all of them are of.
    element ??= lowered.Count == 0 ? null : this.CommonType([.. lowered.Select(pair => pair.Value.Type)]);
    return ([.. lowered.Select(pair => this.Coerce(pair.Value, element!, pair.Argument))], element);
  }

  /// <summary>
  /// A construction of a collection or a pair of the standard library: <c>listOf</c>,
  /// <c>mutableListOf</c>, <c>emptyList</c>, <c>ArrayList()</c>, the same of sets and maps, <c>Pair</c>
  /// and <c>Triple</c>; <see langword="null"/> for any other function.
  /// </summary>
  private IrExpr? LibraryCall(string name, KCall call, IrType? expected) {
    var arguments = call.Arguments;
    switch (name) {
      case "listOf" or "mutableListOf" or "arrayListOf" or "emptyList" when name != "emptyList" || arguments.Count == 0: {
        var (values, element) = this.Elements(arguments, this.ElementWanted(call, expected, IrTypeKind.List));
        var type = this.Checked(IrType.List(element ?? throw this.Unknown(call, "list")), call);
        return ListOf(type, values);
      }
      case "listOfNotNull" when call.Trailing is null:
        return this.ListOfNotNull(call, expected);
      case "setOf" or "mutableSetOf" or "linkedSetOf" or "emptySet" when name != "emptySet" || arguments.Count == 0:
        return this.SetLiteral(call, expected, _ => MapOrder.Insertion);
      case "mapOf" or "mutableMapOf" or "linkedMapOf" or "emptyMap" when name != "emptyMap" || arguments.Count == 0:
        return this.MapLiteral(name, call, expected, _ => MapOrder.Insertion);
      case ConcurrentMap when this.ImportsConcurrentMap():
        return this.ConcurrentConstruction(call, expected);
      // One whose order nothing reads is an insertion-ordered one (#2727).
      case "HashMap" or "HashSet" or "hashMapOf" or "hashSetOf" when this._unorderedHashes.Contains(call):
        return this.LibraryCall(name switch { "HashMap" => "LinkedHashMap", "HashSet" => "LinkedHashSet", "hashMapOf" => "mutableMapOf", _ => "mutableSetOf" }, call, expected);
      // Any other keeps the JVM's order (#2777).
      case "hashMapOf" or "hashSetOf":
        return this.HashOf(name, call, expected);
      case "HashMap" or "HashSet":
        return this.HashConstruction(name, call, expected);
      // An ArrayDeque is a MutableList whose ends are cheap: the IR's list (#2837).
      case "ArrayList" or "ArrayDeque" or "LinkedHashSet" or "LinkedHashMap" when arguments.Count <= 1: {
        var kind = name switch { "ArrayList" or "ArrayDeque" => IrTypeKind.List, "LinkedHashMap" => IrTypeKind.Map, _ => IrTypeKind.Set };
        var element = this.ElementWanted(call, expected, kind);
        if (arguments.Count == 1) {
          var source = this.Value(this.Expression(arguments[0], null));
          if (source.Type.IsCollection && kind != IrTypeKind.Map && !source.Type.IsMap()) {
            element ??= source.Type.Element!;
            return this.Copy(source, this.Checked(kind == IrTypeKind.List ? IrType.List(element) : IrType.Set(element, MapOrder.Insertion), call));
          }

          if (source is not IrConst { Type.IsInteger: true })
            throw Refuse(KotlinFrontend.Function, call, $"{name} of {this.An(source)} is outside the imported subset: a capacity is a constant here");
        }

        var type = kind switch {
          IrTypeKind.List => IrType.List(element ?? throw this.Unknown(call, "list")),
          IrTypeKind.Set => IrType.Set(element ?? throw this.Unknown(call, "set"), MapOrder.Insertion),
          _ => IrType.Map(element ?? throw this.Unknown(call, "map"), this.ElementWanted(call, expected, IrTypeKind.Map, 1) ?? throw this.Unknown(call, "map"), MapOrder.Insertion)
        };
        return new IrCollection(kind switch { IrTypeKind.List => IrCollectionOp.ListNew, IrTypeKind.Set => IrCollectionOp.SetNew, _ => IrCollectionOp.MapNew }, this.Checked(type, call), []);
      }
      case "Pair" when arguments.Count == 2:
      case "Triple" when arguments.Count == 3:
        return this.NewTuple(arguments, expected, call);
      default:
        return null;
    }
  }

  /// <summary>
  /// <c>listOfNotNull(a, b, …)</c> (#2833): a new list of the arguments that are not null, in order. Each
  /// argument is evaluated once, in order, before the list is made; a <c>null</c> literal adds nothing.
  /// </summary>
  private IrExpr ListOfNotNull(KCall call, IrType? expected) {
    var wanted = this.ElementWanted(call, expected, IrTypeKind.List);
    var values = new List<(IrExpr Value, KExpression Argument)>();
    foreach (var argument in call.Arguments) {
      if (argument is KNamedArgument or KSpread)
        throw Refuse(KotlinFrontend.Function, argument, "a named or spread argument of listOfNotNull is outside the imported subset");

      if (argument is KNull)
        continue;

      var value = this.Expression(argument, wanted is null ? null : IrType.Optional(wanted));
      if (this.IsChar(value))
        this.RequireChars(argument);

      if (value is not (IrConst or IrStrConst)) {
        var held = this.NewLocal("element", value.Type);
        this._pending.Add(new IrDeclare(held, value));
        value = new IrLocalRef(held);
      }

      values.Add((value, argument));
    }

    var element = wanted ?? (values.Count == 0 ? null : this.CommonType([.. values.Select(pair => pair.Value.Type.IsOptional ? pair.Value.Type.Underlying! : pair.Value.Type)]));
    var known = element ?? throw this.Unknown(call, "list");
    var type = this.Checked(IrType.List(known), call);
    var list = this.NewLocal("present", type);
    this._pending.Add(new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, type, [])));
    foreach (var (value, argument) in values) {
      IrStmt Add(IrExpr item) => new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), this.Coerce(item, known, argument)]));
      this._pending.Add(value.Type.IsOptional
        ? new IrIf(new IrUnary(IrUnaryOp.LogicalNot, new IrIsNone(value)), new IrBlock([Add(new IrUnwrap(value) { IsTested = true })]), null)
        : Add(value));
    }

    return new IrLocalRef(list);
  }

  /// <summary>
  /// <c>hashMapOf(k to v, …)</c> and <c>hashSetOf(e, …)</c> whose order the program may read (#2777):
  /// the map or set of the order of their keys (<see cref="HashOrder"/>), of the initial capacity
  /// Kotlin gives the elements, which are put in order.
  /// </summary>
  private IrExpr HashOf(string name, KCall call, IrType? expected) => name == "hashMapOf"
    ? this.MapLiteral(name, call, expected, key => this.HashOrder(key, name, call))
    : this.SetLiteral(call, expected, key => this.HashOrder(key, name, call));

  /// <summary><c>setOf(e, …)</c> and the like: a set of the elements in order, of the order the type of its elements gives; one in the JVM's order of the capacity Kotlin gives them.</summary>
  private IrExpr SetLiteral(KCall call, IrType? expected, Func<IrType, MapOrder> order) {
    var (values, element) = this.Elements(call.Arguments, this.ElementWanted(call, expected, IrTypeKind.Set));
    var known = element ?? throw this.Unknown(call, "set");
    var type = this.Checked(IrType.Set(known, order(known)), call);
    var java = type.Order == MapOrder.JavaHash;
    return values.Count == 0 ? new IrCollection(IrCollectionOp.SetNew, type, java ? [Integer(16)] : [])
      : type.Element!.IsOptional ? this.Filled(type, values, null)
      : this.Copy(ListOf(IrType.List(type.Element!), values), type, JavaCapacity(values.Count));
  }

  /// <summary><c>mapOf(k to v, …)</c> and the like: a map of the entries in order, of the order the type of its keys gives.</summary>
  private IrExpr MapLiteral(string name, KCall call, IrType? expected, Func<IrType, MapOrder> order) {
    var entries = call.Arguments.Select(argument => argument switch {
      KBinary { Operator: "to" } pair => (pair.Left, pair.Right),
      KCall { Callee: KName { Name: "Pair" }, Arguments: [var key, var value] } => (key, value),
      _ => throw Refuse(KotlinFrontend.Function, argument, $"an entry of {name} other than 'key to value' is outside the imported subset")
    }).ToList();
    var (keys, keyType) = this.Elements(entries.Select(entry => entry.Item1), this.ElementWanted(call, expected, IrTypeKind.Map));
    var (values, valueType) = this.Elements(entries.Select(entry => entry.Item2), this.ElementWanted(call, expected, IrTypeKind.Map, 1));
    if (keyType is null || valueType is null)
      throw this.Unknown(call, "map");

    var type = this.Checked(IrType.Map(keyType, valueType, order(keyType)), call);
    if (keys.Count == 0)
      return new IrCollection(IrCollectionOp.MapNew, type, type.Order == MapOrder.JavaHash ? [Integer(16)] : []);

    return this.EntriesInterleave(entries) ? this.MapInOrder(type, keys, values) : this.MapOf(type, keys, values);
  }

  /// <summary>Whether the value of an entry and the key of a later one could tell which of them runs first.</summary>
  private bool EntriesInterleave(List<(KExpression Key, KExpression Value)> entries) {
    var keys = entries.Select((entry, index) => (entry.Key, Index: index)).Where(entry => !this.IsSettled(entry.Key)).ToList();
    return keys.Count > 0 && entries.Select((entry, index) => (entry.Value, Index: index)).Where(entry => !this.IsSettled(entry.Value))
      .Any(value => keys.Any(key => key.Index > value.Index && this.OrderMatters(value.Value, key.Key)));
  }

  /// <summary>A new map each entry of which is put as it is evaluated, the key and then the value (#4545), as <c>mapOf</c> evaluates its pairs.</summary>
  private IrExpr MapInOrder(IrType type, IReadOnlyList<IrExpr> keys, IReadOnlyList<IrExpr> values) {
    var map = this.NewLocal("map", type);
    this._pending.Add(new IrDeclare(map, new IrCollection(IrCollectionOp.MapNew, type, type.Order == MapOrder.JavaHash ? [Integer(JavaCapacity(keys.Count))] : [])));
    foreach (var (key, value) in keys.Zip(values))
      this._pending.Add(new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [Local(map), key, value])));

    return Local(map);
  }

  /// <summary>
  /// <c>HashMap()</c>, <c>HashSet()</c> and <c>HashMap(capacity)</c> whose order the program may read
  /// (#2777): the map or set of the order of their keys, of the initial capacity given, 16 without one.
  /// A copy of a collection is refused.
  /// </summary>
  private IrExpr HashConstruction(string name, KCall call, IrType? expected) {
    var map = name == "HashMap";
    var kind = map ? IrTypeKind.Map : IrTypeKind.Set;
    IrExpr capacity = Integer(16);
    if (call.Arguments.Count > 1)
      throw Refuse(KotlinFrontend.Function, call, $"{name} with a load factor is outside the imported subset");

    if (call.Arguments.Count == 1) {
      capacity = this.Value(this.Expression(call.Arguments[0], IrType.I32));
      if (capacity.Type != IrType.I32)
        throw Refuse(KotlinFrontend.Function, call, $"{name} of {this.An(capacity)} is outside the imported subset: a copy keeps the order of its source, which the JVM's table does not");
    }

    var key = this.ElementWanted(call, expected, kind) ?? throw this.Unknown(call, map ? "map" : "set");
    var order = this.HashOrder(key, name, call);
    var type = this.Checked(map ? IrType.Map(key, this.ElementWanted(call, expected, kind, 1) ?? throw this.Unknown(call, "map"), order) : IrType.Set(key, order), call);
    return new IrCollection(map ? IrCollectionOp.MapNew : IrCollectionOp.SetNew, type, order == MapOrder.JavaHash ? [capacity] : []);
  }

  /// <summary>Whether <c>ConcurrentHashMap</c> stands for the one of <c>java.util.concurrent</c>: imported by its name or with the package, and no class of the program of the name.</summary>
  private bool ImportsConcurrentMap()
    => this._imports.Any(import => import is "java.util.concurrent." + ConcurrentMap or "java.util.concurrent.*") && this.TypeNamed(ConcurrentMap) is null;

  /// <summary>
  /// Refuses <c>ConcurrentHashMap</c> where the file declares it and imports the JDK's by its name: kotlinc
  /// takes the import where the arguments fit it, and the file's own where they do not. The file's own
  /// wins over a star import.
  /// </summary>
  private void CheckConcurrentMapOfTheFile(KNode at) {
    if (this._declaresConcurrentMap && this._imports.Contains("java.util.concurrent." + ConcurrentMap))
      throw Refuse(KotlinFrontend.Function, at, "'ConcurrentHashMap' names both the imported java.util.concurrent.ConcurrentHashMap and a declaration of the file, which is outside the imported subset; java.util.concurrent.ConcurrentHashMap by its full name is in it");
  }

  /// <summary>
  /// <c>ConcurrentHashMap&lt;K, V&gt;()</c> (#3986): an insertion-ordered map where nothing reads its
  /// order, as single-threaded code sees it; one whose order is read, one of nullable keys or values,
  /// which the JDK throws for, and one whose name meets <c>in</c> or <c>contains</c> are refused.
  /// </summary>
  private IrExpr ConcurrentConstruction(KCall call, IrType? expected) {
    if (this._concurrentContains.Contains(call))
      throw Refuse(KotlinFrontend.Function, call, "'in' and 'contains' of a ConcurrentHashMap mean containsValue (KT-18053), which the imported subset does not take: call containsKey or containsValue");

    if (this._concurrentGetOrPut.Contains(call))
      throw Refuse(KotlinFrontend.Function, call, "getOrPut of a ConcurrentHashMap, which keeps what its lambda stored under the key, is outside the imported subset: call putIfAbsent");

    if (call.Arguments.Count > 0 || call.Trailing is not null)
      throw Refuse(KotlinFrontend.Function, call, "a ConcurrentHashMap of a capacity or a copy is outside the imported subset");

    // The types, not their spelling: the type parameter of a class may stand for a nullable one.
    if (call.TypeArguments.Any(argument => this.TypeOf(argument).IsOptional))
      throw ConcurrentNullRefused(call);

    return this._unorderedHashes.Contains(call)
      ? this.LibraryCall("LinkedHashMap", call, expected)!
      : throw ConcurrentOrderRefused(call);
  }

  /// <summary>The type <c>ConcurrentHashMap&lt;K, V&gt;</c>: that of an insertion-ordered map where nothing reads its order, else refused.</summary>
  private IrType ConcurrentMapType(KTypeRef type, IrType key, IrType value)
    => key.IsOptional || value.IsOptional ? throw ConcurrentNullRefused(type)
      : this._unorderedHashes.Contains(type) ? IrType.Map(key, value, MapOrder.Insertion)
      : throw ConcurrentOrderRefused(type);

  private static KotlinRefusal ConcurrentNullRefused(KNode at)
    => Refuse(KotlinFrontend.Type, at, "a ConcurrentHashMap of nullable keys or values is outside the imported subset: the JDK throws a NullPointerException for null");

  private static KotlinRefusal ConcurrentOrderRefused(KNode at)
    => Refuse(KotlinFrontend.Memory, at, "a ConcurrentHashMap whose order the program reads is outside the imported subset: it enumerates in an order of its own; read and write single entries only");

  private KotlinRefusal Unknown(KNode at, string what)
    => Refuse(KotlinFrontend.Type, at, $"the type of the elements of an empty {what} is not known here: give the variable its type, or the call its type arguments");

  #endregion

  #region Members

  /// <summary>A property of a collection: <c>size</c>, <c>lastIndex</c> of a list.</summary>
  private IrExpr? CollectionProperty(IrExpr receiver, KMember member) => member.Name switch {
    "size" => Count(receiver),
    "lastIndex" when receiver.Type.IsList => new IrBinary(IrBinaryOp.Subtract, Count(receiver), Integer(1)),
    "keys" or "values" or "entries" when receiver.Type.Kind == IrTypeKind.Map && this._readViews.Contains(member) => this.MapPart(member.Name, receiver, member),
    "indices" when receiver.Type.Kind is IrTypeKind.List or IrTypeKind.Set => this.Indices(Count(receiver), member),
    "keys" or "values" or "entries" when receiver.Type.Kind == IrTypeKind.Map
      => throw Refuse(KotlinFrontend.Memory, member, $"the {member.Name} of a map outside a for loop over them and outside a call that reads them are outside the imported subset"),
    _ => null
  };

  /// <summary>
  /// The views <c>m.keys</c>, <c>m.values</c> (#2797) and <c>m.entries</c> (#4243) that are the receiver of a call reading them, which
  /// the call reads at once and nothing else holds: a new list of the keys, the values or the entries in the map's order is the same to it.
  /// </summary>
  private readonly HashSet<KMember> _readViews = new(ReferenceEqualityComparer.Instance);

  /// <summary>The members of a collection that change it, or give a view or an iterator of it, through which a change reaches the map; the receiver of one stays a view.</summary>
  private static readonly HashSet<string> _viewWriters = new(StringComparer.Ordinal) {
    "add", "addAll", "remove", "removeAll", "removeIf", "retainAll", "clear", "iterator", "asSequence", "asIterable"
  };

  /// <summary>Notes the view of a map a call's receiver is, where the call reads it (<see cref="_readViews"/>).</summary>
  private void NoteReadView(KMember call) {
    if (call.Receiver is KMember { Safe: false, Name: "keys" or "values" or "entries" } view && !_viewWriters.Contains(call.Name))
      this._readViews.Add(view);
  }

  /// <summary>
  /// <c>m + (k to v)</c> (#2799): a new map in the order of insertion of the map's entries in its order and
  /// then the pair, whose key keeps its place where the map has it, as the library's <c>LinkedHashMap</c> does.
  /// </summary>
  private IrExpr MapPlus(IrExpr map, IrExpr pair, Container tuple, KNode at) {
    var type = map.Type;
    var result = IrType.Map(type.Key!, type.Element!, MapOrder.Insertion);
    var name = this.Helper($"plus {type} {pair.Type}", result, [new IrLocal("map", type), new IrLocal("pair", pair.Type)], parameters => {
      var copy = new IrLocal("copy", result);
      var key = new IrLocal("key", type.Key!);
      var value = new IrLocal("value", type.Element!);
      IrExpr Part(int index, IrType wanted) => this.Coerce(new IrFieldLoad(Local(parameters[1]), tuple.Fields[index]), wanted, at);
      return [
        new IrDeclare(copy, new IrCollection(IrCollectionOp.MapNew, result, [])),
        new IrForEachCollection(Local(parameters[0]), EnumerationMode.Checked, key, value,
          new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [Local(copy), Local(key), Local(value)]))])),
        new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [Local(copy), Part(0, type.Key!), Part(1, type.Element!)])),
        new IrReturn(Local(copy))
      ];
    });
    return new IrCall(name, result, [map, pair]);
  }

  /// <summary>
  /// <c>xs + x</c> and <c>xs + ys</c> of a list or a set (#2841): a new list, or a new set in the order of
  /// insertion as the library's <c>LinkedHashSet</c> keeps it, of the receiver's elements in its order and
  /// then the element or the elements of the collection on the right. A list or a set on the right is
  /// its elements, as Kotlin's overloads choose, so one of another element type is refused.
  /// </summary>
  private IrExpr CollectionPlus(IrExpr left, IrExpr right, KNode at) {
    var (type, element) = (left.Type, left.Type.Element!);
    var result = type.IsList ? IrType.List(element) : IrType.Set(element, MapOrder.Insertion);
    var many = right.Type.IsList || right.Type.Kind == IrTypeKind.Set;
    // Kotlin takes the elements of any list or set on the right, of the element type or not; those of another type would make a List<Any>.
    if (many && right.Type.Element != element)
      throw Refuse(KotlinFrontend.Type, at, $"the operator '+' of {this.An(type)} and {this.An(right)}, which Kotlin makes a collection of their common supertype, is outside the imported subset");

    var operand = many ? right : this.Coerce(right, element, at);
    var add = type.IsList ? IrCollectionOp.ListAdd : IrCollectionOp.SetAdd;
    var name = this.Helper($"plus {type} {operand.Type}", result, [new IrLocal("left", type), new IrLocal("right", operand.Type)], parameters => {
      var copy = new IrLocal("copy", result);
      var item = new IrLocal("item", element);
      IrStmt Add(IrExpr value) => new IrExprStmt(new IrCollection(add, type.IsList ? IrType.Void : IrType.Bool, [Local(copy), value]));
      return [
        new IrDeclare(copy, this.Copy(Local(parameters[0]), result)),
        many ? new IrForEachCollection(Local(parameters[1]), EnumerationMode.Checked, item, null, new IrBlock([Add(Local(item))])) : Add(Local(parameters[1])),
        new IrReturn(Local(copy))
      ];
    });
    return new IrCall(name, result, [left, operand]);
  }

  /// <summary>
  /// <c>xs - x</c> and <c>xs - ys</c> of a list or a set (#4782): a new list, or a new set in the order of insertion,
  /// of the receiver's elements in its order without the first one equal to the element on the right, or without every
  /// one the collection on the right holds. A list or a set on the right is its elements, as for <see cref="CollectionPlus"/>.
  /// </summary>
  private IrExpr CollectionMinus(IrExpr left, IrExpr right, KNode at) {
    var (type, element) = (left.Type, left.Type.Element!);
    var result = type.IsList ? IrType.List(element) : IrType.Set(element, MapOrder.Insertion);
    var many = right.Type.IsList || right.Type.Kind == IrTypeKind.Set;
    if (right.Type.IsArray || many && right.Type.Element != element)
      throw Refuse(KotlinFrontend.Type, at, $"the operator '-' of {this.An(type)} and {this.An(right)} is outside the imported subset: it takes an element, or a list or a set of the same elements");

    var operand = many ? right : this.Coerce(right, element, at);
    var name = this.Helper($"minus {type} {operand.Type}", result, [new IrLocal("left", type), new IrLocal("right", operand.Type)], parameters => {
      var (source, removed) = (Local(parameters[0]), Local(parameters[1]));
      var rest = new IrLocal("rest", result);
      if (!many) {
        // The element: dropped from a copy, a list's first one that is equal.
        var found = new IrLocal("found", IrType.I32);
        return [
          new IrDeclare(rest, this.Copy(source, result)),
          .. type.IsList
            ? (IrStmt[])[
              new IrDeclare(found, this.IndexOf(source, removed)),
              new IrIf(new IrBinary(IrBinaryOp.GreaterOrEqual, Local(found), Integer(0)),
                new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.ListRemoveAt, IrType.Void, [Local(rest), Local(found)]))]), null)
            ]
            : [new IrExprStmt(new IrCollection(IrCollectionOp.SetRemove, IrType.Bool, [Local(rest), removed]))],
          new IrReturn(Local(rest))
        ];
      }

      var item = new IrLocal("item", element);
      var add = new IrCollection(type.IsList ? IrCollectionOp.ListAdd : IrCollectionOp.SetAdd, type.IsList ? IrType.Void : IrType.Bool, [Local(rest), Local(item)]);
      return [
        new IrDeclare(rest, new IrCollection(type.IsList ? IrCollectionOp.ListNew : IrCollectionOp.SetNew, result, [])),
        new IrForEachCollection(source, EnumerationMode.Checked, item, null,
          new IrBlock([new IrIf(Not(this.CollectionContains(removed, Local(item), at)), new IrBlock([new IrExprStmt(add)]), null)])),
        new IrReturn(Local(rest))
      ];
    });
    return new IrCall(name, result, [left, operand]);
  }

  /// <summary>
  /// <c>c.ifEmpty { d }</c> of a list, a set or a map (#4782): the collection itself where it holds anything, else the
  /// lambda's value, run only then: a collection of the same type, or null, which makes the result nullable.
  /// </summary>
  private IrExpr CollectionIfEmpty(IrExpr receiver, KLambda lambda, KCall call) {
    var type = receiver.Type;
    var source = this.Once(receiver, "source");
    var saved = this._pending.ToList();
    this._pending.Clear();
    var result = this.NewLocal("filled", this.DefaultOf(type, lambda, call));
    var otherwise = new List<IrStmt>();
    var produced = this.Inline(lambda, "ifEmpty", [], result.Type, otherwise)!;
    // A default that throws or leaves gives no value to assign.
    if (Leaves(otherwise))
      otherwise.RemoveAll(statement => statement is IrDeclare declared && declared.Local == produced);
    else
      otherwise.Add(new IrAssign(result, Local(produced)));

    this.Restore(saved, [
      new IrDeclare(result, AsNullable(source, result.Type)),
      new IrIf(new IrBinary(IrBinaryOp.Equal, Count(source), Integer(0)), new IrBlock(otherwise), null)
    ]);
    return Local(result);
  }

  /// <summary>The type of a collection or the default <c>ifEmpty</c> gives for it: the collection's, nullable where the default may be null.</summary>
  private IrType DefaultOf(IrType type, KLambda lambda, KNode at) {
    if (IsNullLambda(lambda))
      return this.Nullable(type, at);

    IrType given;
    try {
      given = this.InferResult(lambda, [], "ifEmpty", nullable: true);
    } catch (KotlinRefusal) {
      // A default that needs its expected type, emptyList(), is of the collection's; any other refusal the lowering for the value reports.
      return type;
    }

    // A lambda that throws or leaves has no value.
    if (given == type || given == IrType.Void)
      return type;

    return given.IsOptional && given.Underlying == type ? given
      : throw Refuse(KotlinFrontend.Memory, lambda, $"ifEmpty with a lambda of {this.An(given)} for {this.An(type)} is outside the imported subset");
  }

  /// <summary>The <c>toXArray()</c> of a collection (#3424), by the element of the array they make.</summary>
  private static readonly Dictionary<string, IrType> _toArrays = new(StringComparer.Ordinal) {
    ["toByteArray"] = IrType.I8,
    ["toShortArray"] = IrType.I16,
    ["toIntArray"] = IrType.I32,
    ["toLongArray"] = IrType.I64,
    ["toFloatArray"] = IrType.F32,
    ["toDoubleArray"] = IrType.F64,
    ["toBooleanArray"] = IrType.Bool
  };

  /// <summary>Whether the elements of an array are those of a primitive array (#3424): Kotlin's signed numbers, truth values and characters, which are <c>u16</c>; not references.</summary>
  private static bool IsPrimitiveElement(IrType element) => element == IrType.U16 || _toArrays.ContainsValue(element);

  /// <summary><c>c.toIntArray()</c> and the others of a list or a set (#3424): a new array of its elements in its order.</summary>
  private IrExpr ToArray(IrExpr collection) {
    var (type, element) = (collection.Type, collection.Type.Element!);
    var array = IrType.Array(element);
    var name = this.Helper($"toArray {type}", array, [new IrLocal("collection", type)], parameters => {
      var made = new IrLocal("made", array);
      var index = new IrLocal("index", IrType.I32);
      var item = new IrLocal("item", element);
      return [
        new IrDeclare(made, new IrNewArray(array, Count(Local(parameters[0])))),
        new IrDeclare(index, Integer(0)),
        new IrForEachCollection(Local(parameters[0]), EnumerationMode.Checked, item, null, new IrBlock([
          new IrStore(Local(made), Local(index), Local(item)),
          new IrAssign(index, new IrBinary(IrBinaryOp.Add, Local(index), Integer(1)))
        ])),
        new IrReturn(Local(made))
      ];
    });
    return new IrCall(name, array, [collection]);
  }

  /// <summary>
  /// <c>a + b</c> of a primitive array, <c>CharArray</c> included (#3424): a new array of the left's elements and then those of an
  /// array of its type, of a list or a set of its elements, or the one element, as Kotlin's <c>plus</c>
  /// overloads choose; another right side is refused.
  /// </summary>
  private IrExpr ArrayPlus(IrExpr left, IrExpr right, KNode at) {
    var (type, element) = (left.Type, left.Type.Element!);
    if (right.Type.Kind == IrTypeKind.Array || right.Type.IsList || right.Type.Kind == IrTypeKind.Set) {
      if (right.Type.Element != element)
        throw Refuse(KotlinFrontend.Type, at, $"the operator '+' of a {Spelled(type)} and a {Spelled(right.Type)}, whose elements are of another type, is outside the imported subset");

      if (right.Type.Kind != IrTypeKind.Array)
        right = this.ToArray(right);
    } else {
      right = this.Coerce(this.Value(right), element, at);
    }

    var many = right.Type.Kind == IrTypeKind.Array;
    var name = this.Helper($"plus {type} {right.Type}", type, [new IrLocal("left", type), new IrLocal("right", right.Type)], parameters => {
      var (first, second) = (Local(parameters[0]), Local(parameters[1]));
      var made = new IrLocal("made", type);
      var size = new IrArrayLength(first);
      var index = new IrLocal("index", IrType.I32);
      // ArrayCopy copies numbers; the elements of a BooleanArray are copied one by one.
      IrStmt Copied(IrExpr source, IrExpr offset) => element.IsNumeric
        ? new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [source, Integer(0), Local(made), offset, new IrArrayLength(source)]))
        : new IrBlock([
          new IrAssign(index, Integer(0)),
          new IrFor(new IrBinary(IrBinaryOp.Less, Local(index), new IrArrayLength(source)),
            new IrBlock([new IrStore(Local(made), new IrBinary(IrBinaryOp.Add, offset, Local(index)), new IrArrayLoad(source, Local(index)))]),
            new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, Local(index), Integer(1)))]))
        ]);
      return [
        new IrDeclare(made, new IrNewArray(type, new IrBinary(IrBinaryOp.Add, size, many ? new IrArrayLength(second) : Integer(1)))),
        .. element.IsNumeric ? (IrStmt[])[] : [new IrDeclare(index, Integer(0))],
        Copied(first, Integer(0)),
        many ? Copied(second, size) : new IrStore(Local(made), size, second),
        new IrReturn(Local(made))
      ];
    });
    return new IrCall(name, type, [left, right]);
  }

  /// <summary>
  /// The type of the right side of <c>xs += ys</c>, <c>xs -= ys</c>, <c>addAll</c> or <c>removeAll</c> where
  /// it is many elements (#3417): a list, a set, an array or a progression; <see langword="null"/> where it is
  /// one element, of the element type, or no value the lowering knows. <c>emptyList()</c> takes the type of the
  /// collection's list.
  /// </summary>
  private IrType? ManyType(KExpression value, IrType collection) {
    var element = collection.Element!;
    IrType? probed;
    try {
      probed = this.Probe(() => this.Expression(value, null)).Type;
    } catch (KotlinRefusal) {
      try {
        probed = this.Probe(() => this.Expression(value, IrType.List(element))).Type;
      } catch (KotlinRefusal) {
        return null;
      }
    }

    return probed != element && (probed.IsList || probed.Kind is IrTypeKind.Set or IrTypeKind.Array || this.IsProgression(probed)) ? probed : null;
  }

  /// <summary>
  /// <c>xs.addAll(ys)</c> and <c>xs.removeAll(ys)</c> of a mutable list or set, which <c>+=</c> and <c>-=</c> of
  /// many elements are (#3417): the elements on the right are read into a new list first, as the JDK's
  /// <c>ArrayList.addAll</c> reads <c>toArray()</c>, so that <c>xs += xs</c> doubles the list; a set drops
  /// what it holds already, and <c>removeAll</c> of a list removes every element equal to one on the right.
  /// Whether the collection changed. Elements of another type are refused, as Kotlin would make a
  /// collection of their common supertype.
  /// </summary>
  private IrExpr AllOf(IrExpr collection, IrExpr value, bool add, KNode at) {
    var (type, element) = (collection.Type, collection.Type.Element!);
    var given = this.ProgressionElement(value.Type) ?? value.Type.Element!;
    if (given != element)
      throw Refuse(KotlinFrontend.Type, at, $"'{(add ? "addAll" : "removeAll")}' of a {Spelled(value.Type)} to a {Spelled(type)}, whose elements are of another type, is outside the imported subset");

    var list = IrType.List(element);
    var elements = value.Type.IsList || value.Type.Kind == IrTypeKind.Set ? this.Copy(value, list)
      : value.Type.Kind == IrTypeKind.Array ? new IrCollection(IrCollectionOp.ListFromArray, list, [value])
      : new IrCall(this.ProgressionList(at, element), list, [value]);
    var name = this.Helper($"{(add ? "addAll" : "removeAll")} {type}", IrType.Bool, [new IrLocal("collection", type), new IrLocal("elements", list)], parameters => {
      var (target, items) = (Local(parameters[0]), Local(parameters[1]));
      var changed = new IrLocal("changed", IrType.Bool);
      var item = new IrLocal("item", element);
      List<IrStmt> body = [new IrDeclare(changed, new IrConst(IrType.Bool, 0))];
      if (type.IsList && add) {
        body.Add(new IrForEachCollection(items, EnumerationMode.Checked, item, null, new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [target, Local(item)]))])));
        body.Add(new IrAssign(changed, new IrBinary(IrBinaryOp.NotEqual, Count(items), Integer(0))));
      } else if (type.IsList) {
        var index = new IrLocal("index", IrType.I32);
        body.Add(new IrDeclare(index, new IrBinary(IrBinaryOp.Subtract, Count(target), Integer(1))));
        body.Add(new IrFor(new IrBinary(IrBinaryOp.GreaterOrEqual, Local(index), Integer(0)), new IrBlock([
          new IrIf(this.CollectionContains(items, Get(target, Local(index)), at), new IrBlock([
            new IrExprStmt(new IrCollection(IrCollectionOp.ListRemoveAt, IrType.Void, [target, Local(index)])),
            new IrAssign(changed, new IrConst(IrType.Bool, 1))
          ]), null)
        ]), new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Subtract, Local(index), Integer(1)))])));
      } else {
        var op = add ? IrCollectionOp.SetAdd : IrCollectionOp.SetRemove;
        body.Add(new IrForEachCollection(items, EnumerationMode.Checked, item, null, new IrBlock([
          new IrIf(new IrCollection(op, IrType.Bool, [target, Local(item)]), new IrBlock([new IrAssign(changed, new IrConst(IrType.Bool, 1))]), null)
        ])));
      }

      body.Add(new IrReturn(Local(changed)));
      return body;
    });
    return new IrCall(name, IrType.Bool, [collection, elements]);
  }

  /// <summary>
  /// <c>m.getOrPut(key) { value }</c> of a mutable map (#3428), inlined as the library inlines it: the key
  /// evaluated once, the value it maps to where it has one, else the lambda's value, put and given; the
  /// lambda runs only then, where the call stands (<see cref="InPlace"/>), and a lambda that throws puts nothing. A key new to the map comes last in its
  /// order. A map of nullable values, whose null Kotlin counts as missing, is refused where it is made.
  /// </summary>
  private IrExpr GetOrPut(IrExpr receiver, KExpression key, KLambda lambda) {
    var (type, element) = (receiver.Type, receiver.Type.Element!);
    var map = this.Once(receiver, "map");
    var at = this.Once(this.Coerce(this.ValueFor(this.Expression(key, type.Key!), type.Key!), type.Key!, key), "key");
    var saved = this._pending.ToList();
    this._pending.Clear();
    var made = new List<IrStmt>();
    var produced = this.Inline(lambda, "getOrPut", [], element, made)!;
    var result = this.NewLocal("value", element);
    IrExpr present = new IrCollection(IrCollectionOp.MapContainsKey, IrType.Bool, [map, at]);
    IrExpr held = new IrCollection(IrCollectionOp.MapGet, element, [map, at]);
    // A lambda that always throws puts nothing and nothing follows its throw; its value, which Inline declares first, is left out.
    List<IrStmt> missing = made is [.., IrThrow] ? [.. made.Skip(1)]
      : [.. made, new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [map, at, Local(produced)])), new IrAssign(result, Local(produced))];
    List<IrStmt> statements = [new IrDeclare(result, null), new IrIf(present, new IrBlock([new IrAssign(result, held)]), new IrBlock(missing))];
    this.Restore(saved, statements);
    return Local(result);
  }

  /// <summary>The keys, the values or the entries of a map as a new list, in the map's order.</summary>
  private IrExpr MapPart(string part, IrExpr map, KNode at) {
    var type = map.Type;
    // An entry is the entry class of the map's lambdas (#2798): key and value, destructured to them, written key=value.
    var entry = part == "entries" ? this.Entry(type.Key!, type.Element!, at).Type! : null;
    var list = IrType.List(entry is not null ? IrType.Object(entry) : part == "keys" ? type.Key! : type.Element!);
    var name = this.Helper($"{part} {type}", list, [new IrLocal("map", type)], parameters => {
      var made = new IrLocal("part", list);
      var key = new IrLocal("key", type.Key!);
      var value = new IrLocal("value", type.Element!);
      IrExpr added = entry is not null ? new IrNew(IrType.Object(entry), entry.Constructors[0], [Local(key), Local(value)]) : Local(part == "keys" ? key : value);
      return [
        new IrDeclare(made, new IrCollection(IrCollectionOp.ListNew, list, [])),
        new IrForEachCollection(Local(parameters[0]), EnumerationMode.Checked, part == "values" ? null : key, part == "keys" ? null : value,
          new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(made), added]))])),
        new IrReturn(Local(made))
      ];
    });
    return new IrCall(name, list, [map]);
  }

  /// <summary>
  /// <c>removeFirst()</c>, <c>removeLast()</c> and their <c>OrNull</c> forms of a <c>MutableList</c> or an
  /// <c>ArrayDeque</c> (#2837): the element taken off that end; of an empty list a
  /// <c>NoSuchElementException</c> "List is empty.", or null.
  /// </summary>
  private IrExpr RemoveEnd(IrExpr receiver, string name, KCall call) {
    var (type, element) = (receiver.Type, receiver.Type.Element!);
    var (first, orNull) = (name.StartsWith("removeFirst", StringComparison.Ordinal), name.EndsWith("OrNull", StringComparison.Ordinal));
    var result = orNull ? Nullable(element, call) : element;
    var helper = this.Helper($"{name} {type}", result, [new IrLocal("list", type)], parameters => {
      var list = Local(parameters[0]);
      var at = new IrLocal("at", IrType.I32);
      var removed = new IrLocal("removed", element);
      IrStmt empty = orNull ? new IrReturn(new IrNone(result))
        : new IrThrow(this.NewException(IrExceptionClass.KeyNotFoundException, "List is empty."));
      return [
        new IrIf(new IrBinary(IrBinaryOp.Equal, Count(list), Integer(0)), new IrBlock([empty]), null),
        new IrDeclare(at, first ? Integer(0) : new IrBinary(IrBinaryOp.Subtract, Count(list), Integer(1))),
        new IrDeclare(removed, Get(list, Local(at))),
        new IrExprStmt(new IrCollection(IrCollectionOp.ListRemoveAt, IrType.Void, [list, Local(at)])),
        new IrReturn(orNull ? new IrSome(Local(removed)) : Local(removed))
      ];
    });
    return new IrCall(helper, result, [receiver]);
  }

  /// <summary>
  /// The function of <c>take</c>, <c>drop</c>, <c>takeLast</c> or <c>dropLast</c> of a list or a set (#4280): a new
  /// list of the elements kept, in order; a count past the size takes or drops everything, a negative one throws
  /// <c>IllegalArgumentException</c>.
  /// </summary>
  private string TakenElements(string name, IrType type) => this.Helper($"{name} {type}", IrType.List(type.Element!),
    [new IrLocal("source", type), new IrLocal("count", IrType.I32)], parameters => {
      var (source, count) = (Local(parameters[0]), Local(parameters[1]));
      var (size, at, from, to) = (new IrLocal("size", IrType.I32), new IrLocal("at", IrType.I32), new IrLocal("from", IrType.I32), new IrLocal("to", IrType.I32));
      var (kept, element) = (new IrLocal("kept", IrType.List(type.Element!)), new IrLocal("element", type.Element!));
      // The elements kept are those at [from, to): at the start (take, dropLast) or at the end (drop, takeLast).
      IrExpr fewer = new IrBinary(IrBinaryOp.Subtract, Local(size), Local(at));
      var (start, end) = name switch {
        "take" => ((IrExpr)Integer(0), (IrExpr)Local(at)),
        "drop" => (Local(at), Local(size)),
        "takeLast" => (fewer, Local(size)),
        _ => (Integer(0), fewer)
      };
      var inside = new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.GreaterOrEqual, Local(at), Local(from)), new IrBinary(IrBinaryOp.Less, Local(at), Local(to)));
      return [
        new IrIf(new IrBinary(IrBinaryOp.Less, count, Integer(0)), new IrBlock([new IrThrow(this.NewException(IrExceptionClass.ArgumentException,
          Concat(new IrStrConst("Requested element count "), Concat(Decimal(count), new IrStrConst(" is less than zero.")))))]), null),
        new IrDeclare(size, Count(source)),
        new IrDeclare(at, new IrConditional(new IrBinary(IrBinaryOp.Greater, count, Local(size)), Local(size), count)),
        new IrDeclare(from, start),
        new IrDeclare(to, end),
        new IrAssign(at, Integer(0)),
        new IrDeclare(kept, new IrCollection(IrCollectionOp.ListNew, IrType.List(type.Element!), [])),
        new IrForEachCollection(source, EnumerationMode.Checked, element, null, new IrBlock([
          new IrIf(inside, new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(kept), Local(element)]))]), null),
          new IrAssign(at, new IrBinary(IrBinaryOp.Add, Local(at), Integer(1)))
        ])),
        new IrReturn(Local(kept))
      ];
    });

  /// <summary>
  /// <c>getOrElse(i) { j -> d }</c> of a list (#4298): the element inside the list, else the lambda's value
  /// for the index, run only then.
  /// </summary>
  private IrExpr ListElementOrElse(IrExpr receiver, Func<int, IrType, IrExpr> argument, KLambda fallback, KCall call) {
    var list = this.Once(receiver, "list");
    var index = this.Once(argument(0, IrType.I32), "index");
    var saved = this._pending.ToList();
    this._pending.Clear();
    var type = this.WithDefault(receiver.Type.Element!, fallback, call);
    var otherwise = new List<IrStmt>();
    // A default that reads no index binds none, so that no variable stands unread.
    var reads = fallback.Parameters.Count > 0 || KotlinAstWalker.Descendants(fallback).Any(pair => pair.Node is KName { Name: "it" });
    var produced = this.Inline(fallback, "getOrElse", reads ? [index] : [], type, otherwise)!;
    var result = this.NewLocal("element", type);
    // A default that throws or leaves gives no value to assign.
    if (Leaves(otherwise))
      otherwise.RemoveAll(statement => statement is IrDeclare declared && declared.Local == produced);
    else
      otherwise.Add(new IrAssign(result, Local(produced)));

    List<IrStmt> statements = [
      new IrDeclare(result, null),
      new IrIf(Outside(list, index), new IrBlock(otherwise), new IrBlock([new IrAssign(result, this.Coerce(Get(list, index), type, call))]))
    ];
    this.Restore(saved, statements);
    return Local(result);
  }

  /// <summary>
  /// The type of an element or the default a lambda gives for it: the element's, as the supertype the default is
  /// of where it is of one, and nullable where the default is, as Kotlin infers the type argument of the call.
  /// </summary>
  private IrType WithDefault(IrType element, KLambda fallback, KNode at) {
    IrType given;
    try {
      given = this.InferResult(fallback, [IrType.I32], "getOrElse", nullable: true);
    } catch (KotlinRefusal) {
      // A default that needs its expected type, emptyList(), is of the element's; any other refusal the lowering for the value reports.
      return element;
    }

    var (own, other) = (Plain(element), Plain(given));
    var common = own.IsObject && other.IsObject && own.IsAssignableTo(other) ? other : own;
    return element.IsOptional || given.IsOptional ? Nullable(common, at) : common;
  }

  /// <summary>A function of a list, a set or a map the subset has.</summary>
  private IrExpr CollectionMethod(string name, IrExpr receiver, IReadOnlyList<KExpression> arguments, KCall call) {
    var type = receiver.Type;
    var element = type.Element!;
    var key = type.Key ?? element;
    IrExpr Argument(int index, IrType wanted) => this.Coerce(this.ValueFor(this.Expression(arguments[index], wanted), wanted), wanted, arguments[index]);
    IrExpr Op(IrCollectionOp op, IrType result, params IrExpr[] operands) => new IrCollection(op, result, [receiver, .. operands]);
    if (this.NaturalOrder(name, receiver, arguments, call) is { } natural)
      return natural;

    if (_toArrays.TryGetValue(name, out var arrayElement) && arguments.Count == 0 && call.Trailing is null && !type.IsMap())
      return element == arrayElement ? this.ToArray(receiver)
        : throw Refuse(KotlinFrontend.Type, call, $"'{name}' of a {Spelled(type)}, whose elements are no {Spelled(arrayElement)}, is outside the imported subset");

    if (name is "addAll" or "removeAll" && arguments.Count == 1 && call.Trailing is null && !type.IsMap()) {
      var many = this.ManyType(arguments[0], type) ?? throw Refuse(KotlinFrontend.Type, arguments[0], $"'{name}' of a {Spelled(type)} takes a collection, an array or a progression of its elements");
      return this.AllOf(receiver, this.Expression(arguments[0], many), name == "addAll", arguments[0]);
    }

    switch (name, arguments.Count) {
      // none() and any() without a predicate ask the same (#4805).
      case ("isEmpty" or "none", 0):
        return new IrBinary(IrBinaryOp.Equal, Count(receiver), Integer(0));
      case ("isNotEmpty" or "any", 0):
        return new IrBinary(IrBinaryOp.NotEqual, Count(receiver), Integer(0));
      case ("contains", 1):
        return this.CollectionContains(receiver, this.Expression(arguments[0], key), arguments[0]);
      case ("toString", 0):
        return this.CollectionText(receiver, call);
      case ("ifEmpty", 0) when call.Trailing is { } fallback:
        return this.CollectionIfEmpty(receiver, fallback, call);
      case ("clear", 0):
        return Op(type.Kind switch { IrTypeKind.List => IrCollectionOp.ListClear, IrTypeKind.Set => IrCollectionOp.SetClear, _ => IrCollectionOp.MapClear }, IrType.Void);
      case ("take" or "drop", 1) when !type.IsMap():
      case ("takeLast" or "dropLast", 1) when type.IsList:
        return new IrCall(this.TakenElements(name, type), IrType.List(element), [receiver, Argument(0, IrType.I32)]);
      case ("toList" or "toMutableList", 0) when !type.IsMap():
        return this.Copy(receiver, IrType.List(element));
      case ("distinct", 0) when !type.IsMap():
        return this.Distinct(receiver);
      case ("reversed", 0) when !type.IsMap():
        return this.Reversed(receiver, call);
      case ("sum", 0) when !type.IsMap() && call.Trailing is null && (element.IsSigned || element.IsFloat):
        return this.CollectionSum(receiver);
      case ("toTypedArray", 0) when !type.IsMap(): {
        // A new array of the elements in order (#4373), a set's through a list of them.
        var list = type.IsList ? receiver : this.Copy(receiver, IrType.List(element));
        return this.Copy(new IrCollection(IrCollectionOp.ListCopyToArray, this.Arrayed(element, call), [list]), "array");
      }
      case ("toSet" or "toMutableSet", 0) when !type.IsMap():
        return this.Copy(receiver, this.Checked(IrType.Set(element, MapOrder.Insertion), call));
      case ("putAll", 1) when type.IsMap():
        return this.PutAll(receiver, this.Value(this.Expression(arguments[0], type)), arguments[0]);
      case ("toMap", 0):
        return this.ToMap(receiver, call);
      case ("toSortedMap", 0 or 1) when type.IsMap():
        return this.SortedMap(receiver, call);
      case ("singleOrNull", 0) when type.Kind == IrTypeKind.Set && call.Trailing is null:
        return this.SingleOrNull(receiver, call);
      case ("chunked", 1) when !type.IsMap():
        return call.Trailing is null
          ? this.Chunked(receiver, Argument(0, IrType.I32), call)
          : throw Refuse(KotlinFrontend.Memory, call, "chunked with a transform is outside the imported subset: map the chunks, xs.chunked(n).map { … }");
    }

    if (type.IsList) {
      switch (name, arguments.Count) {
        case ("get", 1):
          return this.ListElement(receiver, Argument(0, IrType.I32));
        case ("set", 2):
          return this.ListStore(receiver, Argument(0, IrType.I32), Argument(1, element));
        case ("add", 1) when ReferenceEquals(call, this._discarded):
          return Op(IrCollectionOp.ListAdd, IrType.Void, Argument(0, element));
        // Where its value is read it is true: the collection changed (#4851).
        case ("add", 1): {
          var helper = this.Helper($"add {type}", IrType.Bool, [new IrLocal("list", type), new IrLocal("value", element)], parameters => [
            new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(parameters[0]), Local(parameters[1])])),
            new IrReturn(new IrConst(IrType.Bool, 1))
          ]);
          return new IrCall(helper, IrType.Bool, [receiver, Argument(0, element)]);
        }
        case ("indexOf", 1):
          return this.IndexOf(receiver, Argument(0, element));
        case ("count", 0) when call.Trailing is null:
          return Count(receiver);
        case ("first" or "last", 0): {
          var list = this.Once(receiver, "list");
          IrExpr at = name == "first" ? Integer(0) : new IrBinary(IrBinaryOp.Subtract, Count(list), Integer(1));
          return new IrConditional(new IrBinary(IrBinaryOp.Equal, Count(list), Integer(0)),
            new IrThrowExpression(element, this.NewException(IrExceptionClass.KeyNotFoundException, "List is empty.")), Get(list, at));
        }
        case ("single", 0) when call.Trailing is null: {
          var list = this.Once(receiver, "list");
          return new IrConditional(new IrBinary(IrBinaryOp.Equal, Count(list), Integer(1)), Get(list, Integer(0)),
            new IrConditional(new IrBinary(IrBinaryOp.Equal, Count(list), Integer(0)),
              new IrThrowExpression(element, this.NewException(IrExceptionClass.KeyNotFoundException, "List is empty.")),
              new IrThrowExpression(element, this.NewException(IrExceptionClass.ArgumentException, "List has more than one element."))));
        }
        case ("singleOrNull", 0) when call.Trailing is null: {
          var result = Nullable(element, call);
          var list = this.Once(receiver, "list");
          return new IrConditional(new IrBinary(IrBinaryOp.Equal, Count(list), Integer(1)), AsNullable(Get(list, Integer(0)), result), new IrNone(result));
        }
        case ("firstOrNull" or "lastOrNull", 0): {
          var result = Nullable(element, call);
          var list = this.Once(receiver, "list");
          IrExpr at = name == "firstOrNull" ? Integer(0) : new IrBinary(IrBinaryOp.Subtract, Count(list), Integer(1));
          return new IrConditional(new IrBinary(IrBinaryOp.Equal, Count(list), Integer(0)), new IrNone(result), AsNullable(Get(list, at), result));
        }
        case ("getOrNull", 1): {
          var result = Nullable(element, call);
          var list = this.Once(receiver, "list");
          var index = this.Once(Argument(0, IrType.I32), "index");
          return new IrConditional(Outside(list, index), new IrNone(result), AsNullable(Get(list, index), result));
        }
        case ("getOrElse", 1) when call.Trailing is { } fallback:
          return this.ListElementOrElse(receiver, Argument, fallback, call);
        case ("addLast", 1):
          return Op(IrCollectionOp.ListAdd, IrType.Void, Argument(0, element));
        case ("addFirst", 1):
          return Op(IrCollectionOp.ListInsert, IrType.Void, Integer(0), Argument(0, element));
        case ("removeFirst" or "removeLast" or "removeFirstOrNull" or "removeLastOrNull", 0):
          return this.RemoveEnd(receiver, name, call);
        case ("removeAt", 1): {
          var helper = this.Helper($"removeAt {type}", element, [new IrLocal("list", type), new IrLocal("index", IrType.I32)], parameters => {
            var removed = new IrLocal("removed", element);
            return [
              new IrIf(Outside(Local(parameters[0]), Local(parameters[1])), new IrBlock([this.IndexOutside()]), null),
              new IrDeclare(removed, Get(Local(parameters[0]), Local(parameters[1]))),
              new IrExprStmt(new IrCollection(IrCollectionOp.ListRemoveAt, IrType.Void, [Local(parameters[0]), Local(parameters[1])])),
              new IrReturn(Local(removed))
            ];
          });
          return new IrCall(helper, element, [receiver, Argument(0, IrType.I32)]);
        }
        case ("remove", 1): {
          var helper = this.Helper($"remove {type}", IrType.Bool, [new IrLocal("list", type), new IrLocal("value", element)], parameters => {
            var index = new IrLocal("index", IrType.I32);
            return [
              new IrDeclare(index, this.IndexOf(Local(parameters[0]), Local(parameters[1]))),
              new IrIf(new IrBinary(IrBinaryOp.Less, Local(index), Integer(0)), new IrBlock([new IrReturn(new IrConst(IrType.Bool, 0))]), null),
              new IrExprStmt(new IrCollection(IrCollectionOp.ListRemoveAt, IrType.Void, [Local(parameters[0]), Local(index)])),
              new IrReturn(new IrConst(IrType.Bool, 1))
            ];
          });
          return new IrCall(helper, IrType.Bool, [receiver, Argument(0, element)]);
        }
      }
    } else if (type.Kind == IrTypeKind.Set) {
      switch (name, arguments.Count) {
        case ("add", 1):
          return Op(IrCollectionOp.SetAdd, IrType.Bool, Argument(0, element));
        case ("remove", 1):
          return Op(IrCollectionOp.SetRemove, IrType.Bool, Argument(0, element));
      }
    } else {
      switch (name, arguments.Count) {
        case ("get", 1):
          return this.MapValue(receiver, this.Expression(arguments[0], key), arguments[0]);
        case ("getValue", 1):
          return Op(IrCollectionOp.MapGet, element, Argument(0, key));
        case ("containsKey", 1):
          return Op(IrCollectionOp.MapContainsKey, IrType.Bool, Argument(0, key));
        // As a statement the previous value is not read: the plain store or removal (#2775).
        case ("put", 2) when ReferenceEquals(call, this._discarded):
          return Op(IrCollectionOp.MapPut, IrType.Void, Argument(0, key), Argument(1, element));
        case ("remove", 1) when ReferenceEquals(call, this._discarded):
          return Op(IrCollectionOp.MapRemove, IrType.Bool, Argument(0, key));
        case ("put", 2):
          return this.Previous("put", receiver, [Argument(0, key), Argument(1, element)], call);
        case ("remove", 1):
          return this.Previous("remove", receiver, [Argument(0, key)], call);
        case ("putIfAbsent", 2):
          return this.Previous("putIfAbsent", receiver, [Argument(0, key), Argument(1, element)], call);
        case ("getOrPut", 1) when call.Trailing is { } lambda:
          return this.GetOrPut(receiver, arguments[0], lambda);
        case ("getOrDefault", 2): {
          var helper = this.Helper($"getOrDefault {type}", element, [new IrLocal("map", type), new IrLocal("key", key), new IrLocal("otherwise", element)], parameters => [
            new IrIf(new IrCollection(IrCollectionOp.MapContainsKey, IrType.Bool, [Local(parameters[0]), Local(parameters[1])]),
              new IrBlock([new IrReturn(new IrCollection(IrCollectionOp.MapGet, element, [Local(parameters[0]), Local(parameters[1])]))]), null),
            new IrReturn(Local(parameters[2]))
          ]);
          return new IrCall(helper, element, [receiver, Argument(0, key), Argument(1, element)]);
        }
      }
    }

    throw Refuse(KotlinFrontend.Memory, call, $"the member '{name}' of {this.An(type)} is outside the imported subset");
  }

  #endregion

  #region Statements

  /// <summary>
  /// <c>for (x in collection)</c>, <c>for (k in map.keys)</c> and <c>for (v in map.values)</c>: a loop
  /// over the collection in its order. A change of the collection in the body throws at the next
  /// step, as the JVM's <c>ConcurrentModificationException</c> does; <see langword="false"/> where
  /// the loop is over no collection.
  /// </summary>
  private bool ForEach(KFor loop, List<IrStmt> into) {
    var part = loop.Range is KMember { Safe: false, Name: "keys" or "values" } member
      && this.Probe(() => this.Expression(member.Receiver, null).Type).IsMap() ? member : null;
    var probed = part is null ? this.Probe(() => this.Value(this.Expression(loop.Range, null)).Type) : null;
    if (probed is { IsCollection: false })
      return false;

    if (probed is not null && probed.IsMap())
      throw Refuse(KotlinFrontend.Control, loop.Range, "a for loop over the entries of a map is outside the imported subset: loop over its keys or destructure the entry, for ((k, v) in map)");

    var sequence = this.Value(this.Expression(part?.Receiver ?? loop.Range, null));
    var keys = part?.Name != "values";
    var map = sequence.Type.IsMap();
    var variableType = map && keys ? sequence.Type.Key! : sequence.Type.Element!;
    this.Flush(into);
    this.Looped(loop.Label, into, () => this.Scoped(() => {
      var variable = this.NewLocal(loop.Variable, variableType);
      this.Scope.Add(loop.Variable, new Variable(variable, false));
      var body = this.Body(loop.Body);
      return (IrStmt)new IrForEachCollection(sequence, EnumerationMode.Checked, !map || keys ? variable : null, map && !keys ? variable : null, body);
    }));
    return true;
  }

  /// <summary><c>collection[index] = value</c> and <c>collection[index] op= value</c> of a list or a map.</summary>
  private void CollectionStore(KAssignment assignment, KIndex index, IrExpr collection, string? op, List<IrStmt> into) {
    var type = collection.Type;
    if (type.Kind == IrTypeKind.Set)
      throw Refuse(KotlinFrontend.Memory, index, "a set has no indexed assignment");

    var place = type.IsList
      ? this.Coerce(this.Expression(index.Index, IrType.I32), IrType.I32, index.Index)
      : this.Coerce(this.ValueFor(this.Expression(index.Index, type.Key), type.Key!), type.Key!, index.Index);
    IrExpr value;
    if (op is null) {
      value = this.Coerce(this.Expression(assignment.Value, type.Element), type.Element!, assignment.Value);
    } else {
      // The collection and the index are evaluated once, before the value, as Kotlin's get and set see them.
      collection = this.Once(collection, "collection");
      place = this.Once(place, "index");
      var current = type.IsList ? this.ListElement(collection, place) : new IrCollection(IrCollectionOp.MapGet, type.Element!, [collection, place]);
      if (!type.IsList)
        throw Refuse(KotlinFrontend.Memory, assignment, "a compound assignment of a value of a map, which may be absent, is outside the imported subset");

      value = this.Compound(op, current, assignment.Value, type.Element!, assignment);
    }

    this.Flush(into);
    into.Add(new IrExprStmt(type.IsList ? this.ListStore(collection, place, value) : new IrCollection(IrCollectionOp.MapPut, IrType.Void, [collection, place, value])));
  }

  /// <summary>
  /// <c>collection += value</c> of a <c>val</c>: the element added to a list or a set, which Kotlin's
  /// <c>plusAssign</c> of a mutable collection does; <see langword="false"/> where the target is no collection.
  /// A <c>var</c> of a read-only collection would be given a new one, which is refused.
  /// </summary>
  private bool CollectionAdd(KAssignment assignment, List<IrStmt> into) {
    if (assignment.Operator is not ("+=" or "-="))
      return false;

    var target = this.Probe(() => this.Expression(assignment.Target, null));
    if (!target.Type.IsList && target.Type.Kind != IrTypeKind.Set)
      return false;

    if (assignment.Target is KName name && this.Scope.Find(name.Name) is { Mutable: true })
      throw Refuse(KotlinFrontend.Memory, assignment, $"'{assignment.Operator}' of the var '{name.Name}' of a collection, which Kotlin makes a new collection or finds ambiguous, is outside the imported subset");

    var collection = this.Expression(assignment.Target, null);
    var element = collection.Type.Element!;
    if (this.ManyType(assignment.Value, collection.Type) is { } many) {
      var all = this.AllOf(collection, this.Expression(assignment.Value, many), assignment.Operator == "+=", assignment.Value);
      this.Flush(into);
      into.Add(new IrExprStmt(all));
      return true;
    }

    IrExpr Added() => this.Coerce(this.ValueFor(this.Expression(assignment.Value, element), element), element, assignment.Value);
    var change = (assignment.Operator, collection.Type.IsList) switch {
      ("+=", true) => new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [collection, Added()]),
      ("+=", false) => new IrCollection(IrCollectionOp.SetAdd, IrType.Bool, [collection, Added()]),
      ("-=", false) => new IrCollection(IrCollectionOp.SetRemove, IrType.Bool, [collection, Added()]),
      _ => this.CollectionMethod("remove", collection, [assignment.Value], new KCall(new KName("remove") { At = assignment.At }, [assignment.Value], null) { At = assignment.At })
    };
    this.Flush(into);
    into.Add(new IrExprStmt(change));
    return true;
  }

  #endregion

}

/// <summary>What the lowering of the collections asks of a type.</summary>
internal static class KotlinCollectionTypes {

  /// <summary>Whether a type is a map.</summary>
  public static bool IsMap(this IrType type) => type.Kind == IrTypeKind.Map;

}
