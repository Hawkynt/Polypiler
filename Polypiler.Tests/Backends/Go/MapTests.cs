using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Maps and sets in Go (#3088): Go's own <c>map</c> where no loop of the module walks one of the type,
/// otherwise, and where a key may be a NaN, a map of linked entries. <c>GoMapSteps</c> builds and runs them.
/// </summary>
[TestFixture]
public sealed class MapTests {

  private static readonly IrType Table = IrType.Map(IrType.I32, IrType.I32, MapOrder.Insertion);

  private static readonly IrType Slots = IrType.Map(IrType.I32, IrType.I32, MapOrder.SlotReuse);

  private static readonly IrType Members = IrType.Set(IrType.String, MapOrder.Insertion);

  private static readonly IrLocal Key = L("k", IrType.I32);

  private static readonly IrLocal Value = L("v", IrType.I32);

  private static IrCollection Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrExprStmt Do(IrCollectionOp op, params IrExpr[] arguments) => new(Op(op, IrType.Void, arguments));

  private static IrExprStmt Drop(IrCollectionOp op, params IrExpr[] arguments) => new(Op(op, IrType.Bool, arguments));

  private static string BodyOf(IrModule module, string? profile = null) {
    var text = Emit(module, profile);
    var start = text.IndexOf('\n', text.IndexOf("func F(", StringComparison.Ordinal)) + 1;
    return text[start..text.IndexOf("\n}\n", start, StringComparison.Ordinal)].Replace("\n\t", "\n", StringComparison.Ordinal)[1..];
  }

  private static string Returned(IrExpr value, params IrLocal[] parameters)
    => BodyOf(new IrModule("M", [Function("f", value.Type, parameters, new IrReturn(value))]));

  private static string Text(IrLocal[] parameters, string? profile, params IrStmt[] statements)
    => BodyOf(new IrModule("M", [Function("f", IrType.Void, parameters, statements)]), profile);

  /// <summary>A function that walks a map given to it, after other statements.</summary>
  private static IrModule Walking(IrType type, EnumerationMode mode, IrStmt[] pass, params IrStmt[] before) {
    var map = L("d", type);
    return new IrModule("M", [new IrFunction("f", true, IrType.Void, [map], [Key, Value], Block([.. before, new IrForEachCollection(R(map), mode, Key, type.Key is null ? null : Value, Block(pass))]))]);
  }

  [Test]
  public void AMapNoLoopWalks_IsGosMap() {
    var (m, s) = (L("d", Table), L("s", Members));
    Assert.Multiple(() => {
      Assert.That(Returned(Op(IrCollectionOp.MapNew, Table)), Is.EqualTo("return map[int32]int32{}"));
      Assert.That(Returned(Op(IrCollectionOp.SetNew, Members)), Is.EqualTo("return map[string]struct{}{}"));
      Assert.That(Returned(Op(IrCollectionOp.MapCount, IrType.I32, R(m)), m), Is.EqualTo("return int32(len(d))"));
      Assert.That(Returned(Op(IrCollectionOp.MapGet, IrType.I32, R(m), I(1)), m), Is.EqualTo("return plyMapGet(d, 1)"));
      Assert.That(Returned(Op(IrCollectionOp.MapTryGet, IrType.Optional(IrType.I32), R(m), I(1)), m), Is.EqualTo("return plyMapFind(d, 1)"));
      Assert.That(Returned(Op(IrCollectionOp.MapContainsKey, IrType.Bool, R(m), I(1)), m), Is.EqualTo("return plyMapHas(d, 1)"));
      Assert.That(Returned(Op(IrCollectionOp.MapTryAdd, IrType.Bool, R(m), I(1), I(2)), m), Is.EqualTo("return plyMapTryAdd(d, 1, 2)"));
      Assert.That(Returned(Op(IrCollectionOp.MapRemove, IrType.Bool, R(m), I(1)), m), Is.EqualTo("return plyMapRemove(d, 1)"));
      Assert.That(Returned(Op(IrCollectionOp.SetContains, IrType.Bool, R(s), new IrStrConst("a")), s), Is.EqualTo("return plyMapHas(s, \"a\")"));
      Assert.That(Returned(Op(IrCollectionOp.SetAdd, IrType.Bool, R(s), new IrStrConst("a")), s), Is.EqualTo("return plyMapTryAdd(s, \"a\", struct{}{})"));
    });
  }

  [Test]
  public void AChangeNothingReads_IsAStatement() {
    var (m, s) = (L("d", Table), L("s", Members));
    Assert.Multiple(() => {
      Assert.That(Text([m], null, Do(IrCollectionOp.MapPut, R(m), I(1), I(2))), Is.EqualTo("d[1] = 2"));
      Assert.That(Text([m], null, Do(IrCollectionOp.MapAdd, R(m), I(1), I(2))), Is.EqualTo("plyMapAdd(d, 1, 2)"));
      Assert.That(Text([m], null, Drop(IrCollectionOp.MapTryAdd, R(m), I(1), I(2))), Is.EqualTo("plyMapTryAdd(d, 1, 2)"));
      Assert.That(Text([m], null, Drop(IrCollectionOp.MapRemove, R(m), I(1))), Is.EqualTo("delete(d, 1)"));
      Assert.That(Text([s], null, Drop(IrCollectionOp.SetAdd, R(s), new IrStrConst("a"))), Is.EqualTo("s[\"a\"] = struct{}{}"));
      Assert.That(Text([m], "go1.21", Do(IrCollectionOp.MapClear, R(m))), Is.EqualTo("clear(d)"));
      Assert.That(Text([m], "go1.20", Do(IrCollectionOp.MapClear, R(m))), Is.EqualTo("for k := range d {\n\tdelete(d, k)\n}"));
    });
  }

  [Test]
  public void AMapALoopWalks_KeepsItsOrder() {
    var m = L("d", Table);
    var text = BodyOf(Walking(Table, EnumerationMode.Live, [Do(IrCollectionOp.MapPut, R(m), R(Key), R(Value))],
      Do(IrCollectionOp.MapPut, R(m), I(1), I(2)), Do(IrCollectionOp.MapAdd, R(m), I(3), I(4)), Drop(IrCollectionOp.MapTryAdd, R(m), I(5), I(6)),
      Drop(IrCollectionOp.MapRemove, R(m), I(1)), Do(IrCollectionOp.MapClear, R(m))));
    Assert.That(text, Is.EqualTo("d.put(1, 2)\nd.add(3, 4)\nd.tryAdd(5, 6)\nd.remove(1)\nd.clear()\nfor t := d.first; t != nil; t = d.after(t) {\n\tk, v := t.key, t.value\n\td.put(k, v)\n}"));
    var whole = Emit(Walking(Table, EnumerationMode.Live, []));
    Assert.That(whole, Does.Contain("func F(d *plyOrderedMap[int32, int32]) {").And.Contain("type plyOrderedMap[K comparable, V any] struct {").And.Contain("type plyEntry[K comparable, V any] struct {"));
  }

  /// <summary>A NaN is a key of the IR and none Go's map finds again.</summary>
  [Test]
  public void FloatingPointKeys_TakeTheOrderedMap() {
    var type = IrType.Map(IrType.F64, IrType.I32, MapOrder.SlotReuse);
    var m = L("d", type);
    Assert.Multiple(() => {
      Assert.That(Returned(Op(IrCollectionOp.MapNew, type)), Is.EqualTo("return &plyOrderedMap[float64, int32]{}"));
      Assert.That(Returned(Op(IrCollectionOp.MapCount, IrType.I32, R(m)), m), Is.EqualTo("return int32(d.count)"));
      Assert.That(Returned(Op(IrCollectionOp.MapGet, IrType.I32, R(m), F64(1)), m), Is.EqualTo("return d.get(1.0)"));
      Assert.That(Returned(Op(IrCollectionOp.MapTryGet, IrType.Optional(IrType.I32), R(m), F64(1)), m), Is.EqualTo("return d.lookup(1.0)"));
      Assert.That(Returned(Op(IrCollectionOp.MapContainsKey, IrType.Bool, R(m), F64(1)), m), Is.EqualTo("return d.has(1.0)"));
      Assert.That(Returned(Op(IrCollectionOp.MapRemove, IrType.Bool, R(m), F64(1)), m), Is.EqualTo("return d.remove(1.0)"));
      Assert.That(Returned(Op(IrCollectionOp.SetAdd, IrType.Bool, R(L("s", IrType.Set(IrType.F32, MapOrder.Insertion))), F32(1)), L("s", IrType.Set(IrType.F32, MapOrder.Insertion))), Is.EqualTo("return s.tryAdd(1.0, struct{}{})"));
    });
  }

  /// <summary>An absent object is <c>nil</c>, the zero value Go's map gives for a missing key.</summary>
  [TestCase(false, "return d[1]")]
  [TestCase(true, "return d.value(1.0)")]
  public void AMissingObject_IsNil(bool isFloat, string expected) {
    var box = new IrClassType("Box");
    box.Define([new IrField("Value", IrType.I32, false)]);
    box.DefineMembers([], [], [], []);
    var key = isFloat ? IrType.F64 : IrType.I32;
    var m = L("d", IrType.Map(key, IrType.Object(box), MapOrder.Insertion));
    var value = Op(IrCollectionOp.MapTryGet, IrType.Object(box), R(m), isFloat ? F64(1) : I(1));
    Assert.That(BodyOf(new IrModule("M", [Function("f", value.Type, [m], new IrReturn(value))]) { Types = [box] }), Is.EqualTo(expected));
  }

  /// <summary>Go leaves open whether <c>len(m)</c> is read before a call of the same expression changes the map.</summary>
  [Test]
  public void AReadBeforeAChange_IsTakenFirst() {
    var m = L("d", Table);
    var removed = new IrConditional(Op(IrCollectionOp.MapRemove, IrType.Bool, R(m), I(1)), I(1), I(0));
    Assert.That(Returned(Bin(IrBinaryOp.Add, Op(IrCollectionOp.MapCount, IrType.I32, R(m)), removed), m), Does.StartWith("t2 := int32(len(d))\n"));
    Assert.That(Returned(Bin(IrBinaryOp.Add, Op(IrCollectionOp.MapCount, IrType.I32, R(m)), Op(IrCollectionOp.MapGet, IrType.I32, R(m), I(1))), m), Is.EqualTo("t := int32(len(d))\nreturn t + plyMapGet(d, 1)"));
  }

  [Test]
  public void ALoop_NamesOnlyWhatItsBodyReads_AndEvaluatesTheMapOnce() {
    var m = L("d", Table);
    IrModule Over(IrExpr map, IrLocal? key, IrLocal? value, params IrStmt[] pass)
      => new("M", [new IrFunction("f", true, IrType.Void, [m], [Key, Value], Block(new IrForEachCollection(map, EnumerationMode.Live, key, value, Block(pass))))]);

    var use = Do(IrCollectionOp.MapPut, R(m), I(1), R(Value));
    Assert.Multiple(() => {
      Assert.That(BodyOf(Over(R(m), Key, null)), Is.EqualTo("for t := d.first; t != nil; t = d.after(t) {\n}"));
      Assert.That(BodyOf(Over(R(m), null, Value, use)), Does.Contain("\tv := t.value\n"));
      Assert.That(BodyOf(Over(Op(IrCollectionOp.MapNew, Table), Key, null)), Is.EqualTo("t := &plyOrderedMap[int32, int32]{}\nfor t2 := t.first; t2 != nil; t2 = t.after(t2) {\n}"));
      Assert.That(BodyOf(Over(R(m), Key, null, new IrAssign(m, Op(IrCollectionOp.MapNew, Table)))), Does.StartWith("t := d\nfor t2 := t.first;"));
    });
  }

  [Test]
  public void ALoopInAClosure_IsAWalk() {
    var (m, run) = (L("d", Table), IrType.Function(IrType.Void));
    var walk = new IrLambda(run, [m], [], [Key], Block(new IrForEachCollection(R(m), EnumerationMode.Live, Key, null, Block())));
    var hold = L("hold", run);
    var module = new IrModule("M", [Function("f", IrType.Void, [m], new IrDeclare(hold, walk), new IrExprStmt(new IrInvoke(IrType.Void, R(hold), [])))]);
    Assert.That(Emit(module), Does.Contain("func F(d *plyOrderedMap[int32, int32]) {"));
  }

  [Test]
  public void DotNetsOrder_IsThatOfInsertion_WhileNothingIsRemoved() {
    var m = L("d", Slots);
    var clear = Do(IrCollectionOp.MapClear, R(m));
    var remove = Drop(IrCollectionOp.MapRemove, R(m), I(1));
    var put = Do(IrCollectionOp.MapPut, R(m), I(1), I(1));
    Assert.Multiple(() => {
      Assert.That(Problems(Walking(Slots, EnumerationMode.Checked, [])), Is.Empty);
      Assert.That(Problems(Walking(Slots, EnumerationMode.Checked, [], clear)), Is.Empty);
      Assert.That(Problems(Walking(Slots, EnumerationMode.Live, [put])), Is.Empty);
      Assert.That(Emit(Walking(Slots, EnumerationMode.Checked, [], clear)), Does.Contain("plyOrderedMap").And.Not.Contain("plySlotMap"));
      Assert.That(Emit(Walking(Slots, EnumerationMode.Live, [put])), Does.Not.Contain("plySlotMap"));
      Assert.That(Problems(Walking(Slots, EnumerationMode.Checked, [put])), Has.One.Contains("PLY2160"));
      Assert.That(Problems(Walking(Table, EnumerationMode.Live, [Do(IrCollectionOp.MapPut, R(L("d", Table)), I(1), I(1)), Drop(IrCollectionOp.MapRemove, R(L("d", Table)), I(1))])), Is.Empty);
    });
  }

  // #4441: the slots show where a key was removed, or a live loop goes on behind a Clear.
  [Test]
  public void DotNetsOrder_IsThatOfItsSlots_WhereAKeyIsRemoved() {
    var m = L("d", Slots);
    var clear = Do(IrCollectionOp.MapClear, R(m));
    var remove = Drop(IrCollectionOp.MapRemove, R(m), I(1));
    var put = Do(IrCollectionOp.MapPut, R(m), I(1), R(Value));
    Assert.Multiple(() => {
      Assert.That(BodyOf(Walking(Slots, EnumerationMode.Checked, [], remove)), Is.EqualTo("d.remove(1)\nfor _, t := range d.slots {\n\tif t.freed {\n\t\tcontinue\n\t}\n}"));
      Assert.That(BodyOf(Walking(Slots, EnumerationMode.Checked, [remove])), Does.StartWith("for _, t := range d.slots {"));
      Assert.That(BodyOf(Walking(Slots, EnumerationMode.Live, [put, clear])), Is.EqualTo("for t2 := 0; t2 < len(d.slots); t2++ {\n\tt := d.slots[t2]\n\tif t.freed {\n\t\tcontinue\n\t}\n\tv := t.value\n\td.put(1, v)\n\td.clear()\n}"));
      Assert.That(Problems(Walking(Slots, EnumerationMode.Checked, [put, remove])), Has.One.Contains("PLY2160").And.One.Contains("may insert"));
      Assert.That(Emit(Walking(Slots, EnumerationMode.Checked, [], remove)), Does.Contain("func F(d *plySlotMap[int32, int32]) {").And.Contain("type plySlot[K comparable, V any] struct {").And.Not.Contain("plyOrderedMap"));
      Assert.That(Emit(new("M", [Function("f", IrType.Void, [m], remove)])), Does.Contain("func F(d map[int32]int32) {"));
    });
  }

  /// <summary>Go compares a map with <c>nil</c> alone, so two maps the module compares are held through pointers (#4392).</summary>
  [Test]
  public void TheIdentityOfTwoMaps_IsThatOfTheirPointers() {
    var (a, b) = (L("a", Table), L("b", Table));
    Assert.That(Emit(new IrModule("M", [Function("f", IrType.Bool, [a, b], new IrReturn(new IrReferenceEquals(R(a), R(b))))])), Does.Contain("func F(a, b *plyOrderedMap[").And.Contain("return a == b"));
  }

  /// <summary>O0501 removes the methods nothing calls, and measures the type with those that are left as one helper.</summary>
  [Test]
  public void MethodsNothingCalls_AreRemoved() {
    var files = GoEmitter.Emit(Walking(Table, EnumerationMode.Live, []), GoProfile.Default, FloatMode.Accurate, null, TargetPassOptions.Default).Files;
    var runtime = files.Single(file => file.Path == GoEmitter.RuntimeFile);
    Assert.Multiple(() => {
      Assert.That(runtime.Content, Does.Contain(") after(").And.Not.Contain(") put(").And.Not.Contain(") find("));
      Assert.That(runtime.Helpers.Select(helper => helper.Symbol), Is.EquivalentTo(new[] { "plyEntry", "plyOrderedMap" }));
      Assert.That(runtime.Helpers.Single(helper => helper.Symbol == "plyOrderedMap").Size, Is.GreaterThan(runtime.Helpers.Single(helper => helper.Symbol == "plyEntry").Size));
    });
  }

  /// <summary>The module of every operation, but for the optional struct and the catches of one class (#2960), which Go has not.</summary>
  [TestCase("go1.18")]
  [TestCase("go1.27")]
  public void TheModuleOfEveryOperation_IsWritten(string profile) {
    var whole = CollectionModules.Maps();
    var module = whole with { Functions = [.. whole.Functions.Where(function => function.Name is not ("StructValues" or "Lookups"))] };
    Assert.That(Problems(module, profile), Is.Empty);
  }

}
