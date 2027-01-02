using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>Maps and sets with an optional key (#4894): the type of the key, how a key is made and read, and which maps are left as they were.</summary>
[TestFixture]
public sealed class OptionalKeyTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("snippet.kt", source);
    Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  private static string OfKotlin(string source) {
    var translation = GoFixtures.Translate(Import(source));
    Assert.That(translation.Problems, Is.Empty);
    return string.Join("\n", translation.Files!.Select(file => file.Content));
  }

  // Row 7: the three ways a key is written.
  [TestCase("m[null] = 1", "m[plyOptionalKey[string]{}] = 1")]
  [TestCase("m[\"x\"] = 1", "m[plyOptionalKey[string]{held: \"x\", present: true}] = 1")]
  [TestCase("m[k] = 1", "m[plyOptionalKeyOf(k)] = 1")]
  public void AKey_IsWrittenByWhatIsKnownOfIt(string statement, string expected) {
    var text = OfKotlin($"fun f(k: String?): Int {{ val m = HashMap<String?, Int>(); {statement}; return m.size }}");
    Assert.That(text, Does.Contain("map[plyOptionalKey[string]]int32{}").And.Contain(expected));
  }

  // Row 4: the type of the key by what it holds.
  [TestCase("Int", "int32")]
  [TestCase("Long", "int64")]
  [TestCase("Byte", "int8")]
  [TestCase("Boolean", "bool")]
  [TestCase("E", "int32")]
  public void AKey_HoldsTheValueItself(string type, string expected)
    => Assert.That(OfKotlin($"enum class E {{ X }}\nfun f(k: {type}?): Int {{ val s = mutableSetOf<{type}?>(); s.add(k); return s.size }}"), Does.Contain($"map[plyOptionalKey[{expected}]]struct{{}}{{}}"));

  // Row 4: an object is nil where it is absent, which Go compares as it is.
  [Test]
  public void AnObject_IsItsOwnKey()
    => Assert.That(OfKotlin("class C\nfun f(k: C?): Int { val s = mutableSetOf<C?>(); s.add(k); return s.size }"), Does.Contain("map[*C]struct{}{}").And.Not.Contain("plyOptionalKey"));

  // Row 4: a class that compares by value does so behind an optional as well.
  [Test]
  public void AnObjectComparedByValue_IsFoundByItsDigest()
    => Assert.That(OfKotlin("data class P(val a: Int)\nfun f(k: P?): Int { val s = mutableSetOf<P?>(); s.add(k); return s.size }"), Does.Contain("plyValueMap[*P, int32, struct{}]{digest: plyDigestP, equal: plySameP}").And.Not.Contain("plyOptionalKey"));

  // Row 5: a loop reads the key as the pointer the rest of the function takes.
  [TestCase("LinkedHashMap", "plyOrderedMap[plyOptionalKey[string], int32]{}")]
  [TestCase("HashMap", "plyNewHashMap[plyOptionalKey[string], int32](16, plyHashOptional(plyHashString))")]
  public void AWalkedMap_GivesItsKeysAsPointers(string type, string expected) {
    var text = OfKotlin($"fun f(a: String?): Int {{ val m = {type}<String?, Int>(); m[a] = 1; var n = 0; for ((k, v) in m) if (k == null) n += v; return n }}");
    Assert.That(text, Does.Contain(expected).And.Contain(".key.pointer(), ").And.Contain("k == nil"));
  }

  /// <summary>A module that puts 1, none, 3, takes none away, puts 4 and none, and gives the keys as the digits of a number, 9 for none.</summary>
  private static IrModule Slots(EnumerationMode mode) {
    var key = IrType.Optional(IrType.I32);
    var (set, item, sum) = (L("s", IrType.Set(key, MapOrder.SlotReuse)), L("item", key), L("sum", IrType.I32));
    IrStmt Of(IrCollectionOp op, int? value) => new IrExprStmt(new IrCollection(op, IrType.Bool, [R(set), value is { } some ? new IrSome(I(some)) : new IrNone(key)]));
    return new IrModule("M", [
      Function("f", IrType.I32, [],
        new IrDeclare(set, new IrCollection(IrCollectionOp.SetNew, set.Type, [])),
        new IrDeclare(sum, I(0)),
        Of(IrCollectionOp.SetAdd, 1), Of(IrCollectionOp.SetAdd, null), Of(IrCollectionOp.SetAdd, 3), Of(IrCollectionOp.SetRemove, null), Of(IrCollectionOp.SetAdd, 4), Of(IrCollectionOp.SetAdd, null),
        new IrForEachCollection(R(set), mode, item, null, Block(new IrAssign(sum, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(sum), I(10)), new IrCoalesce(R(item), I(9)))))),
        new IrReturn(R(sum)))
    ]);
  }

  // Row 6: a freed slot is taken by the next key, whatever it holds.
  [TestCase(EnumerationMode.Checked)]
  [TestCase(EnumerationMode.Live)]
  public void TheSlotsOfNet_TakeAnAbsentKey(EnumerationMode mode) {
    var module = Slots(mode);
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [])), Is.EqualTo("1439"));
    Assert.That(Emit(module), Does.Contain("plySlotMap[plyOptionalKey[int32], struct{}]{}").And.Contain(".key.pointer()"));
  }

  // Row 9.
  [Test]
  public void AMapWithoutAnOptionalKey_IsAsItWas()
    => Assert.That(OfKotlin("fun f(a: Int): Int { val m = HashMap<Int, Int>(); m[a] = 1; return m.size }"), Does.Contain("map[int32]int32{}").And.Not.Contain("plyOptionalKey"));

  // Rows 1 to 8: the interpreter gives for the cases what Kotlin does, which the acceptance tests hold Go against.
  [Test]
  public void TheCases_AreThoseOfKotlin() {
    var module = Import(GoOptionalKeyCases.Source);
    Assert.That(GoOptionalKeyCases.Calls.Select(call => PrototypeFixture.InterpretedOutcome(module, call)), Is.EqualTo(GoOptionalKeyCases.Outcomes.Select(outcome => outcome.Expected)));
    Assert.That(GoFixtures.Translate(module).Problems, Is.Empty);
  }

}
