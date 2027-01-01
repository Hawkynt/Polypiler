using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Classes declared inside functions in the Kotlin frontend (#2683): each a class of the module named
/// after its function and itself. What a snippet computes in the interpreter, the names the classes
/// get, and what is refused with the code of its family. The fixture <c>LocalClasses.kt</c> holds the
/// behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinLocalClassesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  // A data class used in its function; a class with a method; a data class in a list, compared and
  // printed; one local class using another; a local class in a block, in a lambda, in a local
  // function; one in a function of an object and of a class; a class whose method reads the file's
  // own functions; two functions with local classes of one name; a local class of the name of a
  // class of the file, which it hides in its function alone.
  [TestCase("fun f(a: Int): Int { data class P(val x: Int); return P(a).x + 1 }", 2, "3")]
  [TestCase("fun f(a: Int): Int {\n  class P(val y: Int) {\n    fun twice() = y * 2\n  }\n  return P(a).twice()\n}", 4, "8")]
  [TestCase("fun f(a: Int): String {\n  data class P(val s: String, val n: Int)\n  val l = listOf(P(\"a\", a), P(\"b\", 2))\n  return \"\" + l[0] + (l[1] == P(\"b\", 2)) + (l[0] == P(\"a\", 0))\n}", 1, "P(s=a, n=1)truefalse")]
  [TestCase("fun f(a: Int): Int {\n  data class P(val x: Int)\n  class Q(val p: P) {\n    fun get(): P = p\n  }\n  return Q(P(a)).get().x\n}", 5, "5")]
  [TestCase("fun f(a: Int): Int {\n  if (a > 0) {\n    data class P(val x: Int)\n    return P(a).x * 2\n  }\n  return 0\n}", 5, "10")]
  [TestCase("fun f(a: Int): Int = listOf(a).sumOf {\n  data class P(val x: Int)\n  P(it).x + 1\n}", 5, "6")]
  [TestCase("fun f(a: Int): Int {\n  fun g(b: Int): Int {\n    data class P(val x: Int)\n    return P(b).x * 3\n  }\n  return g(a)\n}", 2, "6")]
  [TestCase("object O {\n  fun k(a: Int): Int {\n    data class P(val z: Int)\n    return P(a).z * 3\n  }\n}\nfun f(a: Int): Int = O.k(a)", 2, "6")]
  [TestCase("class C(val base: Int) {\n  fun k(a: Int): Int {\n    data class P(val z: Int)\n    return P(a).z + base\n  }\n}\nfun f(a: Int): Int = C(10).k(a)", 2, "12")]
  [TestCase("fun twice(x: Int) = x * 2\nfun f(a: Int): Int {\n  class P(val x: Int) {\n    fun get() = twice(x)\n  }\n  return P(a).get()\n}", 3, "6")]
  [TestCase("fun g(a: Int): Int {\n  data class P(val x: Int)\n  return P(a).x\n}\nfun f(a: Int): Int {\n  data class P(val x: Int, val y: Int)\n  return P(a, 1).y + g(a)\n}", 3, "4")]
  [TestCase("class P(val x: Int)\nfun g(a: Int): Int {\n  class P(val y: Int)\n  return P(a).y\n}\nfun f(a: Int): Int = g(a) + P(a * 10).x", 3, "33")]
  // Every kind of name a function binds around a local class that reads names of its own alone; a
  // local class in a function of a companion.
  [TestCase("fun f(a: Int): Int {\n  val (x, y) = Pair(a, 2)\n  var s = 0\n  for (i in 0 until y) s += i\n  try {\n    s += x\n  } catch (e: Exception) {\n    s = -1\n  }\n  val w = when (val k = a) {\n    0 -> 1\n    else -> k\n  }\n  fun g(m: Int) = m + 1\n  data class P(val n: Int) {\n    val twice = n * 2\n    fun plus(v: Int): Int {\n      var t = v\n      for (j in 0 until 2) t += j\n      return t + twice + listOf(1).sumOf { q -> q }\n    }\n  }\n  return P(s + w + g(0)).plus(1)\n}", 3, "19")]
  [TestCase("class C {\n  companion object {\n    fun k(a: Int): Int {\n      data class P(val z: Int)\n      return P(a).z * 4\n    }\n  }\n}\nfun f(a: Int): Int = C.k(a)", 2, "8")]
  public void LocalClasses_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // A local class that reads a parameter, a local, a variable of a lambda, a local function of its
  // function; a local enum class, which kotlinc refuses; a local interface; two local classes of one
  // name in one function.
  [TestCase("fun f(a: Int): Int {\n  class Q {\n    fun r() = a\n  }\n  return Q().r()\n}", "PLY1640")]
  [TestCase("fun f(a: Int): Int {\n  val k = a + 1\n  class Q(val n: Int = k)\n  return Q().n\n}", "PLY1640")]
  [TestCase("fun f(a: Int): Int = listOf(a).sumOf { v ->\n  class Q {\n    val n = v\n  }\n  Q().n\n}", "PLY1640")]
  [TestCase("fun f(a: Int): Int {\n  fun g() = 1\n  class Q {\n    fun r() = g()\n  }\n  return Q().r()\n}", "PLY1640")]
  [TestCase("fun f(a: Int): Int {\n  enum class E { X, Y }\n  return a\n}", "PLY1640")]
  [TestCase("fun f(a: Int): Int {\n  interface J\n  return a\n}", "PLY1640")]
  [TestCase("fun f(a: Int): Int {\n  fun interface J {\n    fun g()\n  }\n  return a\n}", "PLY1640")]
  [TestCase("fun f(a: Int): Int {\n  if (a > 0) {\n    class P\n  }\n  class P\n  return a\n}", "PLY1640")]
  // A local data class without properties, and a class of the file refused with a local class inside.
  [TestCase("fun f(a: Int): Int {\n  data class P(x: Int)\n  return a\n}", "PLY1640")]
  [TestCase("data class D(x: Int) {\n  fun g(): Int {\n    class P\n    return 1\n  }\n}", "PLY1640")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  /// <summary>A local class is a class of the module named after the function and itself, and after the object around the function.</summary>
  [Test]
  public void ALocalClass_IsAClassOfTheModuleNamedAfterItsFunction() {
    var module = Import("fun f(a: Int): Int {\n  data class P(val x: Int)\n  return P(a).x\n}\nfun f(a: String): Int {\n  data class P(val s: String)\n  return 1\n}\nobject O {\n  fun g() {\n    class P\n  }\n}");
    Assert.That(module.Types.OfType<IrClassType>().Select(type => type.Name), Is.EquivalentTo(new[] { "f_P", "f_P_2", "O", "O_g_P" }));
  }

  /// <summary>
  /// A local class stands on its own, also in a function of the file, whose types are otherwise nested
  /// in the module's class (#2601): two of one name in two functions would be one nested name.
  /// </summary>
  [Test]
  public void ALocalClass_IsNestedInNothing() {
    var module = Import("fun f(a: Int): Int {\n  data class P(val x: Int)\n  return P(a).x\n}\nfun g(a: Int): Int {\n  class P(val y: Int)\n  return P(a).y\n}\nobject O {\n  fun h() {\n    class P\n  }\n}");
    Assert.That(module.Types.OfType<IrClassType>().Where(type => type.Name != "O").Select(type => type.Nesting), Is.All.Null);
  }

  /// <summary>A class that names itself and its names hides those of the function around it.</summary>
  [Test]
  public void ALocalClass_SeesItselfAndItsOwnNames()
    => Assert.That(Run("fun f(a: Int): Int {\n  val n = 100\n  data class P(val n: Int) {\n    fun next(): P = P(n + 1)\n  }\n  return P(a).next().n + n\n}", 1), Is.EqualTo("102"));

}
