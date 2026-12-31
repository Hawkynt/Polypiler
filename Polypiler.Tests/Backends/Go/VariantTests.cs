using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Values of the dynamic type in Go (#4392): an <c>any</c> that holds what Go has for the kind, and types of the package
/// for the kinds it has none for. <c>be-go-variants.feature</c> compares what the packages compute with the interpreter.
/// </summary>
[TestFixture]
public sealed class VariantTests {

  private static readonly IrType _sequence = IrVariants.PayloadType(IrVariantTag.Sequence)!;
  private static readonly IrType _function = IrVariants.PayloadType(IrVariantTag.Function)!;
  private static readonly IrType _box = IrType.Object(UnionCases.Box);
  private static readonly IrLocal _v = L("v", IrType.Variant);

  private static IrVariantOf Of(IrVariantTag tag, IrExpr? value = null) => new(tag, value);

  private static IrStmt Return(IrExpr value) => new IrReturn(value);

  private static IrModule Module(params IrFunction[] functions) => new("M", [UnionCases.BoxConstructor(), .. functions]) { Types = [UnionCases.Box] };

  private static string Text(params IrFunction[] functions) {
    var module = Module(functions);
    Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty);
    return Emit(module);
  }

  /// <summary>What a function returns whose value is one expression of <c>v</c>.</summary>
  private static string Value(IrExpr value) => Text(Function("f", value.Type, [_v], Return(value))).Split("func F(")[1].Split("return ")[1].Split('\n')[0];

  private static IEnumerable<TestCaseData> MadeOfPayloads() {
    yield return new(Of(IrVariantTag.Empty), "nil");
    yield return new(Of(IrVariantTag.Null), "Null{}");
    yield return new(Of(IrVariantTag.Undefined), "Undefined{}");
    yield return new(Of(IrVariantTag.I16, C(IrType.I16, -2)), "int16(-2)");
    yield return new(Of(IrVariantTag.I32, I(5)), "int32(5)");
    yield return new(Of(IrVariantTag.F32, F32(1.5f)), "float32(1.5)");
    yield return new(Of(IrVariantTag.F64, F64(2)), "float64(2.0)");
    yield return new(Of(IrVariantTag.U8, C(IrType.U8, 255)), "uint8(255)");
    yield return new(Of(IrVariantTag.I64, C(IrType.I64, 1)), "int64(1)");
    yield return new(Of(IrVariantTag.U64, C(IrType.U64, 1)), "uint64(1)");
    yield return new(Of(IrVariantTag.Bool, C(IrType.Bool, 1)), "true");
    yield return new(Of(IrVariantTag.String, new IrStrConst("a")), "\"a\"");
    yield return new(Of(IrVariantTag.Currency, C(IrVariants.PayloadType(IrVariantTag.Currency)!, 10000)), "Currency(");
    yield return new(Of(IrVariantTag.Date, C(IrVariants.PayloadType(IrVariantTag.Date)!, 0)), "Date(");
    yield return new(Of(IrVariantTag.Decimal, new IrNewArray(IrVariants.DecimalType, I(4))), "Decimal(make([]uint32, 4))");
    yield return new(Of(IrVariantTag.Sequence, new IrNull(_sequence)), "[]any(nil)");
    yield return new(Of(IrVariantTag.Object, new IrNull(_box)), "(*struct{})(nil)");
  }

  [TestCaseSource(nameof(MadeOfPayloads))]
  public void AValue_HoldsWhatGoHasForItsKind(IrVariantOf made, string text) => Assert.That(Value(made), Does.StartWith(text));

  [TestCase(IrVariantTag.I32, "v.(int32)")]
  [TestCase(IrVariantTag.F64, "v.(float64)")]
  [TestCase(IrVariantTag.String, "v.(string)")]
  [TestCase(IrVariantTag.BigInt, "v.(*big.Int)")]
  [TestCase(IrVariantTag.Currency, "int64(v.(Currency))")]
  [TestCase(IrVariantTag.Date, "float64(v.(Date))")]
  [TestCase(IrVariantTag.Decimal, "[]uint32(v.(Decimal))")]
  [TestCase(IrVariantTag.Sequence, "v.([]any)")]
  [TestCase(IrVariantTag.Map, "v.(map[string]any)")]
  [TestCase(IrVariantTag.Function, "v.(func([]any) any)")]
  [TestCase(IrVariantTag.Object, "plyObject(v)")]
  public void WhatAValueHolds_IsATypeAssertion(IrVariantTag tag, string text) => Assert.That(Value(new IrVariantValue(R(_v), tag)), Is.EqualTo(text));

  [Test]
  public void AValueMadeInPlace_IsAskedAsAnAny()
    => Assert.That(Value(new IrVariantValue(Of(IrVariantTag.String, new IrStrConst("a")), IrVariantTag.I32)), Is.EqualTo("any(\"a\").(int32)"));

  [Test]
  public void TheKind_IsWhatATypeSwitchSays() {
    var text = Text(Function("f", IrType.I32, [_v], Return(new IrVariantTagOf(R(_v)))));
    Assert.That(text, Does.Contain("return plyVariantTag(v)").And.Contain("switch v.(type) {\n\tcase nil:\n\t\treturn 0\n\tcase int16:\n\t\treturn 2\n").And.Contain("panic(\"invalid cast\")"));
    Assert.That(text, Does.Not.Contain("*big.Int").And.Not.Contain("*Box:").And.Not.Contain("type Null"), "only what needs no declaration");
  }

  private static IEnumerable<TestCaseData> Asked() {
    var (kind, later) = (L("kind", IrType.I32), L("later", IrType.I32));
    IrExpr Tag() => new IrVariantTagOf(R(_v));
    yield return new TestCaseData((object)new[] { Return(Bin(IrBinaryOp.Equal, Tag(), I(7))) }).SetArgDisplayNames("at once");
    yield return new TestCaseData((object)new[] { Return(Bin(IrBinaryOp.NotEqual, Tag(), I(7))) }).SetArgDisplayNames("to be another");
    yield return new TestCaseData((object)new[] { new IrDeclare(kind, Tag()), Return(Bin(IrBinaryOp.Equal, R(kind), I(7))) }).SetArgDisplayNames("in a variable");
    yield return new TestCaseData((object)new[] { new IrDeclare(later, I(0)), new IrAssign(later, Tag()), Return(Bin(IrBinaryOp.Equal, R(later), I(7))) }).SetArgDisplayNames("in a variable given later");
    yield return new TestCaseData((object)new[] { new IrSwitch(Tag(), [new([7], false, Block(Return(C(IrType.Bool, 1)))), new([], true, Block(Return(C(IrType.Bool, 0))))]) }).SetArgDisplayNames("by a switch");
  }

  [TestCaseSource(nameof(Asked))]
  public void AKindTheModuleAsksFor_HasItsType(IrStmt[] body)
    => Assert.That(Text(Function("f", IrType.Bool, [_v], body)), Does.Contain("// Date is a point in time as the days since 1899-12-30.\ntype Date float64").And.Contain("case Date:\n\t\treturn 7").And.Not.Contain("type Currency"));

  [Test]
  public void ANumberThatIsNoKind_DeclaresNothing() {
    var n = L("n", IrType.I32);
    Assert.That(Text(Function("f", IrType.Bool, [_v, n], Return(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Equal, R(n), I(7)), Bin(IrBinaryOp.Equal, new IrVariantTagOf(R(_v)), I(99)))))), Does.Not.Contain("type Date"));
  }

  [Test]
  public void ATypeOfTheSource_KeepsItsNameBesideThatOfAKind() {
    var date = new IrStructType("Date");
    date.Define([new IrField("X", IrType.I32, false)]);
    var module = new IrModule("M", [Function("f", IrType.Variant, [], Return(Of(IrVariantTag.Date, C(IrVariants.PayloadType(IrVariantTag.Date)!, 0))))]) { Types = [date] };
    Assert.That(Emit(module), Does.Contain("type Date struct {").And.Contain("type Date2 float64").And.Contain("return Date2("));
  }

  [Test]
  public void AVariable_IsDeclaredAsAnAnyWhereItsValueSaysLess() {
    var (made, read) = (L("made", IrType.Variant), L("read", IrType.Variant));
    var next = Function("next", IrType.Variant, [_v], Return(R(_v)));
    var text = Text(next, Function("f", IrType.Variant, [_v],
      new IrDeclare(made, Of(IrVariantTag.I32, I(1))), new IrDeclare(read, new IrCall("next", IrType.Variant, [R(_v)])),
      new IrIf(Bin(IrBinaryOp.Equal, new IrVariantTagOf(R(read)), I(3)), Block(new IrAssign(made, R(read)), new IrAssign(read, Of(IrVariantTag.Null))), null),
      new IrIf(Bin(IrBinaryOp.Equal, new IrVariantTagOf(R(made)), I(3)), Block(Return(R(read))), null), Return(R(made))));
    Assert.That(text, Does.Contain("var made any = int32(1)").And.Contain("read := Next(v)"));
  }

  [Test]
  public void AnElementGivenToAGenericFunction_IsConverted() {
    var list = L("list", IrType.List(IrType.String));
    var map = L("map", IrVariants.PayloadType(IrVariantTag.Map)!);
    var text = Text(Function("f", IrType.Void, [map, list],
      new IrExprStmt(new IrCollection(IrCollectionOp.MapAdd, IrType.Void, [R(map), new IrStrConst("k"), Of(IrVariantTag.I32, I(1))])),
      new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [R(map), new IrStrConst("k"), Of(IrVariantTag.I32, I(2))]))));
    Assert.That(text, Does.Contain("plyMapAdd(map_, \"k\", any(int32(1)))").And.Contain("map_[\"k\"] = int32(2)"));
  }

  [Test]
  public void AnObject_StaysOneWhereTheReferenceNamesNone() {
    var b = L("b", _box);
    var text = Text(Function("f", IrType.Variant, [b], Return(Of(IrVariantTag.Object, R(b)))), Function("g", IrType.Variant, [], Return(Of(IrVariantTag.Object, new IrNew(_box, UnionCases.Box.Constructors[0], [])))));
    Assert.That(text, Does.Contain("return plyBoxed(plyBoxAsAny(b))").And.Contain("if o == nil {\n\t\treturn (*struct{})(nil)\n\t}\n\treturn o"));
    Assert.That(text.Split("func G() any {")[1].Split("\n}")[0], Does.Not.Contain("plyBoxed"), "a new object is one");
  }

  [Test]
  public void AReferenceOfAnyClass_IsAnAny() {
    var (o, p) = (L("o", IrVariants.RootObjectType), L("p", IrVariants.RootObjectType));
    var text = Text(Function("f", IrVariants.RootObjectType, [o], Return(R(o))), Function("same", IrType.Bool, [o, p], Return(new IrReferenceEquals(R(o), R(p)))),
      Function("none", IrType.Bool, [o], Return(new IrIsNull(R(o)))), Function("box", IrType.Variant, [o], Return(Of(IrVariantTag.Object, R(o)))));
    Assert.That(text, Does.Contain("func F(o any) any {").And.Contain("return o == p").And.Contain("return o == nil").And.Contain("return plyBoxed(o)"));
  }

  [Test]
  public void AReferenceOfAnyClass_IsTakenBackToAClassOfTheModule() {
    var o = L("o", IrVariants.RootObjectType);
    var text = Text(Function("is", IrType.Bool, [o], Return(new IrTypeTest(R(o), _box))), Function("as", _box, [o], Return(new IrAsCast(_box, R(o)))), Function("to", _box, [o], Return(new IrCast(_box, R(o)))));
    Assert.That(text, Does.Contain("return plyAnyAsBox(o) != nil").And.Contain("return plyAnyAsBox(o)").And.Contain("return plyAnyToBox(o)").And.Contain("d, _ := o.(*Box)"));
  }

  [Test]
  public void AClassThePackageDoesNotHave_IsNoTarget() {
    var o = L("o", IrVariants.RootObjectType);
    var error = IrType.Object(IrExceptionClass.Of(IrTrap.InvalidOperation));
    Assert.That(Problems(Module(Function("f", IrType.Bool, [o], Return(new IrTypeTest(R(o), error))))), Has.Some.Contains("PLY2151"));
  }

  [Test]
  public void AnExceptionOfTheLibrary_IsNoObjectOfAnyClass() {
    var e = L("e", IrType.Object(IrExceptionClass.Of(IrTrap.InvalidOperation)));
    Assert.That(Problems(Module(Function("f", IrType.Variant, [e], Return(Of(IrVariantTag.Object, R(e)))))), Has.Some.Contains("PLY2151").And.Some.Contains("an exception of the library as an object of any class"));
  }

  private static IrFunction SameFunctions(IrType type) {
    var (a, b) = (L("a", type), L("b", type));
    return Function("same", IrType.Bool, [a, b], Return(new IrReferenceEquals(R(a), R(b))));
  }

  [Test]
  public void TwoFunctions_AreComparedOnlyWhereTheModuleMakesNone() {
    Assert.That(Text(SameFunctions(_function)), Does.Contain("return plySameFuncs(a, b)").And.Contain("panic(\"identity of two functions\")").And.Contain("return a == nil && b == nil"));
    var made = new IrLambda(_function, [], [L("given", _sequence)], [], Block(Return(Of(IrVariantTag.Empty))));
    Assert.That(Problems(Module(SameFunctions(_function), Function("f", IrType.Variant, [], Return(Of(IrVariantTag.Function, made))))), Has.Some.Contains("PLY2151").And.Some.Contains("identity of two functions"));
    Assert.That(Problems(Module(SameFunctions(IrType.Function(IrType.I32)))), Has.Some.Contains("identity of two functions"), "functions that are no values of the type");
  }

  [Test]
  public void AFunction_IsComparedWithNone() {
    var f = L("f", _function);
    Assert.That(Text(Function("none", IrType.Bool, [f], Return(new IrReferenceEquals(R(f), new IrNull(_function))))), Does.Contain("return f == nil"));
    Assert.That(Text(Function("none", IrType.Bool, [f], Return(new IrReferenceEquals(new IrNull(_function), R(f))))), Does.Contain("nil == f"));
  }

  [Test]
  public void TheTextOfANumberAsVisualBasicWritesIt_HasNoForm() {
    var x = L("x", IrType.F64);
    Assert.That(Problems(Module(Function("f", IrType.String, [x], Return(NumberTextOperations.VisualBasic(R(x), ','))))), Is.Not.Empty);
  }
  private static IEnumerable<TestCaseData> EveryModule() => GoVariantCases.Modules.Keys.SelectMany(values => new[] { "go1.18", "go1.27" }.Select(profile => new TestCaseData(values, profile)));

  /// <summary>The modules the feature runs, written for the oldest and the newest Go.</summary>
  [TestCaseSource(nameof(EveryModule))]
  public void EveryModuleOfTheFeature_IsWritten(string values, string profile) {
    var files = Legalized(GoVariantCases.Modules[values].Make(), profile);
    Assert.That(files.Select(file => file.Content), Has.Some.Contains(" any"));
  }

  [Test]
  public void NoObject_IsAValueThatIsNotEmpty() {
    var text = Text(Function("f", IrType.Variant, [], Return(Of(IrVariantTag.Object, new IrNull(_box)))));
    Assert.That(text, Does.Contain("return (*struct{})(nil)"));
  }

  [Test]
  public void ATextThatMayBeMissing_IsAPointerOnlyWhereTheModuleHasOne() {
    var read = new IrVariantValue(R(_v), IrVariantTag.String);
    var missing = Function("none", IrType.Variant, [], Return(Of(IrVariantTag.String, new IrNull(IrType.String))));
    var isNone = Function("f", IrType.Bool, [_v], Return(new IrIsNull(read)));
    Assert.That(Text(isNone, Function("g", IrType.String, [_v], Return(read with { }))), Does.Contain("return v.(string)").And.Not.Contain("*string"));
    Assert.That(Text(isNone, missing), Does.Contain("return plyText(v) == nil").And.Contain("return plyTextAsAny(nil)"));
  }

  [Test]
  public void AnObjectOfAModuleWithoutClasses_IsNone() {
    var module = new IrModule("M", [Function("f", IrType.Bool, [_v], Return(new IrIsNull(new IrVariantValue(R(_v), IrVariantTag.Object))))]);
    Assert.That(Emit(module), Does.Contain("case *struct{}:\n\t\treturn nil").And.Not.Contain("return v"));
  }

  [Test]
  public void AValueMadeInPlace_IsAnAnyBeforeItIsRead() {
    var x = L("x", IrType.I32);
    var made = new IrBlockValue(Block(new IrDeclare(x, new IrVariantValue(R(_v), IrVariantTag.I32)), new IrAssign(x, Bin(IrBinaryOp.Multiply, R(x), R(x)))), Of(IrVariantTag.I32, R(x)));
    Assert.That(Text(Function("f", IrType.I32, [_v], Return(new IrVariantValue(made, IrVariantTag.I32))) with { Locals = [x] }), Does.Contain("return any(x).(int32)"));
  }

}
