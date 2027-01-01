using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>A refusal names the types as the user wrote them, not as the IR does (#3790).</summary>
[TestFixture]
public sealed class KotlinTypeNamesTests {

  private static string Diagnostics(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics.Select(diagnostic => diagnostic.Message));

  // The refusals the issue names.
  [TestCase("fun f(): String = \"\" + mapOf(1 to 2).toSortedMap(String.CASE_INSENSITIVE_ORDER)", "toSortedMap of a map of Int keys")]
  [TestCase("fun f(): String = \"\" + listOf(1, 2).toMap()", "toMap of a List<Int>, not of pairs")]
  [TestCase("fun f(): String = \"\" + listOf(1, 2).associate { it }", "a lambda that gives an Int, not a Pair")]
  [TestCase("fun f(): Int = mapOf(1.5 to 1).size", "a Map<Double, Int> of keys of the type Double")]
  // Every scalar.
  [TestCase("fun f(a: Byte): Int { for (x in a) { }; return 0 }", "a for loop over a Byte")]
  [TestCase("fun f(a: Short): Int { for (x in a) { }; return 0 }", "a for loop over a Short")]
  [TestCase("fun f(a: Int): Int { for (x in a) { }; return 0 }", "a for loop over an Int")]
  [TestCase("fun f(a: Long): Int { for (x in a) { }; return 0 }", "a for loop over a Long")]
  [TestCase("fun f(a: UByte): Int { for (x in a) { }; return 0 }", "a for loop over a UByte")]
  [TestCase("fun f(a: UShort): Int { for (x in a) { }; return 0 }", "a for loop over a UShort")]
  [TestCase("fun f(a: UInt): Int { for (x in a) { }; return 0 }", "a for loop over a UInt")]
  [TestCase("fun f(a: ULong): Int { for (x in a) { }; return 0 }", "a for loop over a ULong")]
  [TestCase("fun f(a: Float): Int { for (x in a) { }; return 0 }", "a for loop over a Float")]
  [TestCase("fun f(a: Double): Int { for (x in a) { }; return 0 }", "a for loop over a Double")]
  [TestCase("fun f(a: Boolean): Int { for (x in a) { }; return 0 }", "a for loop over a Boolean")]
  // A character is the u16 of its code unit: its value is known to be one, its type alone is not.
  [TestCase("fun f(a: Char): Int { for (x in a) { }; return 0 }", "a for loop over a Char")]
  [TestCase("class C { fun isTitleCase(): Boolean = true; fun Char?.a(): Boolean = if (this == null) false else isTitleCase() }", "the function 'isTitleCase' of a Char?")]
  [TestCase("fun f(a: Int): Char { val c: Char = a; return c }", "an Int where a Char or UShort is expected")]
  [TestCase("fun f(a: String): Char? { val c: Char? = a; return c }", "where a Char")]
  [TestCase("fun f(a: List<UShort?>): Int = a.nowhere()", "of a List<UShort?>")]
  // Classes, arrays, collections, pairs, results and functions.
  [TestCase("class Box(val v: Int)\nfun f(a: Box): Int { for (x in a) { }; return 0 }", "a for loop over a Box")]
  [TestCase("class Outer { class In(val v: Int) }\nfun f(a: Outer.In): Int { for (x in a) { }; return 0 }", "a for loop over an Outer.In")]
  [TestCase("enum class Colour { RED }\nfun f(a: Colour): Int { for (x in a) { }; return 0 }", "a for loop over a Colour")]
  [TestCase("interface Shape\nfun f(a: Shape): Int { for (x in a) { }; return 0 }", "a for loop over a Shape")]
  [TestCase("class Box<T>(val v: T)\nfun f(a: Box<Int>): Int { for (x in a) { }; return 0 }", "a for loop over a Box<Int>")]
  [TestCase("fun f(a: Pair<Int, String>): Int { for (x in a) { }; return 0 }", "a for loop over a Pair<Int, String>")]
  [TestCase("fun f(a: Triple<Int, List<String>, UShort>): Int { for (x in a) { }; return 0 }", "a for loop over a Triple<Int, List<String>, UShort>")]
  [TestCase("fun f(a: Result<Int>): Int { for (x in a) { }; return 0 }", "a for loop over a Result<Int>")]
  [TestCase("fun f(a: (Int, String) -> Unit): Int { for (x in a) { }; return 0 }", "a for loop over a (Int, String) -> Unit")]
  [TestCase("fun f(a: Int): Int = try { a } catch (e: Exception) { if (e) 1 else 0 }", "a condition of the type Throwable")]
  [TestCase("fun f(a: IntArray): Int = a.nowhere()", "of an IntArray")]
  [TestCase("fun f(a: CharArray): Int = a.nowhere()", "of a CharArray")]
  [TestCase("fun f(a: BooleanArray): Int = a.nowhere()", "of a BooleanArray")]
  [TestCase("fun f(a: Array<IntArray>): Int = a.nowhere()", "of an Array<IntArray>")]
  [TestCase("fun f(a: Array<String>): Int = a.nowhere()", "of an Array<String>")]
  [TestCase("fun f(a: Map<String, List<Set<UShort>>>): Int = a.nowhere()", "of a Map<String, List<Set<UShort>>>")]
  [TestCase("fun f(a: List<Int?>): Int = a.nowhere()", "of a List<Int?>")]
  // The result of a member of Any whose type is not stated.
  [TestCase("class C {\n  override fun equals(other: Any?) = 1\n}\nfun f(): Boolean = C() == C()", "the function 'equals' of 'C' returns Int, where Any's returns Boolean")]
  [TestCase("class C {\n  override fun toString() = 1\n}\nfun f(): String = \"\" + C()", "the function 'toString' of 'C' returns Int, where Any's returns String")]
  // A type no declaration of the file and no name of Kotlin's stands for keeps the IR's name.
  [TestCase("import org.w3c.dom.Element\nfun f(a: Element): Int { for (x in a) { }; return 0 }", "a for loop over a XmlNode")]
  public void ARefusal_NamesKotlinsTypes(string source, string named) => Assert.That(Diagnostics(source), Does.Contain(named));

  // The names of the classes the output declares are made of the IR's names, and stay.
  [Test]
  public void TheClassOfAPair_KeepsItsName()
    => Assert.That(IrPrinter.Print(KotlinFrontend.Import("Snippet.kt", "fun f(a: Int): Pair<Int, String> = Pair(a, \"x\")").Module!), Does.Contain("Pair_i32_str"));

}
