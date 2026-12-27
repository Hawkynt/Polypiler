using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The searches of a list by the equality of its elements in Go (#3646): structs, arrays, optional numbers,
/// records and objects. <c>be-go-record-equality.feature</c> compares what the packages find with .NET.
/// </summary>
[TestFixture]
public sealed class ListSearchTests {

  private static readonly IrType _ints = IrType.Array(IrType.I32);

  private static IrStructType Struct(string name, params IrField[] fields) {
    var structure = new IrStructType(name);
    structure.Define(fields);
    return structure;
  }

  private static IrClassType Class(string name, bool isRecord, params IrField[] fields) {
    var type = new IrClassType(name) { IsRecord = isRecord };
    type.Define(fields);
    type.DefineMembers([], [], [], []);
    return type;
  }

  /// <summary>A function that searches a list of an element type for its second parameter, or for a value.</summary>
  private static IrModule Searching(IrCollectionOp op, IrType element, IrExpr? sought = null, params IrTypeDeclaration[] types) {
    var (list, value) = (L("l", IrType.List(element)), L("v", element));
    var search = new IrCollection(op, op is IrCollectionOp.ListContains or IrCollectionOp.ListIncludesSameValueZero ? IrType.Bool : IrType.I32, [R(list), sought ?? R(value)]);
    return new IrModule("M", [Function("f", search.Type, [list, value], new IrReturn(search))]) { Types = types };
  }

  /// <summary>The package of a search, which the verifier admits.</summary>
  private static string Package(IrModule module, string? profile = null) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return Emit(module, profile);
  }

  /// <summary>The test a loop finds the element by.</summary>
  private static string Test(string text) => text.Split("range *l {\n\t\tif ")[1].Split(" {\n")[0];

  [Test]
  public void AStructGoCompares_IsFoundBySlices_AndBeforeThemByALoop() {
    var pair = Struct("Pair", new("x", IrType.I32, false), new("y", IrType.Bool, false));
    var module = Searching(IrCollectionOp.ListIndexOfEquals, IrType.Struct(pair), null, pair);
    Assert.Multiple(() => {
      Assert.That(Package(module, "go1.21"), Does.Contain("return int32(slices.Index(*l, v))"));
      Assert.That(Test(Package(module, "go1.20")), Is.EqualTo("x == v"));
    });
  }

  [TestCase(IrCollectionOp.ListContains), TestCase(IrCollectionOp.ListIndexOfEquals), TestCase(IrCollectionOp.ListIndexOfStrict), TestCase(IrCollectionOp.ListIncludesSameValueZero)]
  public void AnyOtherStruct_IsFoundByItsEquality(IrCollectionOp op) {
    var weight = Struct("Weight", new IrField("value", IrType.F64, false));
    var text = Package(Searching(op, IrType.Struct(weight), null, weight));
    Assert.That(Test(text), Is.EqualTo("plyEqualWeight(x, v)"));
    Assert.That(text, Does.Contain("func plyEqualWeight(a, b Weight) bool {"));
  }

  [TestCase(IrCollectionOp.ListContains), TestCase(IrCollectionOp.ListIndexOfStrict)]
  public void AnArray_IsFoundByItsIdentity(IrCollectionOp op) {
    var module = Searching(op, _ints);
    var n = L("n", IrType.I32);
    var made = Function("make", _ints, [n], new IrReturn(new IrNewArray(_ints, R(n))));
    var text = Package(module with { Functions = [.. module.Functions, made] });
    var nulls = Package(Searching(op, _ints, new IrNull(_ints)) with { Functions = [Searching(op, _ints, new IrNull(_ints)).Functions[0], made] });
    Assert.Multiple(() => {
      Assert.That(Test(text), Is.EqualTo("plySameInt32s(x, v)"));
      Assert.That(text, Does.Contain("make([]int32, n, max(n, 1))"), "an array without elements has an address");
      Assert.That(Test(nulls), Is.EqualTo("x == nil"), "a slice is not comparable, so slices.Contains takes none");
      Assert.That(nulls, Does.Contain("make([]int32, n)"));
    });
  }

  [Test]
  public void AnOptionalNumber_IsFoundByWhatItPointsTo() {
    var (whole, real) = (IrType.Optional(IrType.I32), IrType.Optional(IrType.F64));
    Assert.Multiple(() => {
      Assert.That(Test(Package(Searching(IrCollectionOp.ListContains, whole))), Is.EqualTo("x == v || x != nil && v != nil && *x == *v"));
      Assert.That(Test(Package(Searching(IrCollectionOp.ListIndexOfStrict, whole))), Is.EqualTo("x == v || x != nil && v != nil && *x == *v"));
      Assert.That(Test(Package(Searching(IrCollectionOp.ListIndexOfEquals, real))), Is.EqualTo("x == v || x != nil && v != nil && (*x == *v || *x != *x && *v != *v)"));
      Assert.That(Test(Package(Searching(IrCollectionOp.ListIndexOfStrict, real))), Is.EqualTo("x == nil && v == nil || x != nil && v != nil && *x == *v"), "one pointer to a NaN is not equal to itself");
      Assert.That(Package(Searching(IrCollectionOp.ListContains, whole, new IrNone(whole))), Does.Contain("return slices.Contains(*l, nil)"));
      Assert.That(Test(Package(Searching(IrCollectionOp.ListContains, whole, new IrNone(whole)), "go1.20")), Is.EqualTo("x == nil"));
    });
  }

  [Test]
  public void ARecord_IsFoundByItsFieldsOrByIdentity_AsTheSearchSays() {
    var step = Class("Step", true, new IrField("start", IrType.I32, false));
    var type = IrType.Object(step);
    Assert.Multiple(() => {
      Assert.That(Test(Package(Searching(IrCollectionOp.ListIndexOfEquals, type, null, step))), Is.EqualTo("plyEqualStep(x, v)"));
      Assert.That(Package(Searching(IrCollectionOp.ListIndexOfStrict, type, null, step)), Does.Contain("return int32(slices.Index(*l, v))").And.Not.Contain("plyEqual"));
      Assert.That(Package(Searching(IrCollectionOp.ListContains, type, new IrNull(type), step)), Does.Contain("return slices.Contains(*l, nil)").And.Not.Contain("plyEqual"));
    });
  }

  [Test]
  public void WhatASearchComparesByIdentity_HasASize() {
    var (mark, empty) = (Class("Mark", false), Class("Empty", true));
    var holder = Class("Holder", true, new IrField("mark", IrType.Object(mark), false));
    const string sized = "_ byte";
    Assert.Multiple(() => {
      Assert.That(Package(Searching(IrCollectionOp.ListContains, IrType.Object(mark), null, mark)), Does.Contain(sized));
      Assert.That(Package(Searching(IrCollectionOp.ListContains, IrType.Object(mark), new IrNull(IrType.Object(mark)), mark)), Does.Not.Contain(sized));
      Assert.That(Package(Searching(IrCollectionOp.ListIndexOfStrict, IrType.Object(empty), null, empty)), Does.Contain(sized));
      Assert.That(Package(Searching(IrCollectionOp.ListContains, IrType.Object(empty), null, empty)), Does.Not.Contain(sized), "every two are equal");
      Assert.That(Package(Searching(IrCollectionOp.ListContains, IrType.Object(holder), null, mark, holder)), Does.Contain(sized));
    });
  }

  [Test]
  public void WhatGoCannotCompare_IsRefused() {
    var shown = new IrInterfaceType("IShown");
    shown.DefineMembers([], [], []);
    var record = new IrClassType("Shown") { IsRecord = true };
    record.Inherit(null, [shown]);
    record.Define([]);
    record.DefineMembers([], [], [], []);
    var contract = IrType.Object(shown);
    Assert.Multiple(() => {
      Assert.That(Problems(GoRecordCases.Searching(IrType.Object(IrExceptionClass.Exception))), Has.Some.Contains("PLY2151").And.Some.Contains("StructEquals of the field 'Value'"));
      Assert.That(Problems(Searching(IrCollectionOp.ListContains, contract, null, shown, record)), Has.Some.Contains("ListContains of list<IShown>"));
      Assert.That(Problems(Searching(IrCollectionOp.ListIndexOfStrict, contract, null, shown, record)), Is.Empty, "identity needs no field");
    });
  }

}
