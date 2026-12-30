using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Objects with supertypes (#2580): a class with one instance, which the module's initializer makes;
/// the object's name is the instance as a value, a receiver and a branch of a <c>when</c>. What a
/// snippet computes in the interpreter and what stays refused. The fixture <c>Singletons.kt</c> holds
/// the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinSingletonsTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private const string Previous = "sealed interface P {\n  data object R : P\n  data class G(val i: Int) : P\n}\nfun pick(a: Int): P = if (a > 0) P.G(a) else P.R\n";

  // A data object of a sealed interface in a when without an else, with == and is; an object as an
  // interface's implementation, as a value of its supertype and as a receiver; one extending an
  // abstract class; its state shared through every way it is reached; a const of it.
  [TestCase(Previous + "fun f(a: Int): Int = when (val p = pick(a)) {\n  P.R -> -1\n  is P.G -> p.i\n}", 3, "3")]
  [TestCase(Previous + "fun f(a: Int): Int = when (val p = pick(a)) {\n  P.R -> -1\n  is P.G -> p.i\n}", 0, "-1")]
  [TestCase(Previous + "fun f(a: Int): Int {\n  val p = pick(a)\n  return (if (p == P.R) 10 else 0) + (if (p is P.R) 100 else 0) + (if (P.R != p) 1000 else 0)\n}", 0, "110")]
  [TestCase(Previous + "fun f(a: Int): Int {\n  val p = pick(a)\n  return (if (p == P.R) 10 else 0) + (if (p is P.R) 100 else 0) + (if (P.R != p) 1000 else 0)\n}", 2, "1000")]
  [TestCase("interface K {\n  fun on(b: Boolean): Int\n}\nprivate object Nothing : K {\n  var calls = 0\n  override fun on(b: Boolean): Int {\n    calls++\n    return if (b) 1 else 0\n  }\n}\nfun keeper(): K = Nothing\nfun f(a: Int): Int {\n  val k = keeper()\n  return k.on(a > 0) * 10 + k.on(true) + Nothing.calls * 100\n}", 1, "211")]
  [TestCase("abstract class S(val sides: Int) {\n  abstract fun area(): Int\n}\nobject U : S(4) {\n  const val SIZE = 2\n  override fun area(): Int = SIZE * sides\n}\nfun f(a: Int): Int {\n  val s: S = U\n  return s.area() + U.SIZE + a + (if (s === U) 100 else 0)\n}", 1, "111")]
  [TestCase("interface K {\n  fun v(): Int\n}\nclass Outer {\n  object Inner : K {\n    override fun v(): Int = 7\n  }\n}\nfun f(a: Int): Int = Outer.Inner.v() + a", 1, "8")]
  [TestCase("interface K {\n  fun v(): Int\n}\nobject O : K {\n  override fun v(): Int = 5\n}\nval FIRST = O.v() * 2\nfun f(a: Int): Int = FIRST + a", 1, "11")]
  public void Objects_AreOneInstanceOfTheirClass(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // The instance is made once, by the module's initializer, before any other property it computes.
  [Test]
  public void TheInstance_IsAGlobalTheInitializerMakesFirst() {
    var module = Import("interface K\nobject O : K\nclass P(val x: Int)\nval Q = P(1)\nfun f(a: Int): Int = if (O is K) a else 0");
    Assert.Multiple(() => {
      Assert.That(module.Globals[0].Name, Is.EqualTo("O_INSTANCE"));
      Assert.That(module.Initializer, Is.Not.Null);
      Assert.That(module.Functions.Single(function => function.Name == module.Initializer).Body.Statements[0], Is.InstanceOf<IrGlobalAssign>());
    });
  }

  [TestCase("object O : Comparator<String> {\n  override fun compare(a: String, b: String): Int = 0\n}", "PLY1640")]
  [TestCase("interface K\nclass C {\n  companion object : K\n}", "PLY1640")]
  [TestCase("data class D(val x: Int)\ninterface K\nobject O : K\nfun f(a: Int): Boolean = O == D(a)", "PLY1640")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
