using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// A class or a nullable class where a supertype of it is expected, the covariance of read-only collections and
/// the common supertype of branches and of the elvis operator in the Kotlin frontend (#2921): what a snippet
/// computes in the interpreter, with what <c>kotlinc</c> 2.4.21 printed for the same snippet; the C#; and what is
/// refused.
/// </summary>
[TestFixture]
public sealed class KotlinUpcastsTests {

  private const string Types = "interface F { val n: String }\nclass L(override val n: String) : F\nopen class Item(val id: Int)\nclass Movie(id: Int) : Item(id)\nclass Show(id: Int) : Item(id)\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Types + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Diagnostics(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", Types + source).Diagnostics.Select(diagnostic => diagnostic.ToString()));

  // Each expected text is what kotlinc printed for the same snippet.
  [TestCase("acceptance", "fun p(s: String?): F? = s?.let(::L)\nfun f(): String = \"\" + p(\"a\")?.n + \" \" + (p(null) == null)", "a true")]
  [TestCase("a class to its interface", "fun f(): String { val v: F = L(\"x\"); return v.n }", "x")]
  [TestCase("a nullable local to a nullable interface", "fun q(s: String?): F? { val l: L? = if (s == null) null else L(s); return l }\nfun f(): String = \"\" + q(\"b\")?.n + \" \" + (q(null) == null)", "b true")]
  [TestCase("a nullable argument", "fun g(x: F?): String = x?.n ?: \"none\"\nfun f(): String { val a: L? = L(\"c\"); val b: L? = null; return g(a) + \" \" + g(b) }", "c none")]
  [TestCase("a nullable property", "class Holder(l: L?) { val f: F? = l }\nfun f(): String = \"\" + Holder(L(\"d\")).f?.n + \" \" + (Holder(null).f == null)", "d true")]
  [TestCase("a nullable class to its superclass", "fun f(): String { val m: Movie? = Movie(4); val i: Item? = m; val none: Movie? = null; val j: Item? = none; return \"\" + i?.id + \" \" + (j == null) }", "4 true")]
  [TestCase("elvis of two classes", "fun r(a: Movie?, b: Show?): Item? = a ?: b\nfun f(): String = \"\" + r(null, Show(5))?.id + \" \" + r(Movie(6), Show(7))?.id + \" \" + (r(null, null) == null)", "5 6 true")]
  [TestCase("elvis to a value", "fun f(): String { val a: Movie? = null; val i = a ?: Show(8); return \"\" + i.id + \" \" + (i is Show) }", "8 true")]
  [TestCase("if of two classes", "fun f(): String { val c = \"x\".length == 1; val v = if (c) Movie(1) else Show(2); val w = if (!c) Movie(1) else Show(2); return \"\" + v.id + w.id + (v is Movie) + (w is Show) }", "12truetrue")]
  [TestCase("if of a class and null", "fun f(): String { val c = \"x\".length == 2; val v = if (c) Movie(1) else null; val w = if (c) null else Show(3); return \"\" + (v == null) + \" \" + w?.id }", "true 3")]
  [TestCase("when of classes", "fun x(c: Int): Item? = when (c) { 0 -> Movie(0); 1 -> Show(1); else -> null }\nfun f(): String { val k = when (\"ab\".length) { 1 -> Movie(9); else -> Show(10) }; return \"\" + x(1)?.id + \" \" + (x(5) == null) + \" \" + k.id }", "1 true 10")]
  [TestCase("a subclass and its superclass", "fun f(): String { val c = \"x\".length == 1; val v = if (c) Item(1) else Movie(2); val w = if (c) Movie(3) else Item(4); return \"\" + v.id + w.id }", "13")]
  [TestCase("a new list of a subclass", "fun ids(items: List<Item>): String = items.joinToString(\",\") { \"\" + it.id }\nfun f(): String { val ms = listOf(Movie(1), Movie(2)); return ids(ms.filter { it.id > 1 }) + \" \" + ids(ms.map { Movie(it.id * 10) }) }", "2 10,20")]
  [TestCase("a new set of a subclass", "fun f(): String { val ms = listOf(Movie(1), Movie(2), Movie(1)); val s: Set<Item> = ms.toSet(); val t: Set<Item> = ms.filter { it.id > 1 }.toSet(); return \"\" + s.size + \" \" + t.size }", "3 1")]
  [TestCase("a new list of nullable numbers", "fun f(): String { val l: List<Int?> = listOf(1, 2).map { it * 2 }; return \"\" + l.size + \" \" + l[1] }", "2 4")]
  [TestCase("a new list returned", "fun ls(xs: List<Movie>): List<Item> = xs.filter { it.id > 0 }\nfun f(): String = \"\" + ls(listOf(Movie(1), Movie(0))).size", "1")]
  public void AnUpcast_DoesWhatKotlinDoes(string name, string source, string expected) {
    var module = Import(source);
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty, name);
      Assert.That(IrInterpreter.Instantiate(module).Call("f", []), Is.EqualTo(expected), name);
    });
  }

  [Test]
  public void Upcasts_RunInCSharp() {
    var module = Import("fun p(s: String?): F? = s?.let(::L)\nfun r(a: Movie?, b: Show?): Item? = a ?: b\nfun ids(items: List<Item>): Int = items.size\n"
      + "fun f(): String = \"\" + p(\"a\")?.n + \" \" + (p(null) == null) + \" \" + r(null, Show(5))?.id + \" \" + ids(listOf(Movie(1)).filter { it.id > 0 })");
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("a true 5 1"), text);
  }

  [TestCase("a list a variable holds", "fun f(): String { val ms = listOf(Movie(1)); val items: List<Item> = ms; return \"\" + items.size }", "Kotlin's is the same collection")]
  [TestCase("a list a function returns", "fun ms(): List<Movie> = listOf(Movie(1))\nfun f(): String { val items: List<Item> = ms(); return \"\" + items.size }", "Kotlin's is the same collection")]
  [TestCase("a mutable list a variable holds", "fun g(items: MutableList<Item>): Int = items.size\nfun f(): String { val ms = mutableListOf(Movie(1)); return \"\" + g(ms) }", "Kotlin's is the same collection")]
  [TestCase("classes without a shared supertype", "fun f(): String { val c = \"x\".length == 1; val v = if (c) Movie(1) else L(\"x\"); return \"\" }", "whose common type the imported subset does not have")]
  [TestCase("elvis without a shared supertype", "fun f(): String { val a: Movie? = null; val b: L? = L(\"y\"); val v = a ?: b; return \"\" }", "whose common type the imported subset does not have")]
  public void AnUpcastOutsideTheSubset_IsRefused(string name, string source, string expected)
    => Assert.That(Diagnostics(source), Does.Contain(expected), name);

}
