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
/// <c>buildList</c>, <c>buildSet</c> and <c>buildMap</c> in the Kotlin frontend (#2835): what a snippet computes in
/// the interpreter, with what <c>kotlinc</c> 2.4.21 printed for the same snippet; the C# of a builder; and what is
/// refused.
/// </summary>
[TestFixture]
public sealed class KotlinBuildersTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Diagnostics(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics.Select(diagnostic => diagnostic.ToString()));

  private static object? Run(string source) => IrInterpreter.Instantiate(Import(source)).Call("f", []);

  // Each expected text is what kotlinc printed for the same snippet.
  [TestCase("acceptance", "fun f(): String { val l = buildList { add(1); if (true) addAll(listOf(2, 3)) }; val s = buildSet { add(\"a\"); add(\"a\") }; val m = buildMap { put(\"k\", 1) }; return \"\" + l + \" \" + s.size + \" \" + m }", "[1, 2, 3] 1 {k=1}")]
  [TestCase("for loop", "fun f(): String = \"\" + buildList { for (i in 1..4) add(i * i) }", "[1, 4, 9, 16]")]
  [TestCase("forEach", "fun f(): String { val xs = listOf(4, 1, 2, 4, 6); return \"\" + buildSet { xs.forEach { x -> if (x % 2 == 0) add(x) }; add(0) } }", "[4, 2, 6, 0]")]
  [TestCase("when", "fun f(): String = \"\" + buildList { for (i in 0..5) when (i % 3) { 0 -> add(\"z\"); 1 -> add(\"o\") else -> {} } }", "[z, o, z, o]")]
  [TestCase("size and containsKey", "fun f(): String { val words = listOf(\"b\", \"a\", \"b\", \"c\"); return \"\" + buildMap { for (w in words) { if (!containsKey(w)) put(w, size) } } }", "{b=0, a=1, c=2}")]
  [TestCase("capacity and return", "fun f(): String = \"\" + buildList(4) { add(\"a\"); addAll(listOf(\"b\", \"c\")); if (size > 2) return@buildList; add(\"never\") }", "[a, b, c]")]
  [TestCase("nested", "fun f(): String = \"\" + buildList { add(buildList { add(1); add(2) }); add(buildList { this.add(size); add(3) }) }", "[[1, 2], [0, 3]]")]
  [TestCase("outer through label", "fun f(): String = \"\" + buildList { add(0); add(buildList<Int> { add(9); this@buildList.add(-1) }.size) }", "[0, 2]")]
  [TestCase("inferred", "fun f(): String { val inferred = buildList { add(\"x\"); add(\"y\") }; return \"\" + inferred.size + inferred }", "2[x, y]")]
  [TestCase("type arguments", "fun f(): String = \"\" + buildMap<String, Int> { putAll(mapOf(\"k\" to 1, \"l\" to 2)); put(\"j\", 3); remove(\"k\") }", "{l=2, j=3}")]
  [TestCase("expected type", "fun f(): String { val m: Map<String, Long> = buildMap { put(\"a\", 1) }; val l: List<Long> = buildList { add(2) }; return \"\" + m + l }", "{a=1}[2]")]
  [TestCase("set addAll", "fun f(): String { var e = \"\"; val s = buildSet { e += isEmpty(); e += addAll(setOf(3, 1)); e += addAll(listOf(1)); addAll(listOf(1, 2)) }; return e + s }", "truetruefalse[3, 1, 2]")]
  [TestCase("addAll of an array", "fun f(): String = \"\" + buildList<Int> { addAll(arrayOf(1)) } + buildSet<Int> { addAll(arrayOf(2, 2)) }", "[1][2]")]
  [TestCase("list addAll result", "fun f(): String { var e = \"\"; val l = buildList { e += addAll(listOf<Int>()); e += addAll(setOf(1)); addAll(this.toList()) }; return e + l }", "falsetrue[1, 1]")]
  [TestCase("remove and isNotEmpty", "fun f(): String = \"\" + buildList { add(\"a\"); add(\"b\"); remove(\"a\"); if (isNotEmpty()) add(\"c\"); add(get(0) + last()) }", "[b, c, bc]")]
  [TestCase("shadowed by a variable", "fun f(): String { val size = 7; return \"\" + buildList { add(size) } }", "[7]")]
  [TestCase("member of the receiver first", "fun add(x: Int): Int = x\nfun f(): String = \"\" + buildList { add(5) }", "[5]")]
  [TestCase("in a class", "class C(val n: Int) {\n  fun all(): List<Int> = buildList { for (i in 0 until n) add(i + n) }\n}\nfun f(): String = \"\" + C(2).all()", "[2, 3]")]
  [TestCase("negative capacity", "fun f(): String { try { buildList<Int>(-1) { add(1) } } catch (e: IllegalArgumentException) { return \"\" + e.message }; return \"none\" }", "capacity must be non-negative.")]
  [TestCase("negative capacity of a map", "fun f(): String { var n = -2; try { buildMap<Int, Int>(n) { put(1, 1) } } catch (e: IllegalArgumentException) { return \"\" + e.message }; return \"none\" }", "capacity must be non-negative.")]
  [TestCase("zero capacity", "fun f(): String = \"\" + buildSet(0) { add(1) }", "[1]")]
  [TestCase("empty", "fun f(): String = \"\" + buildList<String> { } + buildMap<Int, String> { }", "[]{}")]
  [TestCase("putAll of a builder", "fun f(): String { val a = buildMap { put(1, \"one\") }; return \"\" + buildMap { putAll(a); put(2, \"two\") } }", "{1=one, 2=two}")]
  [TestCase("a local function of the member's name", "fun f(): String = \"\" + buildList { fun add(a: Int, b: Int) { add(a * b) }; add(2, 3); add(4, 5) }", "[6, 20]")]
  [TestCase("a local function reading size and a value around", "fun f(): String { val k = \"x\"; return \"\" + buildList { fun add(a: String, n: Int) { if (n > 0) add(k + a + size) }; for (i in 0..2) add(\"\" + i, i) } }", "[x10, x21]")]
  [TestCase("a local function in a property", "val TABLE = buildList {\n    fun add(name: String, scale: Int) { add(name + \"@\" + scale) }\n    for (s in listOf(2, 3)) add(\"up\", s)\n}\nfun f(): String = \"\" + TABLE", "[up@2, up@3]")]
  public void ABuilder_DoesWhatKotlinDoes(string name, string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected), name);

  [Test]
  public void ABuilder_VerifiesAndRunsInCSharp() {
    var module = Import("fun f(): String = \"\" + buildList(2) { for (i in 1..3) add(i) } + buildSet { addAll(listOf(2, 2)) } + buildMap { put(1, 2); putAll(mapOf(3 to 4)) }");
    Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("[1, 2, 3][2]{1=2, 3=4}"), text);
  }

  [TestCase("bare this", "fun f(): String { val all = mutableListOf<List<Int>>(); buildList { all.add(this) }; return \"\" }", "the receiver of buildList as a value")]
  [TestCase("labelled this", "fun f(): String { val all = mutableListOf<List<Int>>(); buildList<Int> { all.add(this@buildList) }; return \"\" }", "the receiver of buildList as a value")]
  [TestCase("outer label in an inner builder", "fun f(): String { val all = mutableListOf<List<Int>>(); buildList<Int> { add(buildSet<Int> { all.add(this@buildList) }.size) }; return \"\" }", "the receiver of buildList as a value")]
  [TestCase("unknown element", "fun f(): String = \"\" + buildList { }", "the type of the elements of buildList is not known here")]
  [TestCase("unknown value", "fun f(): String = \"\" + buildMap { remove(1) }", "the type of the elements of buildMap is not known here")]
  [TestCase("parameter", "fun f(): String = \"\" + buildList<Int> { x -> add(1) }", "buildList with these arguments is outside the imported subset")]
  [TestCase("two arguments", "fun f(): String = \"\" + buildList<Int>(1, 2) { add(1) }", "buildList with these arguments is outside the imported subset")]
  [TestCase("named capacity", "fun f(): String = \"\" + buildList<Int>(capacity = 1) { add(1) }", "buildList with these arguments is outside the imported subset")]
  [TestCase("addAll of other elements", "fun f(): String { val xs = listOf(\"a\"); return \"\" + buildList<Long> { addAll(xs) } }", "whose elements are of another type")]
  [TestCase("putAll of other entries", "fun f(): String { val m = mapOf(\"a\" to 1); return \"\" + buildMap<Int, Int> { putAll(m) } }", "putAll of a")]
  [TestCase("addAll of a map", "fun f(): String = \"\" + buildSet<Int> { addAll(mapOf(1 to 1)) }", "takes a collection, an array or a progression")]
  public void ABuilderOutsideTheSubset_IsRefused(string name, string source, string expected)
    => Assert.That(Diagnostics(source), Does.Contain(expected), name);

}
