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
/// The loops of the library and <c>use</c> called safely, <c>xs?.map { … }</c>, <c>xs?.map(::f)</c>,
/// <c>r?.use { … }</c>, in the Kotlin frontend (#2920): none where the receiver holds none, the loop over the value
/// it holds otherwise; what a snippet computes in the interpreter, with what <c>kotlinc</c> 2.4.21 printed for the
/// same snippet; and the C#.
/// </summary>
[TestFixture]
public sealed class KotlinSafeLibraryCallsTests {

  private const string Types = "open class Item(val id: Int)\nclass Movie(id: Int) : Item(id)\n"
    + "class Res(val n: Int) : AutoCloseable { var closed = false\n override fun close() { closed = true } }\n"
    + "fun twice(x: Int): Int = x * 2\nfun m(x: Int): Movie = Movie(x)\nfun open(n: Int): Res? = if (n > 0) Res(n) else null\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Types + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  // Each expected text is what kotlinc printed for the same snippet.
  [TestCase("?.map", "fun f(): String { val l: List<Int>? = listOf(1, 2); val n: List<Int>? = null; return \"\" + l?.map { it * 2 } + \" \" + n?.map { it * 2 } }", "[2, 4] null")]
  [TestCase("?.filter and ?.filterNot", "fun f(): String { val l: List<Int>? = listOf(1, 2, 3); val n: List<Int>? = null; return \"\" + l?.filter { it > 1 } + \" \" + l?.filterNot { it > 1 } + \" \" + n?.filter { it > 1 } }", "[2, 3] [1] null")]
  [TestCase("?.firstOrNull", "fun f(): String { val l: List<Int>? = listOf(1, 2, 3); val n: List<Int>? = null; return \"\" + l?.firstOrNull { it > 1 } + \" \" + l?.firstOrNull { it > 5 } + \" \" + n?.firstOrNull { it > 1 } }", "2 null null")]
  [TestCase("?.map of a function", "fun f(): String { val l: List<Int>? = listOf(1, 2); return \"\" + l?.map(::twice) + \" \" + (l?.map(::twice)?.size ?: -1) }", "[2, 4] 2")]
  [TestCase("?.map to a supertype", "fun ids(xs: List<Int>?): List<Item>? = xs?.map(::m)\nfun f(): String = \"\" + ids(listOf(3, 4))?.map { it.id } + \" \" + (ids(null) == null)", "[3, 4] true")]
  [TestCase("?.map and elvis", "fun f(): String { val l: List<Int>? = null; return \"\" + (l?.map { it + 1 } ?: listOf(0)) }", "[0]")]
  [TestCase("?.filter of a string", "fun f(): String { val s: String? = \"abc\"; val n: String? = null; return \"\" + s?.filter { it != 'b' } + \" \" + n?.filter { it != 'b' } }", "ac null")]
  [TestCase("?.use", "fun f(): String { val r = open(1); val v = r?.use { it.n * 10 }; return \"\" + v + \" \" + r?.closed + \" \" + open(0)?.use { it.n * 10 } }", "10 true null")]
  [TestCase("filter of a string is a string", "fun f(): String = \"abcb\".filterNot { it == 'b' } + \" \" + \"abc\".filter { it > 'a' }.length", "ac 2")]
  public void ASafeLibraryCall_DoesWhatKotlinDoes(string name, string source, string expected) {
    var module = Import(source);
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty, name);
      Assert.That(IrInterpreter.Instantiate(module).Call("f", []), Is.EqualTo(expected), name);
    });
  }

  [Test]
  public void SafeLibraryCalls_RunInCSharp() {
    var module = Import("fun ids(xs: List<Int>?): List<Item>? = xs?.map(::m)\n"
      + "fun f(): String { val r = open(2); return \"\" + ids(listOf(3))?.map { it.id } + \" \" + (ids(null) == null) + \" \" + r?.use { it.n } + \" \" + r?.closed }");
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("[3] true 2 true"), text);
  }

}
