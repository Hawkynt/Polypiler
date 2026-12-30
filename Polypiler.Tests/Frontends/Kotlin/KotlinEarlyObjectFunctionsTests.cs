using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// A function of an object or a companion called from the initializer of a property of a class
/// nested in it, whose type the initializer gives (MediaDroyd's <c>ToneMap.Pass</c>): the function is
/// declared when the call needs it, before the object's turn. The outcomes are those of <c>kotlinc</c>
/// 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinEarlyObjectFunctionsTests {

  private const string Source = "object O {\n  class P(val n: Int) {\n    val luma = twice(n)\n    val half = twice(n * 3L)\n    fun more(): Int = twice(luma)\n  }\n"
    + "  fun twice(x: Int): Int = x * 2\n  fun twice(x: Long): Long = x * 2\n}\n"
    + "class C(val k: Int) {\n  class P(val n: Int) {\n    val y = h(n) + 1\n  }\n  companion object {\n    fun h(n: Int) = n * 5\n  }\n}\n"
    + "fun f(a: Int): String = \"\" + O.P(a).more() + \" \" + O.P(a).half + \" \" + C.P(a).y";

  // Overloads of the object, one of a companion; zero, positive and negative arguments.
  [TestCase(0, "0 0 1")]
  [TestCase(3, "12 18 16")]
  [TestCase(-2, "-8 -12 -9")]
  public void AFunctionOfTheObject_TypesTheInitializer(int a, string expected) {
    var result = KotlinFrontend.Import("Snippet.kt", Source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [a])), Is.EqualTo(expected));
  }

  private const string Constructed = "object T {\n  class P(val r: Int) {\n    companion object {\n      val ONE = P(21)\n    }\n  }\n"
    + "  class Q(val k: Int) {\n    val x = twice(P.ONE.r) + k\n  }\n  fun twice(v: Int): Int = v * 2\n}\nfun f(a: Int): Int = T.Q(a).x";

  /// <summary>A constructor called before its class's turn - a companion's property the initializer reads - is declared then (MediaDroyd's <c>ToneMap.Primaries.BT2020</c>).</summary>
  [TestCase(0, "42")]
  [TestCase(5, "47")]
  public void AConstructorCalledEarly_IsDeclaredThen(int a, string expected) {
    var result = KotlinFrontend.Import("Snippet.kt", Constructed);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [a])), Is.EqualTo(expected));
  }

  /// <summary>A function declared early that is refused is reported once, not again in the object's turn.</summary>
  [Test]
  public void ARefusedFunction_IsReportedOnce() {
    var result = KotlinFrontend.Import("Snippet.kt", "object O {\n  class P {\n    val x = g()\n  }\n  fun g(): Int\n}\nfun f(a: Int): Int = O.P().x + a");
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Count(diagnostic => diagnostic.Message.Contains("the function 'g' has no body", StringComparison.Ordinal)), Is.EqualTo(1), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
