using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Values of the dynamic type for the Go backend (#4392), as modules whose public functions take the number of a case and
/// give an integer: what the interpreter gives is the expected value.
/// </summary>
internal static class GoVariantCases {

  private static readonly IrType _sequence = IrVariants.PayloadType(IrVariantTag.Sequence)!;
  private static readonly IrType _map = IrVariants.PayloadType(IrVariantTag.Map)!;
  private static readonly IrType _function = IrVariants.PayloadType(IrVariantTag.Function)!;
  private static readonly IrType _box = IrType.Object(UnionCases.Box);

  /// <summary>The kinds that hold something.</summary>
  public static IReadOnlyList<IrVariantTag> Payloads { get; } = [.. IrVariants.Tags.Where(tag => IrVariants.PayloadType(tag) is not null)];

  /// <summary>The modules by the name a scenario gives them, with how many cases each has.</summary>
  public static IReadOnlyDictionary<string, (Func<IrModule> Make, int Cases)> Modules { get; } = new Dictionary<string, (Func<IrModule>, int)>(StringComparer.Ordinal) {
    ["of every kind"] = (Kinds, IrVariants.Tags.Count + 1),
    ["in every place"] = (Places, 3),
    ["that hold one container or object"] = (Identities, 2),
    ["that hold objects of a hierarchy"] = (Objects, 4),
    ["whose text may be missing"] = (Texts, 3)
  };

  /// <summary>The calls of a module: every public function that gives an integer, with every case.</summary>
  public static IReadOnlyList<PrototypeCall> Calls(IrModule module, int cases)
    => [.. module.Functions.Where(function => function.IsPublic && function.ReturnType == IrType.I32 && function.Parameters is [{ Type.Kind: IrTypeKind.I32 }])
      .SelectMany(function => Enumerable.Range(0, cases).Select(number => new PrototypeCall(function.Name, [(object)number])))];

  /// <summary>An outcome of Go as the interpreter names it: the type assertion that fails is the cast that is invalid.</summary>
  public static string Outcome(string outcome) => outcome.StartsWith("exception: interface conversion", StringComparison.Ordinal) ? "trap: invalid cast" : outcome;

  private static IrLocal L(string name, IrType type) => new(name, type);

  private static IrLocalRef R(IrLocal local) => new(local);

  private static IrConst I(long value) => new(IrType.I32, value);

  private static IrBlock Block(params IrStmt[] statements) => new(statements);

  private static IrFunction Function(string name, bool isPublic, IrType result, IrLocal[] parameters, params IrStmt[] body)
    => new(name, isPublic, result, parameters, [.. body.OfType<IrDeclare>().Select(declaration => declaration.Local)], new IrBlock(body));

  private static IrFunction Of(string name, IrLocal which, params IrStmt[] body) => Function(name, true, IrType.I32, [which], body);

  private static IrVariantOf Number(int value) => new(IrVariantTag.I32, I(value));

  private static IrVariantOf Text(string value) => new(IrVariantTag.String, new IrStrConst(value));

  private static IrVariantOf Missing(IrVariantTag tag) => new(tag, null);

  private static IrVariantValue As(IrExpr value, IrVariantTag tag) => new(value, tag);

  private static IrBinary AreEqual(IrExpr left, IrExpr right) => new(IrBinaryOp.Equal, left, right);

  private static IrExpr OneIf(IrExpr condition) => new IrConditional(condition, I(1), I(0));

  private static IrIntrinsic ArrayOf(IrType type, params IrExpr[] elements) => new(IrIntrinsicOp.ArrayOf, type, elements);

  private static IrExpr NewMap() => new IrCollection(IrCollectionOp.MapNew, _map, []);

  private static IrExpr CountOf(IrExpr map) => new IrCollection(IrCollectionOp.MapCount, IrType.I32, [map]);

  private static IrNew NewBox() => new(_box, UnionCases.Box.Constructors[0], []);

  /// <summary>A value of a kind, and the question whether another value holds just that.</summary>
  private static (IrExpr Payload, Func<IrExpr, IrExpr> Holds) Sample(IrVariantTag tag) {
    (IrExpr, Func<IrExpr, IrExpr>) Equal(IrExpr value) => (value, read => AreEqual(read, value));
    (IrExpr, Func<IrExpr, IrExpr>) Widened(IrType type, long value) => (new IrConst(type, value), read => AreEqual(new IrConvert(IrType.I32, read, IrConversion.Wrap), I(value)));
    IrConst Word(long value) => new(IrType.U32, value);
    return tag switch {
      IrVariantTag.I16 => Widened(IrType.I16, short.MinValue),
      IrVariantTag.I32 => Equal(I(int.MaxValue)),
      IrVariantTag.F32 => Equal(new IrConst(IrType.F32, IrOperators.Bits(IrType.F32, 1.5f))),
      IrVariantTag.F64 => Equal(new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 2))),
      IrVariantTag.Currency => Equal(new IrConst(IrVariants.PayloadType(tag)!, 12345678901L)),
      IrVariantTag.Date => Equal(new IrConst(IrVariants.PayloadType(tag)!, IrOperators.Bits(IrType.F64, 36526.5))),
      IrVariantTag.String => (new IrStrConst("text"), read => new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [read, new IrStrConst("text")])),
      IrVariantTag.Bool => (new IrConst(IrType.Bool, 1), read => read),
      IrVariantTag.U8 => Widened(IrType.U8, byte.MaxValue),
      IrVariantTag.I64 => Equal(new IrConst(IrType.I64, long.MinValue)),
      IrVariantTag.U64 => Equal(new IrConst(IrType.U64, -1)),
      IrVariantTag.BigInt => Equal(new IrBigConst(BigInteger.Pow(2, 70))),
      IrVariantTag.Decimal => (ArrayOf(IrType.Array(IrType.U32), Word(15), Word(0), Word(0), Word(0x00010000)), read => AreEqual(new IrArrayLoad(read, I(3)), Word(0x00010000))),
      IrVariantTag.Sequence => (ArrayOf(_sequence, Number(1), Missing(IrVariantTag.Null)), read => AreEqual(new IrVariantTagOf(new IrArrayLoad(read, I(1))), I(1))),
      IrVariantTag.Map => (NewMap(), read => AreEqual(CountOf(read), I(0))),
      IrVariantTag.Function => (new IrFunctionRef(_function, "First"), read => AreEqual(As(new IrInvoke(IrType.Variant, read, [ArrayOf(_sequence, Number(7))]), IrVariantTag.I32), I(7))),
      _ => (NewBox(), read => new IrUnary(IrUnaryOp.LogicalNot, new IrIsNull(read)))
    };
  }

  /// <summary>A module that makes a value of every kind, the last an object that is none, and reads it as each one.</summary>
  private static IrModule Kinds() {
    var (which, arguments) = (L("which", IrType.I32), L("arguments", _sequence));
    IrExpr[] made = [.. IrVariants.Tags.Select(tag => new IrVariantOf(tag, IrVariants.PayloadType(tag) is null ? null : Sample(tag).Payload))];
    IrCall Made() => new("Make", IrType.Variant, [R(which)]);
    return new IrModule("Kinds", [
      UnionCases.BoxConstructor(),
      Function("First", false, IrType.Variant, [arguments], new IrReturn(new IrArrayLoad(R(arguments), I(0)))),
      Function("Make", true, IrType.Variant, [which],
        [.. made.Select((value, index) => new IrIf(AreEqual(R(which), I(index)), Block(new IrReturn(value)), null)), new IrReturn(new IrVariantOf(IrVariantTag.Object, new IrNull(_box)))]),
      Of("Kind", which, new IrReturn(new IrVariantTagOf(Made()))),
      Of("Nothing", which, new IrReturn(OneIf(new IrIsNull(As(Made(), IrVariantTag.Object))))),
      .. Payloads.Select(tag => Of($"Holds{tag}", which, new IrReturn(OneIf(Sample(tag).Holds(As(Made(), tag))))))
    ]) { Types = [UnionCases.Box] };
  }

  /// <summary>Values in every kind of place: a variable, a parameter, a global, elements, a map, a choice, a closure, and a value replaced by a part of itself.</summary>
  private static IrModule Places() {
    var which = L("which", IrType.I32);
    var (v, w, x, items, map, get) = (L("v", IrType.Variant), L("w", IrType.Variant), L("x", IrType.F64), L("items", _sequence), L("map", _map), L("get", IrType.Function(IrType.Variant)));
    var last = new IrGlobal("last", IrType.Variant, null);
    var first = new IrGlobal("first", IrType.Variant, Number(5));
    IrStmt KindOf(IrExpr value) => new IrReturn(new IrVariantTagOf(value));
    IrStmt If(int number, params IrStmt[] then) => new IrIf(AreEqual(R(which), I(number)), Block(then), null);
    IrExpr FirstOf(IrExpr value) => new IrArrayLoad(As(value, IrVariantTag.Sequence), I(0));
    return new IrModule("Places", [
      Of("Variable", which, new IrDeclare(v, Missing(IrVariantTag.Empty)), If(1, new IrAssign(v, Number(3))), If(2, new IrAssign(v, Missing(IrVariantTag.Undefined))), KindOf(R(v))),
      Function("Replaced", false, IrType.I32, [v, which], If(1, new IrAssign(v, Text("a"))), KindOf(R(v))),
      Of("Parameter", which, new IrDeclare(w, Number(4)),
        new IrReturn(new IrBinary(IrBinaryOp.Add, new IrCall("Replaced", IrType.I32, [R(w), R(which)]), As(R(w), IrVariantTag.I32)))),
      Of("Global", which, new IrGlobalAssign(last, new IrGlobalRef(first)), If(1, new IrGlobalAssign(last, Missing(IrVariantTag.Null))), KindOf(new IrGlobalRef(last))),
      Of("Element", which, new IrDeclare(items, new IrNewArray(_sequence, I(3))), new IrStore(R(items), I(1), Number(1)), KindOf(new IrArrayLoad(R(items), R(which)))),
      Of("Entry", which, new IrDeclare(map, NewMap()),
        new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [R(map), new IrStrConst("a"), Number(6)])),
        new IrExprStmt(new IrCollection(IrCollectionOp.MapAdd, IrType.Void, [R(map), new IrStrConst("b"), Text("t")])),
        new IrExprStmt(new IrCollection(IrCollectionOp.MapTryAdd, IrType.Bool, [R(map), new IrStrConst("a"), Missing(IrVariantTag.Null)])),
        new IrReturn(new IrBinary(IrBinaryOp.Add, CountOf(R(map)), new IrVariantTagOf(new IrCollection(IrCollectionOp.MapGet, IrType.Variant, [R(map), new IrConditional(AreEqual(R(which), I(1)), new IrStrConst("b"), new IrStrConst("a"))]))))),
      Of("Choice", which, new IrDeclare(x, new IrConvert(IrType.F64, R(which), IrConversion.Wrap)),
        KindOf(new IrConditional(AreEqual(R(which), I(0)), new IrVariantOf(IrVariantTag.F64, R(x)), new IrConditional(AreEqual(R(which), I(1)), Text("one"), Missing(IrVariantTag.Empty))))),
      Of("Closure", which, new IrDeclare(v, Number(6)),
        new IrDeclare(get, new IrLambda(get.Type, [v], [], [], Block(new IrReturn(R(v))))),
        If(1, new IrAssign(v, Missing(IrVariantTag.Undefined))),
        KindOf(new IrInvoke(IrType.Variant, R(get), []))),
      Of("PartOfItself", which,
        new IrDeclare(v, new IrVariantOf(IrVariantTag.Sequence, ArrayOf(_sequence, new IrVariantOf(IrVariantTag.Sequence, ArrayOf(_sequence, Text("inner")))))),
        new IrAssign(v, FirstOf(R(v))), new IrAssign(v, FirstOf(R(v))),
        new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [As(R(v), IrVariantTag.String)]))),
      Of("MadeInPlace", which, new IrReturn(As(new IrVariantOf(IrVariantTag.I32, R(which)), IrVariantTag.I32))),
      Of("MadeAsAnother", which, new IrReturn(As(new IrVariantOf(IrVariantTag.String, new IrStrConst("s")), IrVariantTag.I32))),
      Of("NoSequence", which, new IrReturn(new IrVariantTagOf(new IrVariantOf(IrVariantTag.Sequence, new IrNull(_sequence)))))
    ]) { Globals = [last, first] };
  }

  /// <summary>Values that are a text also where there is none: made of a text, of one that is empty and of <c>null</c>.</summary>
  private static IrModule Texts() {
    var (which, given, last) = (L("which", IrType.I32), L("given", IrType.Variant), new IrGlobal("last", IrType.Variant, new IrVariantOf(IrVariantTag.String, new IrNull(IrType.String))));
    IrExpr Name(IrExpr number) => new IrCall("Name", IrType.String, [number]);
    IrVariantOf Named() => new(IrVariantTag.String, Name(R(which)));
    IrExpr Same(IrExpr left, IrExpr right) => new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [left, right]);
    return new IrModule("Texts", [
      Function("Name", false, IrType.String, [which], new IrIf(AreEqual(R(which), I(0)), Block(new IrReturn(new IrStrConst("a"))), null), new IrIf(AreEqual(R(which), I(1)), Block(new IrReturn(new IrStrConst(""))), null), new IrReturn(new IrNull(IrType.String))),
      Function("IsA", false, IrType.Bool, [given], new IrReturn(Same(As(R(given), IrVariantTag.String), new IrStrConst("a")))),
      Of("Kind", which, new IrReturn(new IrVariantTagOf(Named()))),
      Of("IsNone", which, new IrReturn(OneIf(new IrIsNull(As(Named(), IrVariantTag.String))))),
      Of("IsNamedA", which, new IrReturn(OneIf(new IrCall("IsA", IrType.Bool, [Named()])))),
      Of("IsTheSame", which, new IrReturn(OneIf(Same(As(Named(), IrVariantTag.String), Name(R(which)))))),
      Of("IsNumber", which, new IrReturn(As(Named(), IrVariantTag.I32))),
      Of("NumberAsText", which, new IrReturn(OneIf(new IrCall("IsA", IrType.Bool, [Number(1)])))),
      Of("KindOfTheLast", which, new IrReturn(new IrVariantTagOf(new IrGlobalRef(last)))),
      Of("TheLastIsNone", which, new IrReturn(OneIf(new IrIsNull(As(new IrGlobalRef(last), IrVariantTag.String)))))
    ]) { Globals = [last] };
  }

  /// <summary>Two values that hold one container or object, and two that hold equal ones.</summary>
  private static IrModule Identities() {
    var which = L("which", IrType.I32);
    IrFunction Same(string name, IrVariantTag tag, IrType type, IrExpr one, IrExpr other) {
      var (held, a, b) = (L("held", type), L("a", IrType.Variant), L("b", IrType.Variant));
      return Of(name, which,
        new IrDeclare(held, one), new IrDeclare(a, new IrVariantOf(tag, R(held))), new IrDeclare(b, new IrVariantOf(tag, R(held))),
        new IrIf(AreEqual(R(which), I(1)), Block(new IrAssign(b, new IrVariantOf(tag, other))), null),
        new IrReturn(OneIf(new IrReferenceEquals(As(R(a), tag), As(R(b), tag)))));
    }

    var (items, map, v) = (L("items", _sequence), L("map", _map), L("v", IrType.Variant));
    return new IrModule("Identities", [
      UnionCases.BoxConstructor(),
      Same("Sequences", IrVariantTag.Sequence, _sequence, ArrayOf(_sequence, Number(1)), ArrayOf(_sequence, Number(1))),
      Same("Maps", IrVariantTag.Map, _map, NewMap(), NewMap()),
      Same("Objects", IrVariantTag.Object, _box, NewBox(), NewBox()),
      Same("NoObjects", IrVariantTag.Object, _box, new IrNull(_box), NewBox()),
      Of("Written", which, new IrDeclare(items, ArrayOf(_sequence, Number(1))), new IrDeclare(v, new IrVariantOf(IrVariantTag.Sequence, R(items))),
        new IrStore(As(R(v), IrVariantTag.Sequence), I(0), Number(8)), new IrReturn(As(new IrArrayLoad(R(items), I(0)), IrVariantTag.I32))),
      Of("Keyed", which, new IrDeclare(map, NewMap()), new IrDeclare(v, new IrVariantOf(IrVariantTag.Map, R(map))),
        new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [As(R(v), IrVariantTag.Map), new IrStrConst("k"), Number(9)])),
        new IrReturn(CountOf(R(map))))
    ]) { Types = [UnionCases.Box] };
  }

  /// <summary>Classes that derive from another, an interface and one that stands alone.</summary>
  private const string Hierarchy = """
    public interface INamed { int Id(); }
    public class Animal { public int Legs; public Animal(int legs) { Legs = legs; } public virtual int Sound() { return 1; } }
    public sealed class Dog : Animal, INamed { public Dog() : base(4) { } public override int Sound() { return 2; } public int Id() { return 7; } }
    public sealed class Stone { public int Weight; public Stone(int weight) { Weight = weight; } }
    public static class Zoo {
      private static Animal AnAnimal(int n) { if (n == 0) return new Animal(3); if (n == 1) return new Dog(); return null; }
      private static INamed ANamed(int n) { if (n == 1) return new Dog(); return null; }
      public static int Use(int n) { var a = AnAnimal(n); var i = ANamed(n); var s = new Stone(n); return (a == null ? 0 : a.Sound()) + (i == null ? 0 : i.Id()) + s.Weight; }
    }
    """;

  /// <summary>Objects given as references of their base class and of an interface, taken back to each class: what is not one of it is refused, tested for or <c>null</c>.</summary>
  private static IrModule Objects() {
    var module = PrototypeFixture.Import("Zoo.cs", Hierarchy);
    var which = L("which", IrType.I32);
    IrType Class(string name) => IrType.Object((IrClassType)module.Types.Single(type => type.Name == name));
    var named = IrType.Object((IrInterfaceType)module.Types.Single(type => type.Name == "INamed"));
    var animal = Class("Animal");
    var makers = module.Functions.Where(function => function.Name is "AnAnimal" or "ANamed").ToDictionary(function => function.Name);
    IrExpr Animal() => new IrVariantOf(IrVariantTag.Object, new IrCall("AnAnimal", animal, [R(which)]));
    IrExpr Named() => new IrVariantOf(IrVariantTag.Object, new IrCall("ANamed", named, [R(which)]));
    IrExpr Any(IrExpr value) => As(value, IrVariantTag.Object);
    IrExpr IsNone(IrExpr value) => OneIf(new IrIsNull(value));
    return module with {
      Functions = [
        .. module.Functions,
        Of("KindOfAnimal", which, new IrReturn(new IrVariantTagOf(Animal()))),
        Of("KindOfNamed", which, new IrReturn(new IrVariantTagOf(Named()))),
        Of("LegsOfAnimal", which, new IrReturn(new IrFieldLoad(new IrCast(animal, Any(Animal())), animal.Declaration!.Fields[0]))),
        Of("IsADog", which, new IrReturn(OneIf(new IrTypeTest(Any(Animal()), Class("Dog"))))),
        Of("IsAnAnimal", which, new IrReturn(OneIf(new IrTypeTest(Any(Animal()), animal)))),
        Of("IsNamed", which, new IrReturn(OneIf(new IrTypeTest(Any(Animal()), named)))),
        Of("IsAStone", which, new IrReturn(OneIf(new IrTypeTest(Any(Named()), Class("Stone"))))),
        Of("AsADog", which, new IrReturn(IsNone(new IrAsCast(Class("Dog"), Any(Animal()))))),
        Of("ToADog", which, new IrReturn(IsNone(new IrCast(Class("Dog"), Any(Animal()))))),
        Of("ToAStone", which, new IrReturn(IsNone(new IrCast(Class("Stone"), Any(Animal())))))
      ]
    };
  }

}
