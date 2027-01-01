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
/// Properties of the file, an object and a companion whose initializer is not static (#2579): globals
/// the module's initializer assigns in source order, what a snippet computes in the interpreter, the
/// C# written for them and what stays refused. The fixture <c>ModuleInit.kt</c> holds the behavior
/// against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinModuleInitTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  // An object of the file, of an object and of a companion; a table filled by a loop; a property that
  // reads a deferred one; a var a function reassigns; a static property beside them.
  [TestCase("class P(val x: Int)\nval ORIGIN = P(7)\nfun f(a: Int): Int = ORIGIN.x + a", 1, "8")]
  [TestCase("class P(val x: Int)\nval ORIGIN = P(7)\nval LATER = ORIGIN.x * 2\nval K = 3\nfun f(a: Int): Int = LATER + K + a", 1, "18")]
  [TestCase("data class L(val a: Long, val b: Long) {\n  companion object {\n    val OFF = L(-1, -2)\n  }\n}\nfun f(a: Int): Long = L.OFF.a * 10 + L.OFF.b + a", 0, "-12")]
  [TestCase("object T {\n  private val codes = IntArray(16) { v ->\n    var c = v\n    c = c xor (c shl 1)\n    c and 0xff\n  }\n  fun code(i: Int): Int = codes[i and 15]\n}\nfun f(a: Int): Int = T.code(a)", 3, "5")]
  [TestCase("class P(val x: Int)\nvar current = P(2)\nfun f(a: Int): Int {\n  val before = current.x\n  current = P(a)\n  return before * 10 + current.x\n}", 4, "24")]
  [TestCase("class P(val x: Int) {\n  fun twice(): Int = x * 2\n}\nobject O {\n  val p = P(5)\n  val q = p.twice()\n}\nfun f(a: Int): Int = O.q + a", 1, "11")]
  public void Properties_AreInitializedInSourceOrder(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // The module names its initializer for the properties of the file; a companion's are its class's own
  // initializer, run on the class's first use (#3879). A class whose static field the module's assigns runs it first in C#.
  [Test]
  public void TheInitializer_IsTheModulesAndACompanionsIsItsClasss() {
    const string Source = "data class L(val a: Long) {\n  companion object {\n    val OFF = L(-1)\n  }\n}\nval K = L(3)\nfun f(a: Int): Long = L.OFF.a + K.a + a";
    var module = Import(Source);
    var csharp = LegalizedCSharp.Emit(module, CSharpProfile.Default).Single().Content;
    Assert.Multiple(() => {
      Assert.That(module.Initializer, Is.EqualTo("kotlin_initialize"));
      Assert.That(module.Functions.Single(function => function.Name == module.Initializer).IsPublic, Is.False);
      Assert.That(module.Functions.Select(function => function.Name), Has.Member("L.kotlin_initialize"));
      Assert.That(csharp, Does.Contain("static Snippet() {"));
      Assert.That(Run(Source, 1), Is.EqualTo("3"));
    });
  }

  // A module without such properties has no initializer.
  [Test]
  public void StaticProperties_NeedNoInitializer()
    => Assert.That(Import("val K = 3\nvar n = K * 2\nfun f(a: Int): Int = n + a").Initializer, Is.Null);

  // An initializer that calls a function which reads or writes a global (#4661), directly or through others, with what
  // kotlinc 2.4.21 prints: the function sees the properties below it before they have a value, a plain val too.
  [TestCase("object K {\n  val a: Int\n  init { a = 42 }\n}\nfun g(): Int = K.a\nval t = g()\nfun f(a: Int): Int = t", "42")]
  [TestCase("val t = g()\nobject K {\n  val a: Int\n  init { a = 42 }\n}\nfun g(): Int = K.a\nfun f(a: Int): Int = t", "42")]
  [TestCase("object K {\n  val a: Int\n  init { a = 42 }\n}\nfun g(): Int = K.a\nfun h(): Int = g() + 1\nval t = h()\nfun f(a: Int): Int = t", "43")]
  [TestCase("var n = 5\nfun g(): Int = n\nval t = g()\nfun f(a: Int): Int = t", "5")]
  [TestCase("val t = g()\nvar n = 5\nval k = 8\nval p = q()\nfun q(): Int = 3\nfun g(): Int = n * 100 + k * 10 + p\nfun f(a: Int): String = \"$t $n $k $p\"", "0 5 8 3")]
  [TestCase("val t = g()\nconst val K = 8\nfun g(): Int = K\nfun f(a: Int): Int = t", "8")]
  [TestCase("var n = 5\nfun g(): Int { n += 1; return n }\nval t = g()\nval u = g()\nval v = t + u\nfun f(a: Int): String = \"$n $t $u $v\"", "7 6 7 13")]
  [TestCase("var n = 5\nfun g(): Int = n\nval t = intArrayOf(g(), 2)\nfun f(a: Int): Int = t[0]", "5")]
  [TestCase("var n = 5\nfun g(): Int = n\nobject O {\n  val x = g()\n  var y = 3\n  val z = x + y\n}\nclass C { companion object { val q = g() * 2 } }\nfun f(a: Int): String = \"${O.x} ${O.z} ${C.q}\"", "5 8 10")]
  public void AnInitializerThatCallsAReaderOfAGlobal_RunsInItsPlace(string source, string expected)
    => Assert.That(Run(source, 0), Is.EqualTo(expected));

  // A function that names no global leaves its property static, also beside one that has to wait.
  [TestCase("fun p(): Int = 41 + 1\nval t = p()\nfun f(a: Int): Int = t", null)]
  [TestCase("var n = 5\nfun g(): Int = n\nval s = g()\nfun p(): Int = 41 + 1\nval t = p()\nfun f(a: Int): Int = t", "kotlin_initialize")]
  public void APropertyOfAPureCall_StaysStatic(string source, string? initializer) {
    var module = Import(source);
    Assert.Multiple(() => {
      Assert.That(module.Initializer, Is.EqualTo(initializer));
      Assert.That(module.Globals.Single(global => global.Name == "t").Initializer, Is.InstanceOf<IrCall>());
      Assert.That(Run(source, 0), Is.EqualTo("42"));
    });
  }

  [TestCase("val x = y + 1\nval y = 2", "PLY1630")]
  [TestCase("fun n(): Int = 3\nval t = IntArray(n()) { it }", "PLY1630")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
  }

}
