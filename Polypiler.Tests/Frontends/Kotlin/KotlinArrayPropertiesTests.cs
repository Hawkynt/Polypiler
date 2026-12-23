using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Array properties of a class without a declared type (#2578): the type read from the construction,
/// so that the length may be a constant of the companion and the elements a call of the class's own
/// methods, both declared after the fields. The fixture <c>ReferenceArrays.kt</c> holds the behavior
/// against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinArrayPropertiesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  // A primitive array, an Array of arrays, of enums and of nulls; the length a parameter or a
  // companion constant; the elements a method's results; Array<T> with its type argument.
  [TestCase("class H(val n: Int) {\n  private val w = DoubleArray(n) { weightOf(it) }\n  private fun weightOf(c: Int): Double = c * 1.5\n  fun last(): Double = w[n - 1]\n}\nfun f(a: Int): Double = H(a).last()", 3, "3")]
  [TestCase("enum class K { A, B }\nclass H {\n  val h = Array(N) { K.B }\n  companion object {\n    private const val N = 4\n  }\n}\nfun f(a: Int): Int = H().h.size + H().h[a].ordinal", 1, "5")]
  [TestCase("class H {\n  private val rows = arrayOfNulls<IntArray>(ROWS)\n  fun count(): Int = rows.size + (rows[0]?.size ?: 7)\n  companion object {\n    const val ROWS = 3\n  }\n}\nfun f(a: Int): Int = H().count() + a", 1, "11")]
  [TestCase("class H(val n: Int) {\n  val m = Array(n) { IntArray(SIZE) { it + n } }\n  companion object {\n    const val SIZE = 2\n  }\n}\nfun f(a: Int): Int = H(a).m[a - 1][1]", 2, "3")]
  [TestCase("class H(val n: Int) {\n  val m = Array<IntArray>(n) { IntArray(n) }\n}\nfun f(a: Int): Int = H(a).m.size", 2, "2")]
  public void ArrayProperties_AreTypedFromTheirConstruction(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // Another initializer that calls a method of the class needs the method's result before the fields.
  [Test]
  public void AnInitializerCallingAMethod_StaysRefused() {
    var result = KotlinFrontend.Import("Snippet.kt", "class H {\n  private val v = weightOf(2)\n  private fun weightOf(c: Int): Double = c * 1.5\n}");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain("PLY1630"));
  }

}
