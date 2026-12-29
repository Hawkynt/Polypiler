using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>The words in the fields of classes and in the globals of a module (#3936).</summary>
public sealed partial class BigWordTests {

  private const string Generator = """
    const STEP = [0x9E3779B97F4A7C15n, 0xBF58476D1CE4E5B9n];
    let drawn = 0n;
    class Xoshiro {
      constructor() { /** @type {bigint} */ this._s0 = 0n; /** @type {bigint} */ this._s1 = 0n; /** @type {bigint[]} */ this._last = [0n, 0n]; }
      /** @param {int32} n */
      fill(n) { this._s0 = (BigInt(n >>> 0) * STEP[0]) & M; this._s1 = xor(this._s0, STEP[1]); }
      /** @returns {bigint} */
      _next() {
        const result = (this._s0 + this._s1) & M;
        const t = (this._s1 << 17n) & M;
        this._s1 = xor(this._s1, this._s0);
        this._s0 = rotl(this._s0, 24) ^ this._s1 ^ t;
        this._last[Number(result & 1n)] = result;
        drawn = (drawn + 1n) & M;
        return result;
      }
      /** @returns {int32} */
      draw() { const next = this._next(); return Number((next ^ this._last[0] ^ drawn) & 0x7FFFFFFFn); }
    }
    export function f(n) { const g = new Xoshiro(); g.fill(n); g.draw(); g.draw(); return g.draw(); }
    """;

  /// <summary>The fields of a type or of arrays of it, as <c>class.field</c>.</summary>
  private static string[] FieldsOf(IrModule module, IrType type) => [.. module.Types.SelectMany(declaration => declaration.Fields.Where(field => Element(field.Type) == type).Select(field => $"{declaration.Name}.{field.Name}"))];

  private static string[] GlobalsOf(IrModule module, IrType type) => [.. module.Globals.Where(global => Element(global.Type) == type).Select(global => global.Name)];

  private static IrType Element(IrType type) => type.Element is { } element ? Element(element) : type;

  /// <summary>The fields are words, or none is; the frontend holds what it knows to be small in a type of its own.</summary>
  private static void HoldsFields(IrModule words, bool isWord) => Assert.That(FieldsOf(words, isWord ? IrType.BigInt : IrType.U64), Is.Empty);

  /// <summary>A class <c>Box</c> with a method, and <c>f</c>, which makes one as <c>box</c>.</summary>
  private static IrModule Boxed(string members, string body, string before = "") => Script(Helpers + $"{before} class Box {{ {members} }} export function f(n) {{ const box = new Box(n); {body} }}");

  [Test]
  public void AGenerator_HoldsItsStateInWords() {
    var module = Script(Helpers + Generator);
    var printed = IrPrinter.Print(module);
    var words = Same(module);
    Assert.That(FieldsOf(words, IrType.U64), Is.EqualTo(new[] { "Xoshiro._s0", "Xoshiro._s1", "Xoshiro._last" }));
    Assert.That(GlobalsOf(words, IrType.BigInt), Is.Empty);
    Assert.That(Text(module), Does.Match(@"s0 +uint64").And.Match(@"last +\[\]uint64").And.Contain("var drawn uint64"));
    Assert.That(IrPrinter.Print(module), Is.EqualTo(printed), "the module given stays as it is");
  }

  [TestCase("0xFFFFFFFFFFFFFFFFn", true)]
  [TestCase("0x10000000000000000n", false)]
  [TestCase("-1n", false)]
  [TestCase("BigInt(n >>> 0)", true)]
  [TestCase("BigInt(n) - 9n", false)]
  public void AFieldAndAGlobal_AreWordsWhereTheirValuesAre(string value, bool isWord) {
    var words = Same(Boxed("constructor(n) { /** @type {bigint} */ this._v = 0n; } fill(n) { this._v = " + value + "; held = " + value + "; } read() { return (this._v >> 1n).toString() + (held >> 1n).toString(); }", "box.fill(n); return box.read();", "let held = 1n;"));
    HoldsFields(words, isWord);
    Assert.That(GlobalsOf(words, isWord ? IrType.BigInt : IrType.U64), Is.Empty);
  }

  [TestCase("this._v & M", true)]
  [TestCase("(this._v * 3n + 1n) & 0xFFFFn", true)]
  [TestCase("this._v >> 1n", false)]
  [TestCase("this._v", false)]
  public void AFieldReadLow_IsAWord(string read, bool isWord) {
    var words = Same(Boxed("constructor(n) { /** @type {bigint} */ this._v = BigInt(n); } add(n) { this._v = this._v * 5n - BigInt(n); } read() { return (" + read + ").toString(); }", "box.add(n); box.add(7); return box.read();"));
    HoldsFields(words, isWord);
  }

  /// <summary>A field a caller of the package can name keeps its type.</summary>
  [TestCase("_v", "read() { return NAME.toString(); }", true)]
  [TestCase("#v", "read() { return NAME.toString(); }", true)]
  [TestCase("v", "read() { return NAME.toString(); }", false)]
  [TestCase("_v", "", false)]
  public void AFieldOthersCanName_KeepsItsType(string name, string method, bool isWord) {
    var declared = name[0] == '#' ? "/** @type {bigint} */ #v = 0n; " : "";
    var words = Same(Boxed(declared + $"constructor(n) {{ /** @type {{bigint}} */ this.{name} = rotl(BigInt(n), 3); }} " + method.Replace("NAME", "this." + name, StringComparison.Ordinal), method == "" ? $"return box.{name}.toString();" : "return box.read();"));
    Assert.That(FieldsOf(words, IrType.U64), Has.Length.EqualTo(isWord ? 1 : 0));
  }

  /// <summary>All arrays that may be one hold one type, whether a field, a global or a variable names them.</summary>
  [TestCase("const w = this._w; w[0] = BigInt(n) & M;", true)]
  [TestCase("const w = this._w; w[0] = BigInt(n) - 7n;", false)]
  [TestCase("this._w = table;", true)]
  [TestCase("this._w = table; table[1] = 1n << 64n;", false)]
  [TestCase("const get = () => this._w[0]; get();", false)]
  [TestCase("const fill = () => { table[0] = 5n; }; this._w = table; fill();", false)]
  [TestCase("this._w = this.give();", false)]
  public void AnArrayInAField_IsOneWithTheOthers(string body, bool isWord) {
    var words = Same(Boxed("constructor(n) { /** @type {bigint[]} */ this._w = [1n, 2n]; } /** @returns {bigint[]} */ give() { return [3n, 4n]; } /** @param {int32} n */ fill(n) { " + body + " } read() { return (this._w[0] >> 1n).toString() + (this._w[1] >> 1n).toString(); }", "box.fill(n); return box.read() + table.length;", "const table = [5n, 6n];"));
    HoldsFields(words, isWord);
  }

  /// <summary>A method no caller of the package can name gives a word, one it can keeps its signature.</summary>
  [TestCase("_next", true)]
  [TestCase("next", false)]
  public void AMethodNobodyElseCanName_GivesAWord(string name, bool isWord) {
    var words = Same(Boxed($"constructor(n) {{ /** @type {{bigint}} */ this._v = rotl(BigInt(n), 3); }} /** @returns {{bigint}} */ {name}() {{ return this._v; }} read() {{ return this.{name}().toString(); }}", "return box.read();"));
    Assert.That(words.Functions.Single(function => function.Name.EndsWith(name, StringComparison.Ordinal)).ReturnType, Is.EqualTo(isWord ? IrType.U64 : IrType.BigInt));
  }

  /// <summary>The first value of a global calls functions and reads other globals; one of another type reads words too.</summary>
  [Test]
  public void TheInitializerOfAGlobal_ComputesOnWords() {
    var (v, first, table, low, unused) = (L("v", IrType.BigInt), new IrGlobal("first", IrType.BigInt, new IrBigConst(ulong.MaxValue)), "table", "low", new IrGlobal("unused", IrType.BigInt, null));
    var twice = Own("twice", IrType.BigInt, [v], new IrReturn(Masked(Bin(IrBinaryOp.Multiply, R(v), new IrBigConst(2)))));
    var words = new IrGlobal(table, IrType.Array(IrType.BigInt), new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.BigInt), [new IrGlobalRef(first), new IrCall("twice", IrType.BigInt, [new IrGlobalRef(first)])]));
    var number = new IrGlobal(low, IrType.U32, new IrConvert(IrType.U32, new IrGlobalRef(first)));
    var read = new IrArrayLoad(new IrGlobalRef(words), Bin(IrBinaryOp.And, R(_count), I(1)));
    var f = Function("f", IrType.BigInt, [_count], new IrGlobalAssign(unused, Masked(Drawn64())), new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.ShiftRight, read, I(1)), Bin(IrBinaryOp.Add, new IrGlobalRef(unused), Big(new IrGlobalRef(number))))));
    var module = Same(new IrModule("Words", [f, twice]) { Globals = [first, words, number, unused] });
    Assert.That(GlobalsOf(module, IrType.U64), Is.EqualTo(new[] { "first", "table", "unused" }));
    Assert.That(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes).Any(node => node.Type.IsBigInt), Is.False);
  }

  /// <summary>An object that is not there and an index outside trap as before.</summary>
  [Test]
  public void AFieldOfNoObject_TrapsAsBefore() {
    var (module, type, field) = Declared(_ => { });
    var box = L("box", IrType.Object(type));
    var f = Function("f", IrType.BigInt, [_count], new IrDeclare(box, new IrNull(box.Type)),
      new IrIf(Bin(IrBinaryOp.Greater, R(_count), I(5)), Block(new IrFieldStore(R(box), field, new IrBigConst(5))), null), new IrReturn(Bin(IrBinaryOp.ShiftRight, new IrFieldLoad(R(box), field), I(1))));
    Assert.That(FieldsOf(Same(module with { Functions = [f, .. module.Functions] }), IrType.U64), Is.EqualTo(new[] { "Box.v" }));
  }

  /// <summary>A class <c>Box</c> with a private field of any size and a constructor, and whatever a test adds.</summary>
  private static (IrModule Module, IrClassType Type, IrField Field) Declared(Action<IrClassType> define, IrClassType? type = null, params IrTypeDeclaration[] others) {
    type ??= new("Box") { Visibility = IrVisibility.Public };
    var field = new IrField("v", IrType.BigInt, false) { Visibility = IrVisibility.Private };
    var self = L("self", IrType.Object(type));
    type.Define([field, new("made", IrType.List(IrType.Object(type)), false)]);
    define(type);
    if (!type.HasHierarchy)
      type.Inherit(null, []);
    if (!type.HasMembers)
      type.DefineMembers([new("Box$new")], [new("touch", "Box$touch", false)], [], []);
    return (new("Words", [Own("Box$new", IrType.Void, [self], new IrFieldStore(R(self), field, new IrBigConst(7))), Own("Box$touch", IrType.Void, [self], new IrFieldStore(R(self), field, new IrBigConst(9)))]) { Types = [type, .. others] }, type, field);
  }

  private static IrFunction Reading(IrClassType type, IrField field, params IrStmt[] rest) {
    var box = L("box", IrType.Object(type));
    return Function("f", IrType.BigInt, [_count], [new IrDeclare(box, new IrNew(box.Type, type.Constructors[0], [])), new IrFieldStore(R(box), field, Masked(Drawn64())), .. rest, new IrReturn(Bin(IrBinaryOp.ShiftRight, new IrFieldLoad(R(box), field), I(1)))]);
  }

  /// <summary>Every class that names the class is declared anew with it, in whatever type it does, and keeps all else it says of itself.</summary>
  [Test]
  public void TheClassesThatNameIt_AreDeclaredAnew() {
    var other = new IrClassType("Other") { IsSealed = true };
    var alone = new IrClassType("Alone");
    var (module, type, field) = Declared(_ => { }, null, other, alone);
    var box = IrType.Object(type);
    IrType[] types = [box, IrType.Array(box), IrType.List(box), IrType.Map(IrType.I32, box, MapOrder.Insertion), IrType.Set(box, MapOrder.Insertion), IrType.Optional(IrType.I32), IrType.Function(box, box), IrType.Union(box, IrType.I32), IrType.Sequence(box, true), IrType.Async(box), IrType.Cursor(box), IrType.Memory(IrType.U8)];
    other.Define([.. types.Select((of, index) => new IrField("f" + index, of, false))]);
    other.Inherit(null, []);
    other.Nest(new("Inner", type));
    other.DefineMembers([], [], [new("P", box) { BackingField = other.Fields[0] }, new("Q", IrType.I32)], []);
    alone.Define([new("n", IrType.I32, false)]);
    alone.Inherit(null, []);
    alone.DefineMembers([], [], [], []);
    var words = GoBigWords.Run(module with { Functions = [Reading(type, field), .. module.Functions] });
    var (made, named) = ((IrClassType)words.Types[0], (IrClassType)words.Types[1]);
    Assert.That(made, Is.Not.SameAs(type));
    Assert.That(made.Constructors, Is.EqualTo(type.Constructors));
    Assert.That(made.Methods, Is.EqualTo(type.Methods));
    Assert.That((named.IsSealed, named.Nesting!.Outer, named.Properties[0].Type.ClassType), Is.EqualTo((true, (IrTypeDeclaration)made, made)));
    Assert.That(named.Properties[0].BackingField, Is.SameAs(named.Fields[0]));
    Assert.That(named.Fields.Select(of => of.Type.ToString()), Is.EqualTo(other.Fields.Select(of => of.Type.ToString())));
    Assert.That(named.Fields.Select(of => of.Type.Equals(types[named.Fields.ToList().IndexOf(of)])), Is.EqualTo(types.Select((_, index) => index is 5 or 11)));
    Assert.That(words.Types[2], Is.SameAs(alone));
  }

  /// <summary>Base classes, values, texts and hash codes, the one instance and static fields go with the class.</summary>
  [Test]
  public void WhatAClassIs_StaysWithIt() {
    var instance = new IrGlobal("instance", IrType.Object(new IrClassType("Unset")), null);
    var derived = new IrClassType("Derived");
    var (module, type, field) = Declared(_ => { }, null, derived);
    var (left, right) = (L("a", IrType.Object(type)), L("b", IrType.Object(type)));
    instance = instance with { Type = IrType.Optional(IrType.I32) };
    var shared = new IrGlobal("shared", IrType.BigInt, new IrBigConst(3));
    derived.Define([new("w", IrType.BigInt, false) { Visibility = IrVisibility.Private }]);
    derived.Inherit(type, []);
    derived.Nest(new("Derived", null));
    derived.DefineMembers([], [], [], [shared]);
    derived.DefineInstance(instance);
    type.DefineValue("equal", [field], "text", "hash");
    var equal = Own("equal", IrType.Bool, [left, right], new IrReturn(Bin(IrBinaryOp.Equal, new IrFieldLoad(R(left), field), new IrFieldLoad(R(right), field))));
    var text = Own("text", IrType.String, [left], new IrReturn(new IrStrConst("box")));
    var hash = Own("hash", IrType.I32, [left], new IrReturn(new IrConvert(IrType.I32, new IrFieldLoad(R(left), field))));
    var words = GoBigWords.Run(module with { Functions = [Reading(type, field), equal, text, hash, .. module.Functions], Globals = [instance, shared] });
    var (made, below) = ((IrClassType)words.Types[0], (IrClassType)words.Types[1]);
    Assert.That((made.Equality, made.Text, made.Hash, made.EqualityFields.Single()), Is.EqualTo(("equal", "text", "hash", made.Fields[0])));
    Assert.That(below.Base, Is.SameAs(made));
    Assert.That(below.Nesting, Is.EqualTo(derived.Nesting));
    Assert.That(below.Instance, Is.SameAs(words.Globals[0]));
    Assert.That(below.StaticFields.Single(), Is.SameAs(words.Globals[1]));
    Assert.That(GlobalsOf(words, IrType.BigInt), Is.EqualTo(new[] { "shared" }), "a static field keeps its type");
  }

  /// <summary>Where something that is not declared anew names the class, its fields keep their types.</summary>
  [TestCase("none", true)]
  [TestCase("struct", false)]
  [TestCase("nested", false)]
  [TestCase("interface", false)]
  [TestCase("nested interface", false)]
  [TestCase("generic class", false)]
  [TestCase("generic argument", false)]
  [TestCase("generic function", false)]
  [TestCase("other struct", true)]
  [TestCase("record", false)]
  [TestCase("property", false)]
  [TestCase("reference", false)]
  public void AClassSomethingElseNames_StaysAsItIs(string kind, bool isWord) {
    static IrGenericOrigin Origin(IrType of) => new("G", ["T"], [of], []);
    var type = new IrClassType("Box") { IsRecord = kind == "record", Origin = kind == "generic class" ? Origin(IrType.I32) : null };
    IrTypeDeclaration other = kind switch {
      "interface" or "nested interface" => new IrInterfaceType("Other"),
      "generic argument" => new IrClassType("Other") { Origin = Origin(IrType.Object(type)) },
      _ => new IrStructType("Other")
    };
    if (other is not IrInterfaceType)
      other.Define(kind == "struct" ? [new("b", IrType.Object(type), false)] : other is IrStructType ? [new("n", IrType.I32, false)] : []);
    if (kind.StartsWith("nested", StringComparison.Ordinal))
      other.Nest(new("Inner", type));
    if (other is IrInterfaceType shape)
      shape.DefineMembers([], kind == "interface" ? [new("B", IrType.Object(type))] : [], []);
    if (other is IrClassType second) {
      second.Inherit(null, []);
      second.DefineMembers([], [], [], []);
    }

    var (module, _, field) = Declared(made => {
      if (kind == "property")
        made.DefineMembers([new("Box$new")], [], [new("V", IrType.BigInt) { BackingField = made.Fields[0] }], []);
    }, type, other);
    var by = L("by", IrType.BigInt) with { Mode = IrLocalMode.Ref };
    var set = Own("set", IrType.Void, [by], new IrRefStore(by, new IrBigConst(3))) with { Origin = kind == "generic function" ? Origin(IrType.Object(type)) : null };
    var f = Reading(type, field, kind == "reference" ? [new IrExprStmt(new IrCall("set", IrType.Void, [new IrRef(new IrFieldLoad(R(L("box", IrType.Object(type))), field))]))] : []);
    var words = GoBigWords.Run(module with { Functions = [f, set, .. module.Functions] });
    Assert.That(FieldsOf(words, IrType.U64), isWord ? Is.EqualTo(new[] { "Box.v" }) : Is.Empty);
    Assert.That(IrInterpreter.Call(words, "f", [5]), Is.EqualTo(IrInterpreter.Call(module with { Functions = [f, set, .. module.Functions] }, "f", [5])));
  }

  /// <summary>The class is renamed in every statement and expression that names it by a variable, a type or itself.</summary>
  [Test]
  public void AClass_IsNamedAnewInEveryNode() {
    var (module, type, field) = Declared(_ => { });
    var box = IrType.Object(type);
    IrLocal Of(string name, IrType? of = null) => L(name, of ?? box);
    var (a, b, item, list, every, by, k, union, sum) = (Of("a"), Of("b"), Of("item"), Of("list", IrType.List(box)), Of("every"), Of("by") with { Mode = IrLocalMode.Ref }, Of("k"), Of("union", IrType.Union(box, IrType.I32)), L("sum", IrType.BigInt));
    var (map, value, key, caught) = (Of("map", IrType.Map(IrType.I32, box, MapOrder.Insertion)), Of("value"), Of("key", IrType.I32), Of("caught", IrType.Object(IrExceptionClass.ArgumentException)));
    IrNew New() => new(box, type.Constructors[0], []);
    IrExpr V(IrExpr of) => new IrFieldLoad(of, field);
    IrStmt Adds(IrExpr of) => new IrAssign(sum, Masked(Bin(IrBinaryOp.Add, R(sum), V(of))));
    var set = Own("set", IrType.Void, [by], new IrRefStore(by, New()), new IrExprStmt(V(new IrRefLoad(by))));
    var lambda = new IrLambda(IrType.Function(IrType.Bool, box), [a], [k], [], Block(new IrReturn(new IrReferenceEquals(R(a), R(k)))));
    var f = Function("f", IrType.BigInt, [_count],
      new IrDeclare(sum, new IrBigConst(0)), new IrDeclare(a, New()), new IrDeclare(b, new IrNull(box)),
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListOf, list.Type, [R(a), New()])),
      new IrExprStmt(new IrCall("set", IrType.Void, [new IrRef(R(a))])),
      new IrExprStmt(new IrBind(b, R(a))),
      new IrForEachCollection(R(list), EnumerationMode.Live, item, null, Block(Adds(R(item)))),
      new IrForEachSequence(every, new IrArraySequence(new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(box), [R(a), R(b)])), Block(Adds(R(every)))),
      new IrDeclare(map, new IrCollection(IrCollectionOp.MapNew, map.Type, [])),
      new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [R(map), I(3), R(b)])),
      new IrForEachCollection(R(map), EnumerationMode.Live, key, value, Block(Adds(R(value)))),
      new IrForEachCollection(R(map), EnumerationMode.Live, null, value, Block(Adds(R(value)))),
      new IrTry(Block(new IrThrow(new IrNew(caught.Type, IrExceptionClass.Constructor(IrExceptionClass.ArgumentException, 1), [new IrStrConst("thrown")]))),
        [new(IrExceptionClass.IndexOutOfRangeException, null, null, Block()), new(IrExceptionClass.ArgumentException, caught, null, Block(Adds(R(b))))], null),
      new IrDeclare(union, new IrUnionOf(union.Type, 0, R(a))),
      new IrIf(new IrInvoke(IrType.Bool, lambda, [R(b)]), Block(Adds(R(b))), null),
      new IrIf(new IrTypeTest(R(b), box), Block(new IrAssign(b, New()), Adds(new IrBlockValue(Block(new IrAssign(a, R(b))), R(a)))), null),
      new IrReturn(Bin(IrBinaryOp.ShiftRight, R(sum), I(1))));
    f = f with { Locals = [.. f.Locals.Append(value).Distinct()] };
    var words = Same(module with { Functions = [f, set, .. module.Functions] });
    Assert.That(FieldsOf(words, IrType.U64), Is.EqualTo(new[] { "Box.v" }));
    Assert.That(words.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Any(node => node.Type.ClassType == type), Is.False);
  }

  /// <summary>A lambda that reads or writes a field, or a block inside it that does, keeps the numbers.</summary>
  [TestCase("this._v = 5n;", "const g = () => this._v; g();", false)]
  [TestCase("this._v = 5n;", "const g = () => { this._v = 6n; }; g();", false)]
  [TestCase("this._v = 5n;", "const g = () => { const h = () => { this._v = 7n; }; h(); }; g();", false)]
  [TestCase("this._v = 5n;", "const g = () => n; g();", true)]
  public void AFieldInALambda_KeepsItsType(string fill, string body, bool isWord) {
    var words = Same(Boxed("constructor(n) { /** @type {bigint} */ this._v = 0n; } /** @param {int32} n */ fill(n) { " + fill + body + " } read() { return (this._v >> 1n).toString(); }", "box.fill(n); return box.read();"));
    HoldsFields(words, isWord);
  }

  /// <summary>The same where the lambda is one of the IR: what it, a lambda in it or a block that is a value in it names is not followed.</summary>
  [TestCase("load", true)]
  [TestCase("store", true)]
  [TestCase("inner store", true)]
  [TestCase("value store", true)]
  [TestCase("global load", false)]
  [TestCase("global store", false)]
  [TestCase("none", null)]
  public void WhatALambdaNames_KeepsItsType(string kind, bool? isField) {
    var (module, type, field) = Declared(_ => { });
    var (box, k) = (L("box", IrType.Object(type)), L("k", IrType.I32));
    var held = new IrGlobal("held", IrType.BigInt, new IrBigConst(3));
    var function = IrType.Function(IrType.I32, IrType.I32);
    var stores = new IrFieldStore(R(box), field, new IrBigConst(4));
    IrLambda Lambda(params IrStmt[] body) => new(function, [box], [k], [], Block([.. body, new IrReturn(R(k))]));
    IrStmt Invoked(IrLambda lambda) => new IrExprStmt(new IrInvoke(IrType.I32, lambda, [I(1)]));
    var lambda = kind switch {
      "load" => Lambda(new IrExprStmt(new IrFieldLoad(R(box), field))),
      "store" => Lambda(stores),
      "inner store" => Lambda(Invoked(Lambda(stores))),
      "value store" => Lambda(new IrExprStmt(new IrBlockValue(Block(stores), R(k)))),
      "global load" => Lambda(new IrExprStmt(new IrGlobalRef(held))),
      "global store" => Lambda(new IrGlobalAssign(held, new IrBigConst(4))),
      _ => Lambda()
    };
    var f = Reading(type, field, Invoked(lambda), new IrFieldStore(R(box), field, Masked(new IrGlobalRef(held))));
    var words = Same(module with { Functions = [f, .. module.Functions], Globals = [held] });
    Assert.That(FieldsOf(words, IrType.U64), isField == true ? Is.Empty : Is.EqualTo(new[] { "Box.v" }));
    Assert.That(GlobalsOf(words, IrType.U64), isField == false ? Is.Empty : Is.EqualTo(new[] { "held" }));
  }

  /// <summary>Programs drawn at random that keep their numbers in fields and globals give what they gave before.</summary>
  [TestCase(0, 4)]
  [TestCase(4, 60, Category = "Slow")]
  [TestCase(60, 110, Category = "Slow")]
  [TestCase(110, 160, Category = "Slow")]
  public void DrawnPrograms_KeepTheValuesOfTheirFields(int first, int end) {
    var (shared, imported) = (0, 0);
    for (var round = first; round < end; ++round)
      if (JavaScriptFrontend.Import("Words.mjs", new Drawn(new Random(round)).Shared()).Module is { } module) {
        ++imported;
        var words = Same(module);
        shared += FieldsOf(words, IrType.U64).Length + GlobalsOf(words, IrType.U64).Length;
      }

    Assert.That(imported, Is.GreaterThan((end - first) / 2), "the frontend takes too few programs");
    Assert.That(shared, Is.GreaterThan((end - first) / 4), "the programs share too few words");
  }

  private sealed partial class Drawn {

    /// <summary>A program whose numbers are two fields, a global and an array in a field or a global.</summary>
    public string Shared() {
      var isGlobal = random.Next(2) == 0;
      var body = Regex.Replace(this.Block(3), @"\b[xyzw]\b", name => name.Value == "z" || (name.Value == "w" && isGlobal) ? "g" + name.Value : "this._" + name.Value);
      return Helpers + this.Functions() + $$"""
        let gz = 0n;
        const gw = [1n, 2n, 3n, 4n];
        class State {
          constructor() { /** @type {bigint} */ this._x = 0n; /** @type {bigint} */ this._y = 0n; /** @type {bigint[]} */ this._w = [1n, 2n, {{this.Constant()}}, 4n]; }
          /** @param {int32} n */
          run(n) {
            this._x = BigInt(n); this._y = {{this.Constant()}}; gz = {{this.Constant()}};
            for (let i = 0; i < 4; ++i) gw[i] = BigInt(i);
            {{body}}
          }
          show() { return this._x.toString() + ' ' + this._y.toString() + ' ' + (gz & M).toString() + ' ' + this._w[0].toString() + ' ' + this._w[2].toString() + ' ' + gw[0].toString() + ' ' + (gw[1] & M).toString(); }
        }
        /** @param {int32} n */
        export function f(n) { const state = new State(); state.run(n); return state.show(); }
        """;
    }

  }

  [Test]
  public void TheFields_ArePartOfO0062_AndDoneOnce() {
    var module = Script(Helpers + Generator);
    Assert.That(Text(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0062" } }), Does.Match(@"s0 +\*big\.Int"));
    Assert.That(Text(module, new TargetPassOptions { Level = OptimizationLevel.None }), Does.Match(@"s0 +\*big\.Int"));
    var once = GoBigWords.Run(GoOperatorCalls.RunOfAnySize(module));
    Assert.That(IrPrinter.Print(GoBigWords.Run(once)), Is.EqualTo(IrPrinter.Print(once)));
  }

}
