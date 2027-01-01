using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>Maps and sets in the order of the JVM's <c>HashMap</c> (#4578): which are its table and which Go's <c>map</c>, and the loop that asks for changes.</summary>
[TestFixture]
public sealed class HashMapTests {

  private static readonly IrType Table = IrType.Map(IrType.I32, IrType.I32, MapOrder.JavaHash);

  private static readonly IrLocal Key = L("k", IrType.I32);

  private static IrCollection Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrExprStmt Do(IrCollectionOp op, params IrExpr[] arguments) => new(Op(op, op is IrCollectionOp.MapRemove ? IrType.Bool : IrType.Void, arguments));

  /// <summary>A function that walks the keys of a map given to it.</summary>
  private static IrModule Walking(EnumerationMode mode, params IrStmt[] pass) {
    var map = L("d", Table);
    return new IrModule("M", [new IrFunction("f", true, IrType.Void, [map], [Key], Block(new IrForEachCollection(R(map), mode, Key, null, Block(pass))))]);
  }

  private static string OfKotlin(string source) {
    var result = KotlinFrontend.Import("snippet.kt", source);
    Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
    return Emit(result.Module!);
  }

  // Row 8: a loop, an identity and a capacity that may be negative need the table; anything else shows no order.
  [Test]
  public void AMapThatShowsNoOrder_IsGosMap() {
    IrModule Made(IrExpr capacity) => new("M", [Function("f", Table, [L("n", IrType.I32)], new IrReturn(Op(IrCollectionOp.MapNew, Table, capacity)))]);
    var (a, b) = (L("a", Table), L("b", Table));
    Assert.Multiple(() => {
      Assert.That(Emit(Made(I(16))), Does.Contain("return map[int32]int32{}").And.Not.Contain("plyHashMap"));
      Assert.That(Emit(Made(I(0))), Does.Contain("return map[int32]int32{}"));
      Assert.That(Emit(Made(I(-1))), Does.Contain("return plyNewHashMap[int32, int32](-1, plyHashInt32)"));
      Assert.That(Emit(Made(R(L("n", IrType.I32)))), Does.Contain("return plyNewHashMap[int32, int32](n, plyHashInt32)"));
      Assert.That(Emit(new IrModule("M", [Function("f", IrType.Bool, [a, b], new IrReturn(new IrReferenceEquals(R(a), R(b))))])), Does.Contain("func F(a, b *plyHashMap[int32, int32]) bool {"));
    });
  }

  // Row 4: the hash of each type of a key.
  [TestCase("Byte", "int8", "plyHashInt8")]
  [TestCase("Short", "int16", "plyHashInt16")]
  [TestCase("Int", "int32", "plyHashInt32")]
  [TestCase("Long", "int64", "plyHashInt64")]
  [TestCase("Boolean", "bool", "plyHashBool")]
  [TestCase("String", "string", "plyHashString")]
  public void TheTable_TakesTheHashOfItsKeys(string key, string go, string hash) {
    var text = OfKotlin($"fun f(a: {key}): Int {{ val s = HashSet<{key}>(); s.add(a); var n = 0; for (k in s) n++; return n }}");
    Assert.That(text, Does.Contain($"plyNewHashMap[{go}, struct{{}}](16, {hash})").And.Contain($"func {hash}(").And.Contain("for t := s.first(); t != nil; t = s.after(t) {"));
  }

  // Row 6: the count is asked for where a step may come behind a change of the keys.
  [Test]
  public void ALoop_AsksForChanges_WhereAStepMayComeBehindOne() {
    var map = R(L("d", Table));
    const string plain = "for t := d.first(); t != nil; t = d.after(t) {";
    const string counted = "for t, t2 := d.first(), d.changes; t != nil; t = d.next(t, t2) {";
    Assert.Multiple(() => {
      Assert.That(Emit(Walking(EnumerationMode.Checked)), Does.Contain(plain));
      Assert.That(Emit(Walking(EnumerationMode.Checked, Do(IrCollectionOp.MapClear, map), new IrBreak())), Does.Contain(plain));
      Assert.That(Emit(Walking(EnumerationMode.Checked, Do(IrCollectionOp.MapPut, map, I(1), I(1)))), Does.Contain(counted).And.Contain("panic(\"collection modified\")"));
      Assert.That(Emit(Walking(EnumerationMode.Checked, Do(IrCollectionOp.MapRemove, map, R(Key)))), Does.Contain(counted));
      Assert.That(Emit(Walking(EnumerationMode.Checked, Do(IrCollectionOp.MapClear, map))), Does.Contain(counted));
    });
  }

  // Row 9.
  [Test]
  public void ALiveLoop_IsRefused()
    => Assert.That(Problems(Walking(EnumerationMode.Live)), Has.One.Contains("PLY2160").And.One.Contains("a live loop over"));

  // Row 7: the traps of the table are of the classes the IR names, and no other module asks for their texts.
  [TestCase("IllegalStateException", "collection modified")]
  [TestCase("UnsupportedOperationException", "unsupported operation")]
  public void TheTrapsOfTheTable_AreOfTheirClass(string type, string trap) {
    string Of(string body) => OfKotlin($"fun f(a: Int): Int {{ val m = HashMap<Int, Int>(a); m[a] = 1; var n = 0; try {{ {body} }} catch (e: {type}) {{ n = -1 }}; return n }}");
    Assert.Multiple(() => {
      Assert.That(Of("for (k in m.keys) { m[k + 1] = n++ }"), Does.Match($"func plyIs\\w+\\(err error\\) bool {{[^}}]*\"{trap}\""));
      Assert.That(OfKotlin($"fun f(a: Int): Int = try {{ 10 / a }} catch (e: {type}) {{ -1 }}"), Does.Not.Contain(trap));
    });
  }

  // Rows 1 to 7: the interpreter gives for the cases what the JVM does, which the acceptance tests hold Go against.
  [Test]
  public void TheCases_AreThoseOfTheJvm() {
    var result = KotlinFrontend.Import("hashmaps.kt", GoHashMapCases.Source);
    Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
    Assert.That(GoHashMapCases.Calls.Select(call => PrototypeFixture.InterpretedOutcome(result.Module!, call)), Is.EqualTo(GoHashMapCases.Outcomes.Select(outcome => outcome.Expected)));
    Assert.That(GoFixtures.Translate(result.Module!).Problems, Is.Empty);
  }

}
