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
      return Unqualified(argument.Name) == "Char" && !argument.Nullable
        ? throw Refuse(KotlinFrontend.Type, argument, "a collection of Char is outside the imported subset: its elements would be numbers")
        : this.TypeOf(argument);
    }

    IrType? made = (name, type.Arguments.Count) switch {
      ("List" or "MutableList" or "ArrayList" or "Collection" or "MutableCollection" or "Iterable" or "MutableIterable", 1) => IrType.List(Argument(0)),
      ("Set" or "MutableSet" or "LinkedHashSet", 1) => IrType.Set(Argument(0), MapOrder.Insertion),
      ("Map" or "MutableMap" or "LinkedHashMap", 2) => IrType.Map(Argument(0), Argument(1), MapOrder.Insertion),
      ("Pair", 2) => IrType.Object(this.Tuple([Argument(0), Argument(1)], type).Type!),
      ("Triple", 3) => IrType.Object(this.Tuple([Argument(0), Argument(1), Argument(2)], type).Type!),
      ("HashMap", 2) when this._unorderedHashes.Contains(type) => IrType.Map(Argument(0), Argument(1), MapOrder.Insertion),
      ("HashSet", 1) when this._unorderedHashes.Contains(type) => IrType.Set(Argument(0), MapOrder.Insertion),
      ("HashMap" or "HashSet", _) => throw Refuse(KotlinFrontend.Type, type, $"a {name} enumerates in the JVM's order of hashes, which the translated code does not keep: a LinkedHash{name[4..]} keeps the order of insertion"),
      _ => null
    };
    return made is null ? null : this.Checked(made, type);
  }

  /// <summary>A collection type, refused where the IR's collections cannot hold its elements or compare its keys as Kotlin does.</summary>
  private IrType Checked(IrType type, KNode at) {
    if (!type.IsCollection)
      return type;

    if (!type.IsStorable)
      throw Refuse(KotlinFrontend.Type, at, $"a {Spelled(type)} of nullable elements is outside the imported subset");

    var key = type.Key ?? (type.IsList ? null : type.Element);
    if (key is not null && !this.IsPlainKey(key))
      throw Refuse(KotlinFrontend.Type, at, $"a {Spelled(type)} of keys of the type {Spelled(key)}, which Kotlin compares by equals and hashCode as the translated code does not, is outside the imported subset");

    return type;
  }

  /// <summary>Whether two values of a type are equal as a key of a set or a map of the IR when they are equal as Kotlin's equals and hashCode say.</summary>
  private bool IsPlainKey(IrType type)
    => type.IsInteger || type == IrType.Bool || type.IsString || type.IsEnum || type.IsObject && this.DataClassOf(type) is null && !this.HasOwnEquality(type) && !this.IsJavaFile(type) && !this.IsByteBuffer(type) && !this.IsByteOrder(type);

  /// <summary>A type as Kotlin writes it, for a diagnostic.</summary>
  private static string Spelled(IrType type) => type.Kind switch {
    IrTypeKind.List => $"List<{Spelled(type.Element!)}>",
    IrTypeKind.Set => $"Set<{Spelled(type.Element!)}>",
    IrTypeKind.Map => $"Map<{Spelled(type.Key!)}, {Spelled(type.Element!)}>",
    _ when type.IsOptional => Spelled(type.Underlying!) + "?",
    _ => type.ToString()
  };

  #endregion

  #region Pairs

  /// <summary>
  /// The class of a pair or a triple of the types: a data class of the module with the properties
  /// <c>first</c>, <c>second</c> and <c>third</c>, made once for the types.
  /// </summary>
  private Container Tuple(IReadOnlyList<IrType> types, KNode at) {
    var key = string.Join(",", types);
    if (this._tuples.TryGetValue(key, out var made))
      return made;

    var kind = types.Count == 2 ? "Pair" : "Triple";
    var container = new Container(kind, this._file);
    var parameters = types.Select((type, index) => new KClassParameter(_components[index], "val", new KTypeRef("?", [], false) { At = at.At }, null) { At = at.At }).ToList();
    container.Class = new KClass(kind, [], parameters, [], [], []) { At = at.At, Modifiers = ["data"] };
    container.Type = new IrClassType(this.TakeName($"{kind}_{string.Join("_", types.Select(TypeKey))}")) { IsSealed = true };
    for (var index = 0; index < types.Count; ++index)
      this.AddMember(container, _components[index], types[index], false, false, false, at);

    container.Type.Define(container.Fields);
    var creator = new IrConstructor(this.TakeName(container.Type.Name + ".ctor"));
    container.Type.DefineMembers([creator], [], container.IrProperties, []);
    var self = new IrLocal("this", IrType.Object(container.Type));
    var values = types.Select((type, index) => new IrLocal(_components[index], type)).ToList();
    this._tupleConstructors.Add(new IrFunction(creator.Function, true, IrType.Void, [self, .. values], [],
      new IrBlock([.. container.Fields.Select((field, index) => (IrStmt)new IrFieldStore(new IrLocalRef(self), field, new IrLocalRef(values[index])))])));
    this.Register(container);
    this._tuples[key] = container;
    return container;
  }

  /// <summary>A type as a part of the name of a function or a class of the module.</summary>
  private static string TypeKey(IrType type) => new([.. Spelled(type).Select(character => char.IsAsciiLetterOrDigit(character) ? character : '_')]);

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
        throw Refuse(KotlinFrontend.Type, parts[index], "a Pair of a Char is outside the imported subset: its part would be a number");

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
    return this.Helper($"text {data.Type!.Name}", IrType.String, [new IrLocal("value", IrType.Object(data.Type))], parameters => {
      IrExpr text = new IrStrConst(tuple ? "(" : data.SimpleName + "(");
      var properties = data.Class!.Constructor!;
      for (var index = 0; index < properties.Count; ++index) {
        var property = data.Members[properties[index].Name];
        text = Concat(text, new IrStrConst((index > 0 ? ", " : "") + (tuple ? "" : property.Name + "=")));
        text = Concat(text, this.PropertyText(new IrFieldLoad(new IrLocalRef(parameters[0]), property.Field!), at));
      }

      return [new IrReturn(Concat(text, new IrStrConst(")")))];
    });
  }

  /// <summary>
  /// The text of a property of a data class: a floating-point number, also a nullable one, as the JVM
  /// writes it (#2599), which the text of a value elsewhere still refuses; anything else as <see cref="Text"/> writes it.
  /// </summary>
  private IrExpr PropertyText(IrFieldLoad value, KNode at) => value.Type switch {
    { IsFloat: true } => new IrCall(this.FloatText(value.Type), IrType.String, [value]),
    { IsOptional: true, Underlying.IsFloat: true } => new IrConditional(new IrIsNone(value), new IrStrConst("null"),
      new IrCall(this.FloatText(value.Type.Underlying!), IrType.String, [new IrUnwrap(value) { IsTested = true }])),
    _ => this.Text(value, at)
  };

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
    { IsObject: true } when this.IsProgression(type) => new IrCall(this.ProgressionEquals(this._progression!.Class!), IrType.Bool, [a, b]),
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
  private IrExpr Copy(IrExpr source, IrType target) {
    var name = this.Helper($"copy {source.Type} {target}", target, [new IrLocal("source", source.Type)], parameters => {
      var copy = new IrLocal("copy", target);
      var element = new IrLocal("element", source.Type.Element!);
      var add = target.IsList ? IrCollectionOp.ListAdd : IrCollectionOp.SetAdd;
      return [
        new IrDeclare(copy, new IrCollection(target.IsList ? IrCollectionOp.ListNew : IrCollectionOp.SetNew, target, [])),
        new IrForEachCollection(Local(parameters[0]), EnumerationMode.Checked, element, null,
          new IrBlock([new IrExprStmt(new IrCollection(add, target.IsList ? IrType.Void : IrType.Bool, [Local(copy), Local(element)]))])),
        new IrReturn(Local(copy))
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
      throw Refuse(KotlinFrontend.Memory, at, $"addAll of a {Spelled(source.Type)} to a {Spelled(target.Type)} is outside the imported subset: it takes a list or a set of the same elements");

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
      throw Refuse(KotlinFrontend.Memory, at, $"putAll of a {Spelled(source.Type)} to a {Spelled(target.Type)} is outside the imported subset: it takes a map of the same keys and values");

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
    var (keyList, valueList) = (IrType.List(type.Key!), IrType.List(type.Element!));
    var name = this.Helper($"map {type}", type, [new IrLocal("keys", keyList), new IrLocal("values", valueList)], parameters => {
      var map = new IrLocal("map", type);
      var index = new IrLocal("index", IrType.I32);
      return [
        new IrDeclare(map, new IrCollection(IrCollectionOp.MapNew, type, [])),
        new IrDeclare(index, Integer(0)),
        new IrFor(new IrBinary(IrBinaryOp.Less, Local(index), Count(Local(parameters[0]))),
          new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [Local(map), Get(Local(parameters[0]), Local(index)), Get(Local(parameters[1]), Local(index))]))]),
          new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, Local(index), Integer(1)))])),
        new IrReturn(Local(map))
      ];
    });
    return new IrCall(name, type, [ListOf(keyList, keys), ListOf(valueList, values)]);
  }

  private static IrExpr ListOf(IrType type, IReadOnlyList<IrExpr> elements)
    => elements.Count == 0 ? new IrCollection(IrCollectionOp.ListNew, type, []) : new IrCollection(IrCollectionOp.ListOf, type, elements);

  /// <summary>
  /// The first index of an element equal to a value as Kotlin's equals says, or -1: the IR's own
  /// search where its equality is Kotlin's, else a loop that compares by <see cref="Same"/>.
  /// </summary>
  private IrExpr IndexOf(IrExpr list, IrExpr value) {
    var element = list.Type.Element!;
    if (this.IsPlainKey(element))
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
    value = this.Coerce(this.Value(value), key, at);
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
    return new IrCall(name, result, [map, this.Coerce(this.Value(key), map.Type.Key!, at)]);
  }

  #endregion

  #region Construction

  /// <summary>The type of the elements a construction makes - of the keys of a map, or of its values for the argument 1 - as its type arguments say, else the expected collection's.</summary>
  private IrType? ElementWanted(KCall call, IrType? expected, IrTypeKind kind, int argument = 0) {
    if (call.TypeArguments.Count > argument) {
      var written = call.TypeArguments[argument];
      return Unqualified(written.Name) == "Char" && !written.Nullable
        ? throw Refuse(KotlinFrontend.Type, written, "a collection of Char is outside the imported subset: its elements would be numbers")
        : this.TypeOf(written);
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
        throw Refuse(KotlinFrontend.Type, argument, "a collection of Char is outside the imported subset: its elements would be numbers");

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
      case "setOf" or "mutableSetOf" or "linkedSetOf" or "emptySet" when name != "emptySet" || arguments.Count == 0: {
        var (values, element) = this.Elements(arguments, this.ElementWanted(call, expected, IrTypeKind.Set));
        var type = this.Checked(IrType.Set(element ?? throw this.Unknown(call, "set"), MapOrder.Insertion), call);
        return values.Count == 0 ? new IrCollection(IrCollectionOp.SetNew, type, []) : this.Copy(ListOf(IrType.List(type.Element!), values), type);
      }
      case "mapOf" or "mutableMapOf" or "linkedMapOf" or "emptyMap" when name != "emptyMap" || arguments.Count == 0: {
        var entries = arguments.Select(argument => argument switch {
          KBinary { Operator: "to" } pair => (pair.Left, pair.Right),
          KCall { Callee: KName { Name: "Pair" }, Arguments: [var key, var value] } => (key, value),
          _ => throw Refuse(KotlinFrontend.Function, argument, $"an entry of {name} other than 'key to value' is outside the imported subset")
        }).ToList();
        var (keys, keyType) = this.Elements(entries.Select(entry => entry.Item1), this.ElementWanted(call, expected, IrTypeKind.Map));
        var (values, valueType) = this.Elements(entries.Select(entry => entry.Item2), this.ElementWanted(call, expected, IrTypeKind.Map, 1));
        if (keyType is null || valueType is null)
          throw this.Unknown(call, "map");

        var type = this.Checked(IrType.Map(keyType, valueType, MapOrder.Insertion), call);
        return keys.Count == 0 ? new IrCollection(IrCollectionOp.MapNew, type, []) : this.MapOf(type, keys, values);
      }
      // One whose order nothing reads is an insertion-ordered one (#2727).
      case "HashMap" or "HashSet" or "hashMapOf" or "hashSetOf" when this._unorderedHashes.Contains(call):
        return this.LibraryCall(name switch { "HashMap" => "LinkedHashMap", "HashSet" => "LinkedHashSet", "hashMapOf" => "mutableMapOf", _ => "mutableSetOf" }, call, expected);
      case "HashMap" or "HashSet" or "hashMapOf" or "hashSetOf":
        throw Refuse(KotlinFrontend.Type, call, $"a {name} enumerates in the JVM's order of hashes, which the translated code does not keep: a LinkedHashMap or a LinkedHashSet keeps the order of insertion");
      case "ArrayList" or "LinkedHashSet" or "LinkedHashMap" when arguments.Count <= 1: {
        var kind = name switch { "ArrayList" => IrTypeKind.List, "LinkedHashMap" => IrTypeKind.Map, _ => IrTypeKind.Set };
        var element = this.ElementWanted(call, expected, kind);
        if (arguments.Count == 1) {
          var source = this.Value(this.Expression(arguments[0], null));
          if (source.Type.IsCollection && kind != IrTypeKind.Map && !source.Type.IsMap()) {
            element ??= source.Type.Element!;
            return this.Copy(source, this.Checked(kind == IrTypeKind.List ? IrType.List(element) : IrType.Set(element, MapOrder.Insertion), call));
          }

          if (source is not IrConst { Type.IsInteger: true })
            throw Refuse(KotlinFrontend.Function, call, $"{name} of a {Spelled(source.Type)} is outside the imported subset: a capacity is a constant here");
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

  private KotlinRefusal Unknown(KNode at, string what)
    => Refuse(KotlinFrontend.Type, at, $"the type of the elements of an empty {what} is not known here: give the variable its type, or the call its type arguments");

  #endregion

  #region Members

  /// <summary>A property of a collection: <c>size</c>, <c>lastIndex</c> of a list.</summary>
  private IrExpr? CollectionProperty(IrExpr receiver, KMember member) => member.Name switch {
    "size" => Count(receiver),
    "lastIndex" when receiver.Type.IsList => new IrBinary(IrBinaryOp.Subtract, Count(receiver), Integer(1)),
    "keys" or "values" or "entries" when receiver.Type.Kind == IrTypeKind.Map
      => throw Refuse(KotlinFrontend.Memory, member, $"the {member.Name} of a map outside a for loop over them are outside the imported subset"),
    _ => null
  };

  /// <summary>A function of a list, a set or a map the subset has.</summary>
  private IrExpr CollectionMethod(string name, IrExpr receiver, IReadOnlyList<KExpression> arguments, KCall call) {
    var type = receiver.Type;
    var element = type.Element!;
    var key = type.Key ?? element;
    IrExpr Argument(int index, IrType wanted) => this.Coerce(this.Value(this.Expression(arguments[index], wanted)), wanted, arguments[index]);
    IrExpr Op(IrCollectionOp op, IrType result, params IrExpr[] operands) => new IrCollection(op, result, [receiver, .. operands]);
    switch (name, arguments.Count) {
      case ("isEmpty", 0):
        return new IrBinary(IrBinaryOp.Equal, Count(receiver), Integer(0));
      case ("isNotEmpty", 0):
        return new IrBinary(IrBinaryOp.NotEqual, Count(receiver), Integer(0));
      case ("contains", 1):
        return this.CollectionContains(receiver, this.Expression(arguments[0], key), arguments[0]);
      case ("toString", 0):
        return this.CollectionText(receiver, call);
      case ("clear", 0):
        return Op(type.Kind switch { IrTypeKind.List => IrCollectionOp.ListClear, IrTypeKind.Set => IrCollectionOp.SetClear, _ => IrCollectionOp.MapClear }, IrType.Void);
      case ("toList" or "toMutableList", 0) when !type.IsMap():
        return this.Copy(receiver, IrType.List(element));
      case ("toSet" or "toMutableSet", 0) when !type.IsMap():
        return this.Copy(receiver, this.Checked(IrType.Set(element, MapOrder.Insertion), call));
      case ("addAll", 1) when !type.IsMap():
        return this.AddAll(receiver, this.Value(this.Expression(arguments[0], type)), arguments[0]);
      case ("putAll", 1) when type.IsMap():
        return this.PutAll(receiver, this.Value(this.Expression(arguments[0], type)), arguments[0]);
    }

    if (type.IsList) {
      switch (name, arguments.Count) {
        case ("get", 1):
          return this.ListElement(receiver, Argument(0, IrType.I32));
        case ("set", 2):
          return this.ListStore(receiver, Argument(0, IrType.I32), Argument(1, element));
        case ("add", 1):
          return Op(IrCollectionOp.ListAdd, IrType.Void, Argument(0, element));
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
        case ("firstOrNull" or "lastOrNull", 0): {
          var result = Nullable(element, call);
          var list = this.Once(receiver, "list");
          IrExpr at = name == "firstOrNull" ? Integer(0) : new IrBinary(IrBinaryOp.Subtract, Count(list), Integer(1));
          return new IrConditional(new IrBinary(IrBinaryOp.Equal, Count(list), Integer(0)), new IrNone(result), new IrSome(Get(list, at)));
        }
        case ("getOrNull", 1): {
          var result = Nullable(element, call);
          var list = this.Once(receiver, "list");
          var index = this.Once(Argument(0, IrType.I32), "index");
          return new IrConditional(Outside(list, index), new IrNone(result), new IrSome(Get(list, index)));
        }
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
        case ("put", 2):
          return Op(IrCollectionOp.MapPut, IrType.Void, Argument(0, key), Argument(1, element));
        case ("remove", 1):
          return Op(IrCollectionOp.MapRemove, IrType.Bool, Argument(0, key));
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

    throw Refuse(KotlinFrontend.Memory, call, $"the member '{name}' of a {Spelled(type)} is outside the imported subset");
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
      : this.Coerce(this.Value(this.Expression(index.Index, type.Key)), type.Key!, index.Index);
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
    IrExpr Added() => this.Coerce(this.Value(this.Expression(assignment.Value, element)), element, assignment.Value);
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
