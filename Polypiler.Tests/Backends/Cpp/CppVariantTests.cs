using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The dynamic type in C++ (#4378): <c>PlyVariant</c>, a <c>std::variant</c> of the kinds the module uses. The programs
/// compute what the interpreter computes, and <c>std::bad_cast</c> is its trap.
/// </summary>
[TestFixture]
public sealed class CppVariantTests {

  private static readonly IrType _sequence = IrVariants.PayloadType(IrVariantTag.Sequence)!;
  private static readonly IrType _map = IrVariants.PayloadType(IrVariantTag.Map)!;
  private static readonly IrType _function = IrVariants.PayloadType(IrVariantTag.Function)!;
  private static readonly IrType _box = IrType.Object(UnionCases.Box);

  private static readonly IrVariantTag[] _payloads = [.. IrVariants.Tags.Where(tag => IrVariants.PayloadType(tag) is not null)];

  private static readonly IrLocal _which = L("which", IrType.I32);

  private static IrVariantOf Number(int value) => new(IrVariantTag.I32, I(value));

  private static IrVariantOf Missing(IrVariantTag tag) => new(tag, null);

  private static IrBinary AreEqual(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Equal, left, right);

  private static IrVariantValue As(IrExpr value, IrVariantTag tag) => new(value, tag);

  private static IrIntrinsic ArrayOf(IrType type, params IrExpr[] elements) => new(IrIntrinsicOp.ArrayOf, type, elements);

  private static IrVariantOf Sequence(params IrExpr[] elements) => new(IrVariantTag.Sequence, ArrayOf(_sequence, elements));

  private static IrNew NewBox() => new(_box, UnionCases.Box.Constructors[0], []);

  private static IrFunction Answer(string name, IrExpr condition) => Function(name, IrType.I32, [_which], new IrReturn(new IrConditional(condition, I(1), I(0))));

  /// <summary>A value of a kind, and the question whether another value holds just that.</summary>
  private static (IrExpr Payload, Func<IrExpr, IrExpr> Holds) Sample(IrVariantTag tag) {
    (IrExpr, Func<IrExpr, IrExpr>) Equal(IrExpr value) => (value, read => AreEqual(read, value));
    (IrExpr, Func<IrExpr, IrExpr>) Widened(IrType type, long value) => (C(type, value), read => AreEqual(new IrConvert(IrType.I32, read, IrConversion.Wrap), I(value)));
    return tag switch {
      IrVariantTag.I16 => Widened(IrType.I16, short.MinValue),
      IrVariantTag.I32 => Equal(I(int.MaxValue)),
      IrVariantTag.F32 => Equal(F32(1.5f)),
      IrVariantTag.F64 => Equal(F64(-2.25)),
      IrVariantTag.Currency => Equal(new IrConst(IrVariants.PayloadType(tag)!, 12345678901L)),
      IrVariantTag.Date => Equal(new IrConst(IrVariants.PayloadType(tag)!, IrOperators.Bits(IrType.F64, 36526.5))),
      IrVariantTag.String => (new IrStrConst("text"), read => new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [read, new IrStrConst("text")])),
      IrVariantTag.Bool => (B(true), read => read),
      IrVariantTag.U8 => Widened(IrType.U8, byte.MaxValue),
      IrVariantTag.I64 => Equal(I64(long.MinValue)),
      IrVariantTag.U64 => Equal(U64(ulong.MaxValue)),
      IrVariantTag.BigInt => Equal(new IrBigConst(System.Numerics.BigInteger.Pow(2, 70))),
      IrVariantTag.Decimal => (ArrayOf(IrType.Array(IrType.U32), U(15), U(0), U(0), U(0x00010000)), read => AreEqual(new IrArrayLoad(read, I(3)), U(0x00010000))),
      IrVariantTag.Sequence => (ArrayOf(_sequence, Number(1), Missing(IrVariantTag.Null)), read => AreEqual(new IrVariantTagOf(new IrArrayLoad(read, I(1))), I(1))),
      IrVariantTag.Map => (new IrCollection(IrCollectionOp.MapNew, _map, []), read => AreEqual(new IrCollection(IrCollectionOp.MapCount, IrType.I32, [read]), I(0))),
      IrVariantTag.Function => (new IrFunctionRef(_function, "First"), read => AreEqual(As(new IrInvoke(IrType.Variant, read, [ArrayOf(_sequence, Number(7))]), IrVariantTag.I32), I(7))),
      IrVariantTag.Object => (NewBox(), read => Bin(IrBinaryOp.NotEqual, new IrConditional(new IrIsNull(read), I(1), I(0)), I(1))),
      _ => throw new ArgumentOutOfRangeException(nameof(tag), tag, "a kind that holds nothing")
    };
  }

  /// <summary>A module that makes a value of every kind by its argument and reads it as each one.</summary>
  private static IrModule EveryKind() {
    var arguments = L("arguments", _sequence);
    IrExpr[] made = [.. IrVariants.Tags.Select(tag => new IrVariantOf(tag, IrVariants.PayloadType(tag) is null ? null : Sample(tag).Payload))];
    var body = made.Select((value, index) => (IrStmt)new IrIf(AreEqual(R(_which), I(index)), Block(new IrReturn(value)), null)).Append(new IrReturn(new IrVariantOf(IrVariantTag.Object, new IrNull(_box))));
    IrCall Made() => new("Make", IrType.Variant, [R(_which)]);
    return new IrModule("Kinds", [
      UnionCases.BoxConstructor(),
      Function("First", false, IrType.Variant, [arguments], new IrReturn(new IrArrayLoad(R(arguments), I(0)))),
      Function("Make", IrType.Variant, [_which], [.. body]),
      Function("Kind", IrType.I32, [_which], new IrReturn(new IrVariantTagOf(Made()))),
      Answer("Nothing", new IrIsNull(As(Made(), IrVariantTag.Object))),
      .. _payloads.Select(tag => Answer($"Holds{tag}", Sample(tag).Holds(As(Made(), tag))))
    ]) { Types = [UnionCases.Box] };
  }

  /// <summary>The functions of a number of a module, for each number, by the interpreter and by the program.</summary>
  private static void ComputesTheSame(IrModule module, int numbers, CppProfile profile) {
    Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty);
    var legalized = Legalize(module, profile);
    Assert.That(CppEmitter.Check(legalized, profile).Select(problem => problem.ToString()), Is.Empty);
    var (calls, expected) = (new StringBuilder(), new StringBuilder());
    var name = CppNaming.Snake(module.Name);
    foreach (var function in module.Functions.Where(function => function.IsPublic && function.ReturnType == IrType.I32)) {
      calls.Append(CultureInfo.InvariantCulture, $"  show(\"{function.Name}\", {name}::{CppNaming.Snake(function.Name)});\n");
      expected.Append(function.Name).Append(':');
      for (var number = 0; number < numbers; ++number)
        expected.Append(' ').Append(Outcome(module, function.Name, number));
      expected.Append('\n');
    }

    var output = CompileAndRun(legalized, profile, $$"""
      #include "{{name}}.hpp"
      #include <iostream>
      #include <typeinfo>

      void show(const char* name, std::int32_t (*call)(std::int32_t)) {
        std::cout << name << ':';
        for (std::int32_t number = 0; number < {{numbers.ToString(CultureInfo.InvariantCulture)}}; ++number) {
          try {
            const std::int32_t value = call(number);
            std::cout << ' ' << value;
          } catch (const std::bad_cast&) {
            std::cout << " trap";
          }
        }
        std::cout << '\n';
      }

      int main() {
      {{calls}}}
      """, flags: OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : []);
    Assert.That(output, Is.EqualTo(expected.ToString()));
  }

  private static string Outcome(IrModule module, string function, int number) {
    try {
      return Convert.ToString(Eval(module, function, number), CultureInfo.InvariantCulture)!;
    } catch (IrTrapException trap) when (trap.Trap == IrTrap.InvalidCast) {
      return "trap";
    }
  }

  private static (string Header, string Source) Text(IrModule module, CppProfile? profile = null) {
    Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty);
    var files = CppEmitter.Emit(module, profile ?? CppProfile.Default);
    return (files.Single(file => file.Path.EndsWith(".hpp", StringComparison.Ordinal)).Content, files.Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content);
  }

  private static IEnumerable<string> Refusals(IrModule module) {
    Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty);
    return CppEmitter.Check(module, CppProfile.Default).Select(problem => problem.ToString());
  }

  [TestCaseSource(typeof(CppTestHarness), nameof(AllProfiles)), Category("EndToEnd")]
  public void EveryKind_IsMadeAskedAndRead_AndIsNoOther(CppProfile profile) => ComputesTheSame(EveryKind(), IrVariants.Tags.Count + 1, profile);

  [Test]
  public void TheInterpreter_TrapsForEveryOtherKind() {
    var module = EveryKind();
    Assert.That(_payloads, Has.Length.EqualTo(17));
    foreach (var tag in _payloads)
      Assert.That(Enumerable.Range(0, IrVariants.Tags.Count).Select(which => Outcome(module, $"Holds{tag}", which)),
        Is.EqualTo(IrVariants.Tags.Select(other => other == tag ? "1" : "trap")), $"{tag}");
  }

  /// <summary>Values in every kind of place: a variable, a parameter, a static field, elements, a closure, and a value replaced by a part of itself.</summary>
  private static IrModule Places() {
    var (v, w, items, get) = (L("v", IrType.Variant), L("w", IrType.Variant), L("items", _sequence), L("get", IrType.Function(IrType.Variant)));
    var last = new IrGlobal("last", IrType.Variant, null);
    var first = new IrGlobal("first", IrType.Variant, Number(5));
    IrStmt Return(IrExpr value) => new IrReturn(new IrVariantTagOf(value));
    IrExpr FirstOf(IrExpr value) => new IrArrayLoad(As(value, IrVariantTag.Sequence), I(0));
    return new IrModule("Places", [
      Function("Variable", IrType.I32, [_which],
        new IrDeclare(v, Missing(IrVariantTag.Empty)), new IrIf(AreEqual(R(_which), I(1)), Block(new IrAssign(v, Number(3))), null), Return(R(v))),
      Function("Replaced", false, IrType.I32, [v, _which],
        new IrIf(AreEqual(R(_which), I(1)), Block(new IrAssign(v, new IrVariantOf(IrVariantTag.String, new IrStrConst("a")))), null), Return(R(v))),
      Function("Parameter", IrType.I32, [_which],
        new IrDeclare(w, Number(4)),
        new IrReturn(Bin(IrBinaryOp.Add, new IrCall("Replaced", IrType.I32, [R(w), R(_which)]), As(R(w), IrVariantTag.I32)))),
      Function("StaticField", IrType.I32, [_which],
        new IrGlobalAssign(last, new IrGlobalRef(first)), new IrIf(AreEqual(R(_which), I(1)), Block(new IrGlobalAssign(last, Missing(IrVariantTag.Null))), null), Return(new IrGlobalRef(last))),
      Function("Element", IrType.I32, [_which],
        new IrDeclare(items, new IrNewArray(_sequence, I(3))), new IrStore(new IrLocalRef(items), I(1), Number(1)), Return(new IrArrayLoad(R(items), R(_which)))),
      Function("Closure", IrType.I32, [_which],
        new IrDeclare(v, Number(6)),
        new IrDeclare(get, new IrLambda(get.Type, [v], [], [], Block(new IrReturn(R(v))))),
        new IrAssign(v, Missing(IrVariantTag.Undefined)),
        Return(new IrInvoke(IrType.Variant, R(get), []))),
      Function("PartOfItself", IrType.I32, [_which],
        new IrDeclare(v, Sequence(Sequence(new IrVariantOf(IrVariantTag.String, new IrStrConst("a text that is long enough to be on the heap"))))),
        new IrAssign(v, FirstOf(R(v))), new IrAssign(v, FirstOf(R(v))),
        new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [As(R(v), IrVariantTag.String)])))
    ]) { Globals = [last, first] };
  }

  [TestCaseSource(typeof(CppTestHarness), nameof(AllProfiles)), Category("EndToEnd")]
  public void AValue_IsHeldInEveryPlace(CppProfile profile) => ComputesTheSame(Places(), 3, profile);

  /// <summary>The interpreter gives a variable of the type no value of its own, so the numbers are those of the specification.</summary>
  [Test, Category("EndToEnd")]
  public void ANewPlace_IsEmpty() {
    var (v, items) = (L("v", IrType.Variant), L("items", _sequence));
    var global = new IrGlobal("global", IrType.Variant, null);
    CompileAndRunAllStandards(new IrModule("Fresh", [
      Function("Kinds", IrType.I32, [],
        new IrDeclare(v, null), new IrDeclare(items, new IrNewArray(_sequence, I(2))), new IrStore(R(items), I(0), Missing(IrVariantTag.Null)),
        new IrReturn(Bin(IrBinaryOp.Add, new IrVariantTagOf(R(v)), Bin(IrBinaryOp.Add, new IrVariantTagOf(new IrGlobalRef(global)), new IrVariantTagOf(new IrArrayLoad(R(items), I(1)))))))
    ]) { Globals = [global] }, "#include \"fresh.hpp\"\n#include <iostream>\n\nint main() { std::cout << fresh::kinds(); }\n", output => Assert.That(output, Is.EqualTo("0")));
  }

  /// <summary>Two values that hold one container, object or function, and two that hold equal ones.</summary>
  private static IrModule Identities() {
    IrFunction Same(string name, IrVariantTag tag, IrType type, IrExpr one, IrExpr other) {
      var (held, a, b) = (L("held", type), L("a", IrType.Variant), L("b", IrType.Variant));
      return Function(name, IrType.I32, [_which],
        new IrDeclare(held, one), new IrDeclare(a, new IrVariantOf(tag, R(held))), new IrDeclare(b, new IrVariantOf(tag, R(held))),
        new IrIf(AreEqual(R(_which), I(1)), Block(new IrAssign(b, new IrVariantOf(tag, other))), null),
        new IrReturn(new IrConditional(new IrReferenceEquals(As(R(a), tag), As(R(b), tag)), I(1), I(0))));
    }

    var (items, map, v) = (L("items", _sequence), L("map", _map), L("v", IrType.Variant));
    return new IrModule("Identities", [
      UnionCases.BoxConstructor(),
      Same("Sequences", IrVariantTag.Sequence, _sequence, ArrayOf(_sequence, Number(1)), ArrayOf(_sequence, Number(1))),
      Same("Maps", IrVariantTag.Map, _map, new IrCollection(IrCollectionOp.MapNew, _map, []), new IrCollection(IrCollectionOp.MapNew, _map, [])),
      Same("Objects", IrVariantTag.Object, _box, NewBox(), NewBox()),
      Function("Written", IrType.I32, [_which],
        new IrDeclare(items, ArrayOf(_sequence, Number(1))), new IrDeclare(v, new IrVariantOf(IrVariantTag.Sequence, R(items))),
        new IrStore(new IrVariantValue(R(v), IrVariantTag.Sequence), I(0), Number(8)), new IrReturn(As(new IrArrayLoad(R(items), I(0)), IrVariantTag.I32))),
      Function("Keyed", IrType.I32, [_which],
        new IrDeclare(map, new IrCollection(IrCollectionOp.MapNew, _map, [])), new IrDeclare(v, new IrVariantOf(IrVariantTag.Map, R(map))),
        new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [As(R(v), IrVariantTag.Map), new IrStrConst("k"), Number(9)])),
        new IrReturn(new IrCollection(IrCollectionOp.MapCount, IrType.I32, [R(map)])))
    ]) { Types = [UnionCases.Box] };
  }

  [TestCaseSource(typeof(CppTestHarness), nameof(AllProfiles)), Category("EndToEnd")]
  public void TwoValues_MayHoldOneContainer(CppProfile profile) => ComputesTheSame(Identities(), 2, profile);

  /// <summary>Whether two values hold one function; <paramref name="made"/> is what the first one holds.</summary>
  private static IrModule Functions(IrExpr made) {
    var (arguments, a, b) = (L("arguments", _sequence), L("a", IrType.Variant), L("b", IrType.Variant));
    IrFunction[] named = made is IrFunctionRef ? [Function("First", false, IrType.Variant, [arguments], new IrReturn(new IrArrayLoad(R(arguments), I(0))))] : [];
    return new IrModule("Functions", [
      .. named,
      Function("Same", IrType.I32, [_which],
        new IrDeclare(a, new IrVariantOf(IrVariantTag.Function, made)), new IrDeclare(b, R(a)),
        new IrIf(AreEqual(R(_which), I(1)), Block(new IrAssign(b, new IrVariantOf(IrVariantTag.Function, Constant()))), null),
        new IrReturn(new IrConditional(new IrReferenceEquals(As(R(a), IrVariantTag.Function), As(R(b), IrVariantTag.Function)), I(1), I(0))))
    ]);
  }

  private static IrLambda Constant() => new(_function, [], [L("given", _sequence)], [], Block(new IrReturn(Number(2))));

  [TestCaseSource(typeof(CppTestHarness), nameof(AllProfiles)), Category("EndToEnd")]
  public void TwoValues_MayHoldOneClosure(CppProfile profile) => ComputesTheSame(Functions(Constant()), 2, profile);

  [Test]
  public void AFunctionThatHasAName_IsNotCompared()
    => Assert.That(Refusals(Functions(new IrFunctionRef(_function, "First"))), Has.Some.Contains("PLY1450").And.Some.Contains("a comparison of two functions"));

  [Test]
  public void TwoFunctionsOutsideTheType_AreNotCompared() {
    var (f, g) = (L("f", _function), L("g", _function));
    var module = new IrModule("M", [Function("Same", IrType.Bool, [f, g], new IrReturn(new IrReferenceEquals(R(f), R(g))))]);
    Assert.That(Refusals(module), Has.Some.Contains("a comparison of two functions"));
  }

  [Test]
  public void AFunction_IsComparedWithNone() {
    var f = L("f", _function);
    var module = new IrModule("M", [Function("None", IrType.Bool, [f], new IrReturn(new IrReferenceEquals(R(f), new IrNull(_function))))]);
    Assert.That(Refusals(module), Is.Empty);
  }

  private static IEnumerable<TestCaseData> RootReads() {
    var o = L("o", IrVariants.RootObjectType);
    yield return new TestCaseData(new IrReturn(new IrTypeTest(R(o), _box)), IrType.Bool).SetArgDisplayNames("a type test");
    yield return new TestCaseData(new IrReturn(new IrAsCast(_box, R(o))), _box).SetArgDisplayNames("a cast that may give null");
    yield return new TestCaseData(new IrReturn(new IrCast(_box, R(o))), _box).SetArgDisplayNames("a cast");
  }

  [TestCaseSource(nameof(RootReads))]
  public void AReferenceOfAnyClass_IsNotAskedForItsOwn(IrStmt read, IrType result) {
    var module = new IrModule("M", [UnionCases.BoxConstructor(), Function("Read", result, [L("o", IrVariants.RootObjectType)], read)]) { Types = [UnionCases.Box] };
    Assert.That(Refusals(module), Has.Some.Contains("PLY1450").And.Some.Contains("the class of a reference of any class"));
  }

  [Test]
  public void AnException_IsNoObjectOfTheType() {
    var e = L("e", IrType.Object(IrExceptionClass.Of(IrTrap.InvalidOperation)));
    var module = new IrModule("M", [Function("Boxed", IrType.I32, [e], new IrReturn(new IrVariantTagOf(new IrVariantOf(IrVariantTag.Object, R(e)))))]);
    Assert.That(Refusals(module), Has.Some.Contains("PLY1450").And.Some.Contains("an exception as a value"));
  }

  [Test]
  public void TheType_HasTheKindsTheModuleUses() {
    var v = L("v", IrType.Variant);
    var one = Text(new IrModule("M", [Function("Passed", IrType.Variant, [v], new IrReturn(R(v)))])).Header;
    Assert.That(one, Does.Contain("static constexpr std::int32_t Empty = 0, Null = 1;").And.Contain("std::variant<std::monostate, std::monostate> held{};"));
    Assert.That(one, Does.Contain("PlyVariant passed(const PlyVariant& v);"));
    var compared = Text(new IrModule("M", [Function("IsNumber", IrType.Bool, [v], new IrReturn(AreEqual(new IrVariantTagOf(R(v)), I(5))))]));
    Assert.That(compared.Header, Does.Contain("Empty = 0, Null = 1, F64 = 5;").And.Contain("std::variant<std::monostate, std::monostate, double>"));
    Assert.That(compared.Source, Does.Contain("v.tag() == PlyVariant::F64"));
    var every = Text(EveryKind()).Header;
    Assert.That(every, Does.Contain($"std::array<std::int32_t, {IrVariants.Tags.Count}> kinds"));
  }

  [Test]
  public void ATagInAVariable_IsComparedByName() {
    var (v, tag, later) = (L("v", IrType.Variant), L("tag", IrType.I32), L("later", IrType.I32));
    var text = Text(new IrModule("M", [
      Function("Count", IrType.I32, [v],
        new IrDeclare(tag, new IrVariantTagOf(R(v))), new IrDeclare(later, I(0)), new IrAssign(later, new IrVariantTagOf(R(v))),
        new IrIf(Bin(IrBinaryOp.NotEqual, R(tag), I(8)), Block(new IrReturn(I(1))), null),
        new IrIf(AreEqual(R(later), I(99)), Block(new IrReturn(I(2))), null),
        new IrIf(Bin(IrBinaryOp.Less, R(later), I(3)), Block(new IrReturn(I(3))), null),
        new IrReturn(R(later)))
    ]));
    Assert.That(text.Source, Does.Contain("tag != PlyVariant::String").And.Contain("== 99").And.Contain("< 3"));
    Assert.That(text.Header, Does.Contain("Empty = 0, Null = 1, String = 8;"));
  }

  [Test]
  public void AModuleWithoutTheType_HasNoneOfIt() {
    var x = L("x", IrType.I32);
    var (header, source) = Text(new IrModule("M", [Function("Same", IrType.I32, [x], new IrReturn(R(x)))]));
    Assert.That(header + source, Does.Not.Contain("PlyVariant").And.Not.Contain("ply_any_object"));
  }

  [Test]
  public void AParameterThatIsAssigned_IsACopy() {
    var v = L("v", IrType.Variant);
    var module = new IrModule("M", [Function("Next", IrType.Variant, [v], new IrAssign(v, Number(1)), new IrReturn(R(v)))]);
    Assert.That(Text(module).Header, Does.Contain("PlyVariant next(PlyVariant v);"));
  }

}
