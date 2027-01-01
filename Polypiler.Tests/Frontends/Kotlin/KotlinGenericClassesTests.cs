using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The generic classes of the file in the Kotlin frontend (#2728), one class of the IR per list of
/// type arguments: what a snippet computes in the interpreter, the classes and origins it makes, and
/// what is refused with the code of its family. The fixture <c>GenericClasses.kt</c> holds the
/// behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinGenericClassesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private const string Place = "data class Place<K>(val key: K, val count: Int)\n";

  private const string Box = "class Box<T>(val value: T) {\n  fun get(): T = value\n}\n";

  // The type arguments written in a type, inferred from the arguments - a scalar, a string, a list, an
  // optional, a class of the file, an instantiation - given at the call, named arguments; two type
  // parameters; a data class's text, copy, components and equality; a member that makes its own class;
  // a generic function over an instantiation.
  [TestCase(Place + "fun f(a: Int): String = \"${Place(\"g$a\", a)}\"", 4, "Place(key=g4, count=4)")]
  [TestCase(Place + "fun f(a: Int): String = \"${Place<Long>(a.toLong(), 1)}\"", 4, "Place(key=4, count=1)")]
  [TestCase(Place + "fun f(a: Int): Int {\n  val p: Place<Int> = Place(a, 2)\n  return p.key + p.count\n}", 4, "6")]
  [TestCase(Place + "fun f(a: Int): Int = Place(count = a, key = \"abc\").key.length + a", 4, "7")]
  [TestCase(Place + "fun f(a: Int): String = \"${Place(\"k\", a).copy(count = 9)}\"", 4, "Place(key=k, count=9)")]
  [TestCase(Place + "fun f(a: Int): Int {\n  val (k, c) = Place(a * 2, a)\n  return k + c\n}", 4, "12")]
  [TestCase(Place + "fun f(a: Int): Boolean = Place(\"k\", a) == Place(\"k\", 3)", 3, "true")]
  [TestCase(Place + "fun f(a: Int): Boolean = Place(\"k\", a) == Place(\"k\", 3)", 4, "false")]
  [TestCase(Box + "fun f(a: Int): Int = Box(listOf(a, 2)).get().size + Box(a).get()", 4, "6")]
  [TestCase(Box + "fun f(a: Int): Int {\n  val n: Int? = if (a > 2) a else null\n  return Box(n).get() ?: -1\n}", 1, "-1")]
  [TestCase(Box + "class Item(val n: Int)\nfun f(a: Int): Int = Box(Item(a)).get().n", 5, "5")]
  [TestCase(Box + "fun f(a: Int): Int = Box(Box(a)).get().get() + 1", 5, "6")]
  [TestCase("class Duo<A, B>(val first: A, val second: B) {\n  fun swapped(): Duo<B, A> = Duo(second, first)\n}\nfun f(a: Int): String = Duo(a, \"x\").swapped().first", 5, "x")]
  [TestCase(Place + "fun <K> keyOf(p: Place<K>): K = p.key\nfun f(a: Int): Int = keyOf(Place(a, 0)) + keyOf(Place(\"ab\", 0)).length", 5, "7")]
  [TestCase("class Counter<T>(var last: T?) {\n  var count = 0\n  fun see(x: T) {\n    last = x\n    count += 1\n  }\n}\nfun f(a: Int): Int {\n  val c = Counter<String>(null)\n  c.see(\"q\")\n  c.see(\"r$a\")\n  return c.count + c.last!!.length\n}", 7, "4")]
  [TestCase(Box + "fun f(a: Int): Int = Box(a.toShort()).get() + Box(a.toByte()).get() + Box(a.toFloat()).get().toInt() + Box(a * 0.5).get().toInt() + if (Box(a > 1).get()) 1 else 0", 3, "11")]
  // A Result (#3513) over a type parameter and over an instantiation; a generic class of the file named Result is the file's own, in a list too.
  [TestCase("class Held<T>(val r: Result<T>, val d: T) {\n  fun or(): T = r.getOrDefault(d)\n}\nfun r(a: Int): Result<Int> = if (a > 1) Result.success(a) else Result.failure(IllegalStateException(\"no\"))\nfun f(a: Int): Int = Held<Int>(r(a), 5).or() * 10 + Held<Int>(r(1), 6).or()", 4, "46")]
  [TestCase(Box + "fun r(a: Int): Result<Box<Int>> = if (a > 1) Result.success(Box(a)) else Result.failure(IllegalStateException(\"no\"))\nfun f(a: Int): Int = r(a).fold({ it.get() }, { -1 }) * 10 + r(0).fold({ it.get() }, { -1 })", 4, "39")]
  [TestCase("class Result<T>(val value: T)\nfun g(a: Int): List<Result<Int>> = listOf(Result(a))\nfun f(a: Int): Int = g(a)[0].value", 4, "4")]
  public void GenericClasses_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // One class per list of type arguments, named as the IR names an instantiation, each with the generic class as its origin.
  [Test]
  public void Instantiations_AreOneClassPerTypeArguments() {
    var module = Import(Place + "fun f(a: Int): Int = Place(a, 1).count + Place(a + 1, 2).count + Place(\"s\", 3).count");
    var classes = module.Types.OfType<IrClassType>().ToList();
    Assert.Multiple(() => {
      Assert.That(classes.Select(type => type.Name), Is.EquivalentTo(new[] { "Place<i32>", "Place<str>" }));
      Assert.That(classes.Select(type => type.Origin!.Display).Distinct(), Is.EqualTo(new[] { "Place<K>" }));
      Assert.That(classes.Select(type => type.Origin!.ClassTemplate).Distinct().Count(), Is.EqualTo(1));
      Assert.That(classes.Single(type => type.Name == "Place<str>").Origin!.TypeArguments, Is.EqualTo(new[] { IrType.String }));
    });
  }

  // An instantiation a type names but nothing constructs is still declared; a generic class nothing names makes no class.
  [Test]
  public void Instantiations_AreThoseTheFileNames() {
    var module = Import(Box + "class Unused<T>(val t: T)\nfun none(): List<Box<Long>> = listOf()\nfun f(a: Int): Int = none().size + a");
    Assert.That(module.Types.OfType<IrClassType>().Select(type => type.Name), Is.EqualTo(new[] { "Box<i64>" }));
  }

  [TestCase("class G<T : Comparable<T>>(val t: T)\nfun f(a: Int): Int = G(a).t", "the bound of the type parameter 'T' of 'G'")]
  [TestCase("class G<out T>(val t: T)\nfun f(a: Int): Int = G(a).t", "the variance 'out' of the type parameter 'T' of 'G'")]
  [TestCase("class G<in T>(t: T)", "the variance 'in'")]
  [TestCase("open class G<T>(val t: T)", "the open generic class 'G'")]
  [TestCase("abstract class G<T>(val t: T)", "the abstract generic class 'G'")]
  [TestCase("sealed class G<T>(val t: T)", "the sealed generic class 'G'")]
  [TestCase("open class B\nclass G<T>(val t: T) : B()", "the supertype of the generic class 'G'")]
  [TestCase("class G<T>(val t: T)\nclass H : G<Int>(1)", "the supertype 'G'")]
  [TestCase("interface I<T>", "the generic interface 'I'")]
  [TestCase("class O {\n  class G<T>(val t: T)\n}", "the generic class 'G' inside 'O'")]
  [TestCase("class G<T>(val t: T) {\n  class N\n}", "a class or object inside the generic class 'G'")]
  [TestCase("class G<T>(val t: T) {\n  companion object {\n    val one = 1\n  }\n}", "a class or object inside the generic class 'G'")]
  [TestCase("class G<T>(val t: T) {\n  fun <U> pair(u: U): Int = 1\n}", "the generic function 'pair' of the generic class 'G'")]
  [TestCase("class G<T>(val t: T) {\n  fun m(): Int {\n    fun local(): Int = 1\n    return local()\n  }\n}", "a local function in the generic class 'G'")]
  [TestCase("class G<T>(val t: T) {\n  fun m(): Any = object {}\n}", "an object expression in the generic class 'G'")]
  [TestCase("class G<T, T>(val t: T)", "the generic class 'G' names a type parameter twice")]
  [TestCase("class G<T>(val t: T)\nclass G(val n: Int)", "the name 'G' is declared twice")]
  [TestCase("class G<T>(val t: T)\nclass G<U>(val u: U)", "the name 'G' is declared twice")]
  [TestCase(Box + "fun f(a: Int): Box<Int, Int>? = null", "'Box' takes 1 type arguments, not 2")]
  [TestCase(Box + "fun f(a: Int): Box<*>? = null", "the star projection of the generic class 'Box'")]
  [TestCase(Box + "fun f(a: Int): Box? = null", "the generic class 'Box' is named without its type arguments")]
  [TestCase(Box + "fun f(a: Int): Int = Box<Int, Int>(a).value", "'Box' takes 1 type arguments, not 2")]
  [TestCase("class G<T>(val items: List<T>)\nfun f(a: Int): Int = G(listOf()).items.size", "the type argument 'T' of the constructor call of 'G' is not inferred")]
  [TestCase("class G<T>(val a: T, val b: T)\nfun f(a: Int): Int = G(a, \"x\").a", "the type argument 'T' of the constructor call of 'G' is both Int and String")]
  [TestCase(Place + Box + "fun <T> g(b: Box<T>): T = b.value\nfun f(a: Int): Int = g(Place(a, 1))", "the type argument 'T' of the call of 'g' is not inferred")]
  [TestCase(Place + "fun <K> g(p: Place<K, K>): K = p.key\nfun f(a: Int): Int = g(Place(a, 1))", "the type argument 'K' of the call of 'g' is not inferred")]
  [TestCase("class G(val n: Int)\nclass G<T>(val t: T)", "the name 'G' is declared twice")]
  [TestCase("class G<T> {\n  fun one(): Int = 1\n}\nfun f(a: Int): Int = G().one()", "the type argument 'T' of the constructor call of 'G' is not inferred")]
  [TestCase(Box + "fun f(a: Int): Int = Box(other = a).get()", "the type argument 'T' of the constructor call of 'Box' is not inferred")]
  [TestCase(Box + "fun f(a: Int): Int = Box(a, a).get()", "takes these 2 arguments")]
  [TestCase("class G<T>(val make: () -> T)\nfun f(a: Int): Int = G({ a }).make()", "the type argument 'T' of the constructor call of 'G' is not inferred")]
  [TestCase(Box + "fun f(a: Int): Int = Box(nowhere).get()", "the type argument 'T' of the constructor call of 'Box' is not inferred")]
  [TestCase(Box + "fun f(a: Int): Char = Box('c').get()", "the type argument Char or UShort of the generic class 'Box'")]
  [TestCase(Box + "fun f(a: Int): Int = Box(intArrayOf(a)).get()[0]", "of the generic class 'Box' is outside the imported subset")]
  [TestCase(Box + "fun f(a: Int): Int = Box(Pair(a, \"x\")).get().first", "of the generic class 'Box' is outside the imported subset")]
  [TestCase(Box + "fun f(a: Int): Int {\n  val b: Box<Pair<Int, String>> = Box(Pair(a, \"x\"))\n  return b.get().first\n}", "of the generic class 'Box' is outside the imported subset")]
  [TestCase(Box + "fun r(a: Int): Result<Int> = Result.success(a)\nfun f(a: Int): Int = Box(r(a)).get().getOrDefault(3)", "of the generic class 'Box' is outside the imported subset")]
  [TestCase(Place + "fun f(a: Int): Boolean = Place(\"a\", a) == Place(a, a)", "the comparison of a Place<String> and a Place<Int>")]
  [TestCase(Place + "fun f(a: Int): Boolean {\n  val p: Place<Int>? = if (a > 0) Place(a, a) else null\n  return p is Place<*>\n}", "the star projection of the generic class 'Place'")]
  [TestCase("class G<T>(val t: T) {\n  fun deeper(): Int = G(this).deeper()\n}\nfun f(a: Int): Int = G(a).deeper()", "the instantiations of the generic class 'G' do not end")]
  public void OutsideTheSubset_IsRefusedByName(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  private const string Tally = "class Tally<T>(val first: T) {\n  val m: MutableMap<String, T> = HashMap()\n  fun keys(): String { var t = \"\"; for (k in m.keys) t += \"$k,\"; return t }\n}\n";

  private const string BoxedKeys = "fun f(a: Int): String {\n  val m: MutableMap<String, Int> = HashMap()\n  for (i in 0 until 12 + Box(a).get()) m[\"k$i\"] = Box(i).get()\n  var t = \"\"\n  for (k in m.keys) t += \"$k,\"\n  return t\n}";

  private const string TalliedKeys = "fun f(a: Int): String {\n  val c = Tally(a)\n  for (i in 0 until 12 + a) c.m[\"k$i\"] = i + c.first\n  return c.keys()\n}";

  // A file that needs a round for the instantiations it meets and one for the declared maps a HashMap
  // reaches, in a function and in a field of the instantiated class: the keys come in the JVM's order,
  // across the resize from 16 to 32 (kotlinc 2.4.21 on Temurin 27).
  [TestCase(Box + BoxedKeys, 0, "k0,k1,k2,k3,k4,k5,k11,k6,k10,k7,k8,k9,")]
  [TestCase(Box + BoxedKeys, 1, "k0,k1,k2,k3,k4,k5,k11,k6,k10,k7,k8,k12,k9,")]
  [TestCase(Box + BoxedKeys, 3, "k0,k1,k2,k3,k4,k5,k11,k6,k10,k7,k13,k8,k12,k9,k14,")]
  [TestCase(Tally + TalliedKeys, 0, "k0,k1,k2,k3,k4,k5,k11,k6,k10,k7,k8,k9,")]
  [TestCase(Tally + TalliedKeys, 1, "k0,k1,k2,k3,k4,k5,k11,k6,k10,k7,k8,k12,k9,")]
  [TestCase(Tally + TalliedKeys, 3, "k0,k1,k2,k3,k4,k5,k11,k6,k10,k7,k13,k8,k12,k9,k14,")]
  public void InstancesAndTheJvmsOrder_TakeBothRounds(string source, int a, string expected) {
    var module = Import(source);
    Assert.Multiple(() => {
      Assert.That(IrCollections.JavaHashed(module), Is.Not.Empty);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [a])), Is.EqualTo(expected));
    });
  }

}
