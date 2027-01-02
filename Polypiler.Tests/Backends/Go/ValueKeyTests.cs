using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>Maps and sets keyed by the value of a class (#4665): what the digest of a key holds, how two keys are compared, and which maps are left as they were.</summary>
[TestFixture]
public sealed class ValueKeyTests {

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

  // Row 1: a struct of the fields, looked up and then compared by the equality of the class.
  [Test]
  public void AKeyOfTwoFields_HasAStructOfThemAsItsDigest() {
    var text = OfKotlin("data class P(val a: Int, val b: String)\nfun f(a: Int): Int { val m = mutableMapOf(P(a, \"x\") to 1); return m[P(1, \"x\")] ?: 0 }");
    Assert.That(text, Does.Contain("type plyKeyOfP struct {\n\tA int32\n\tB string\n}")
      .And.Contain("plyValueMap[*P, plyKeyOfP, int32]{digest: plyDigestP, equal: plySameP}")
      .And.Contain("func plyDigestP(k *P) plyKeyOfP {\n\tvar digest plyKeyOfP\n\tif k != nil {\n\t\tdigest = plyKeyOfP{A: k.A, B: k.B}\n\t}\n\treturn digest\n}")
      .And.Contain("func plySameP(a, b *P) bool {\n\treturn a == b || a != nil && b != nil && "));
  }

  // Row 3: the type of the digest of a key of one field.
  [TestCase("val a: Int", "int32", "k.A")]
  [TestCase("val a: Boolean", "bool", "k.A")]
  [TestCase("val a: String", "string", "k.A")]
  [TestCase("val a: Double", "uint64", "plyKeyBits(k.A)")]
  [TestCase("val a: Float", "uint64", "plyKeyBits(float64(k.A))")]
  [TestCase("val a: Int?", "int32", "plyKeyHeld(k.A)")]
  [TestCase("val a: Double?", "uint64", "plyKeyBits(plyKeyHeld(k.A))")]
  [TestCase("val a: Char", "uint16", "k.A")]
  [TestCase("val a: Plain", "*Plain", "k.A")]
  [TestCase("val a: Inner", "string", "plyDigestInner(k.A)")]
  [TestCase("val a: Inner?", "string", "plyDigestInner(k.A)")]
  [TestCase("val a: Int, val next: P?", "int32", "k.A")]
  [TestCase("val a: Int, val xs: List<Int>", "int32", "k.A")]
  public void AKeyOfOneField_HasTheFieldAsItsDigest(string properties, string digest, string value) {
    var text = OfKotlin($"class Plain(val x: Int)\ndata class Inner(val s: String)\ndata class P({properties})\nfun f(p: P, q: P): Int = linkedSetOf(p, q).size");
    Assert.That(text, Does.Contain($"func plyDigestP(k *P) {digest} {{").And.Contain($"digest = {value}\n"));
  }

  // Row 3: nothing Go compares leaves the keys to their equality.
  [Test]
  public void AKeyOfAListAlone_HasAnEmptyDigest()
    => Assert.That(OfKotlin("data class P(val xs: List<Int>)\nfun f(p: P, q: P): Int = linkedSetOf(p, q).size"), Does.Contain("func plyDigestP(k *P) struct{} {\n\treturn struct{}{}\n}"));

  // Row 4: a type above the classes asks for the class of the key.
  [Test]
  public void AKeyOfAnInterface_IsComparedByItsClass() {
    var text = OfKotlin("sealed interface S\ndata class A(val a: Int) : S\ndata class B(val b: Int) : S\ndata object C : S\nfun f(a: Int): Int = linkedSetOf<S>(A(a), B(1)).size");
    Assert.That(text, Does.Contain("plyValueMap[S, plyKeyOfS, struct{}]{digest: plyDigestS, equal: plySameS}")
      .And.Contain("type plyKeyOfS struct {\n\tA int32\n\tB int32\n\tC *C\n}").And.Contain("digest.A = plyDigestA(x)").And.Contain("digest.C = x"));
  }

  // Row 6: a table of the JVM where the order shows, with the hash of the class.
  [TestCase("for (k in s) n++", "plyNewValueHashMap[*P, struct{}](16, plyHashP, plySameP)", "plyValueMap")]
  [TestCase("n = s.size", "plyValueMap[*P, ", "plyValueHashMap")]
  public void ATableOfTheJvm_IsOneWhereItIsWalked(string body, string expected, string absent) {
    var text = OfKotlin($"data class P(val a: Int, val b: String?)\nfun f(p: P): Int {{ val s = HashSet<P>(); s.add(p); var n = 0; {body}; return n }}");
    Assert.That(text, Does.Contain(expected).And.Not.Contain(absent + "["));
  }

  // A raw string has the line ends of its source file (#4802).
  [TestCase("\n")]
  [TestCase("\r\n")]
  public void TheTableOfTheJvm_ComparesItsKeysWhateverTheLineEndsOfItsText(string lineEnd)
    => Assert.That(GoHelpers.ByValue(GoHelpers.Text(GoHelpers.HashMap).ReplaceLineEndings(lineEnd)),
      Is.EqualTo(GoHelpers.Text(GoHelpers.ValueHashMap)).And.Contain("\tequal func(K, K) bool\n\tsize    int\n").And.Contain("!m.equal(e.key, key)").And.Not.Contain("\r"));

  [Test]
  public void TheHashOfAKey_IsThatOfKotlin()
    => Assert.That(OfKotlin("data class I(val x: Long)\ndata class P(val a: Int, val b: String?, val i: I?)\nfun f(p: P): Int { val s = HashSet<P>(); s.add(p); var n = 0; for (k in s) n++; return n }"),
      Does.Contain("hash = plyHashInt32(k.A)\n\t\thash = 31*hash + plyHashHeld(k.B, plyHashString)\n\t\thash = 31*hash + plyHashI(k.I)\n"));

  [TestCase("Double", "plyHashFloat64(k.A)", "return 0x7FF80000")]
  [TestCase("Float", "plyHashFloat32(k.A)", "return 0x7FC00000")]
  [TestCase("Char", "plyHashUint16(k.A)", "return uint32(key)")]
  public void TheHashOfAField_IsThatOfJava(string type, string hash, string text)
    => Assert.That(OfKotlin($"data class P(val a: {type})\nfun f(p: P): Int {{ val s = HashSet<P>(); s.add(p); var n = 0; for (k in s) n++; return n }}"), Does.Contain("hash = " + hash + "\n").And.Contain(text));

  // A map whose key has no value equality is as it was, beside a class that has one.
  [Test]
  public void AMapKeyedOtherwise_IsAsBefore()
    => Assert.That(OfKotlin("data class P(val a: Int)\nclass Q(val a: Int)\nfun f(q: Q, a: Int): Int { val m = mutableMapOf(a to P(a)); val n = mutableMapOf(q to 1); return m.size + n.size }"),
      Does.Contain("map[int32]*P").And.Contain("map[*Q]int32").And.Not.Contain("plyValueMap"));

  /// <summary>A module that walks a set of objects of the class <c>K</c>, which has a value equality, or of the type above it where another class derives from it.</summary>
  private static IrModule Keyed(MapOrder order, bool derives = false, bool hashes = false, bool removes = false, params IrType[] others) {
    var (top, key, below) = (new IrClassType("Top"), new IrClassType("K"), new IrClassType("Below"));
    var field = new IrField("X", IrType.I32, true);
    IrField[] more = [.. others.Select((type, index) => new IrField("Other" + index, type, true))];
    top.Inherit(null, []);
    key.Inherit(top, []);
    below.Inherit(key, []);
    top.Define([]);
    key.Define([field, .. more]);
    below.Define([]);
    foreach (var type in new[] { top, key, below })
      type.DefineMembers([], [], [], []);

    key.DefineValue("equalK", [field, .. more], null, hashes ? "hashK" : null);
    var (a, b, k) = (L("a", IrType.Object(key)), L("b", IrType.Object(key)), L("k", IrType.Object(derives ? top : key)));
    var (set, item) = (L("s", IrType.Set(k.Type, order)), L("item", k.Type));
    return new IrModule("M", [
      Function("equalK", IrType.Bool, [a, b], new IrReturn(Bin(IrBinaryOp.Equal, new IrFieldLoad(R(a), field), new IrFieldLoad(R(b), field)))),
      Function("hashK", IrType.I32, [a], new IrReturn(new IrFieldLoad(R(a), field))),
      Function("f", IrType.I32, [k],
        new IrDeclare(set, new IrCollection(IrCollectionOp.SetNew, set.Type, [])),
        new IrExprStmt(new IrCollection(removes ? IrCollectionOp.SetRemove : IrCollectionOp.SetAdd, IrType.Bool, [R(set), R(k)])),
        new IrForEachCollection(R(set), EnumerationMode.Checked, item, null, Block()),
        new IrReturn(new IrCollection(IrCollectionOp.SetCount, IrType.I32, [R(set)])))
    ]) { Types = [.. derives ? [top, key, below] : new[] { top, key }, .. others.Select(type => type.ClassType).OfType<IrClassType>().Where(type => !type.IsLibrary)] };
  }

  // Row 1: a class with a hash of its own has that as its digest.
  [Test]
  public void AClassWithAHash_HasItAsItsDigest()
    => Assert.That(Emit(Keyed(MapOrder.Insertion, hashes: true)), Does.Contain("func plyDigestK(k *K) int32 {\n\tif k != nil {\n\t\treturn HashK(k)\n\t}\n\treturn 0\n}"));

  /// <summary>A class of one number that is a record.</summary>
  private static IrType Record() {
    var type = new IrClassType("Rec") { IsRecord = true };
    type.Inherit(null, []);
    type.Define([new IrField("V", IrType.I32, true)]);
    type.DefineMembers([], [], [], []);
    return IrType.Object(type);
  }

  // Row 3: what Go compares otherwise than the equality, or not at all, is in no digest.
  [Test]
  public void AFieldGoComparesOtherwise_IsInNoDigest() {
    IrType[] fields = [Record(), IrType.Object(IrExceptionClass.Exception), IrType.Object(IrVariants.RootObject), IrType.Array(IrType.I32), IrType.BigInt];
    Assert.Multiple(() => {
      foreach (var field in fields)
        Assert.That(Emit(Keyed(MapOrder.Insertion, others: field)), Does.Contain("func plyDigestK(k *K) int32 {").And.Contain("digest = k.X\n"), field.ToString());
    });
  }

  // Row 8.
  [Test]
  public void SlotsThatAreFreed_AreRefused()
    => Assert.Multiple(() => {
      Assert.That(Problems(Keyed(MapOrder.SlotReuse, removes: true)), Has.Some.Contains("PLY2151").And.Some.Contains("keyed by value whose slots are freed"));
      Assert.That(Problems(Keyed(MapOrder.SlotReuse)), Is.Empty);
    });

  [Test]
  public void AClassAnotherDerivesFrom_IsRefusedAsAKey()
    => Assert.That(Problems(Keyed(MapOrder.Insertion, derives: true)), Has.Some.Contains("PLY2151").And.Some.Contains("which another derives from"));

  // Rows 1 to 7: the interpreter gives for the cases what Kotlin does, which the acceptance tests hold Go against.
  [Test]
  public void TheCases_AreThoseOfKotlin() {
    var module = Import(GoValueKeyCases.Source);
    // Of two keys a change made equal the JVM finds the one inserted first, as Go does, and the interpreter the last.
    var shared = GoValueKeyCases.Outcomes.Where(outcome => outcome.Call.Method != "restored").ToList();
    Assert.That(shared.Select(outcome => PrototypeFixture.InterpretedOutcome(module, outcome.Call)), Is.EqualTo(shared.Select(outcome => outcome.Expected)));
    Assert.That(GoFixtures.Translate(module).Problems, Is.Empty);
  }

}
