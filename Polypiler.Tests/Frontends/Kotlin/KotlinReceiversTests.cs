using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Function types with receivers and extensions of qualified types in the Kotlin frontend (#2685):
/// <c>R.(A) -&gt; T</c> is the function <c>(R, A) -&gt; T</c>, a lambda of it sees the receiver as
/// <c>this</c>; <c>fun Outer.Inner.f()</c> extends the nested class. What a snippet computes in the
/// interpreter, and what is refused. The fixture <c>Receivers.kt</c> holds the behavior against
/// <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinReceiversTests {

  private const string Counter = "class U {\n  var n = 0\n  fun add(k: Int) {\n    n += k\n  }\n}\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  // A lambda with a receiver passed and called on an instance; with the default {}; called as a
  // function of the receiver; with a parameter of its own, named and as it; stored in a variable; of a
  // nested receiver type; of a nullable function type; returning a value; reading this.
  [TestCase(Counter + "fun run(b: U.() -> Unit): Int {\n  val u = U()\n  u.b()\n  return u.n\n}\nfun f(a: Int): Int = run { add(a); add(3) }", 2, "5")]
  [TestCase(Counter + "fun run(b: U.() -> Unit = {}): Int {\n  val u = U()\n  u.b()\n  return u.n\n}\nfun f(a: Int): Int = run() * 100 + run { add(a) }", 2, "2")]
  [TestCase(Counter + "fun run(b: U.() -> Unit): Int {\n  val u = U()\n  b(u)\n  b.invoke(u)\n  return u.n\n}\nfun f(a: Int): Int = run { add(a) }", 2, "4")]
  [TestCase(Counter + "fun run(b: U.(Int) -> Int): Int = U().b(4)\nfun f(a: Int): Int = run { k -> add(k); n * a }", 3, "12")]
  [TestCase(Counter + "fun run(b: U.(Int) -> Int): Int = U().b(4)\nfun f(a: Int): Int = run { add(it); n + a }", 3, "7")]
  [TestCase(Counter + "fun f(a: Int): Int {\n  val b: U.() -> Int = { add(a); n * 2 }\n  return U().b()\n}", 3, "6")]
  [TestCase("object Outer {\n  class Inner(var v: Int)\n}\nfun f(a: Int): Int {\n  val r: Outer.Inner.() -> Int = { v + 1 }\n  return Outer.Inner(a).r()\n}", 3, "4")]
  [TestCase(Counter + "fun f(a: Int): Int {\n  val b: (U.() -> Unit)? = { add(a) }\n  val u = U()\n  b?.invoke(u)\n  return u.n\n}", 3, "3")]
  [TestCase(Counter + "fun f(a: Int): Int {\n  val b: U.() -> U = { add(a); this }\n  return U().b().n\n}", 3, "3")]
  [TestCase(Counter + "class Box(val step: U.() -> Unit = {}) {\n  fun go(): Int {\n    val u = U()\n    step(u)\n    return u.n\n  }\n}\nfun f(a: Int): Int = Box { add(a) }.go() + Box().go()", 7, "7")]
  // Extensions of a nested class: a function, a property, called on the class and in its own lambda.
  [TestCase("object Outer {\n  class Inner(var v: Int)\n}\nfun Outer.Inner.twice(): Int = v * 2\nfun f(a: Int): Int = Outer.Inner(a).twice()", 3, "6")]
  [TestCase("object Outer {\n  class Inner(var v: Int)\n}\nval Outer.Inner.half: Int get() = v / 2\nfun f(a: Int): Int = Outer.Inner(a).half", 8, "4")]
  [TestCase("class A {\n  class B(val w: Int)\n}\nfun A.B.plus(k: Int): Int = w + k\nfun f(a: Int): Int {\n  val g: A.B.() -> Int = { plus(1) }\n  return A.B(a).g()\n}", 3, "4")]
  // A local of the function around the lambda wins over a member of the receiver of its name, as
  // kotlinc resolves it; a local that is no function leaves a call to the member.
  [TestCase(Counter + "fun f(a: Int): Int {\n  val n = 5\n  val b: U.() -> Int = { add(a); n }\n  return U().b()\n}", 1, "5")]
  [TestCase(Counter + "fun f(a: Int): Int {\n  val add = 40\n  val b: U.() -> Int = { add(a); n + add }\n  return U().b()\n}", 2, "42")]
  // A receiver of a type of the library; a variable of a function type with a receiver, which wins over
  // an extension of the file of its name as kotlinc resolves it; a safe call of one.
  [TestCase("fun f(a: Int): Int {\n  val b: String.() -> Int = { length + a }\n  return \"abc\".b()\n}", 2, "5")]
  [TestCase(Counter + "fun U.twice(): Int = 2\nfun f(a: Int): Int {\n  val twice: U.() -> Int = { 3 }\n  return U().twice() + a\n}", 1, "4")]
  [TestCase(Counter + "fun f(a: Int): Int {\n  val b: U.() -> Int = { add(a); n }\n  val u: U? = if (a > 0) U() else null\n  return u?.b() ?: -1\n}", 2, "2")]
  [TestCase(Counter + "fun f(a: Int): Int {\n  val b: U.() -> Int = { add(a); n }\n  val u: U? = if (a > 0) U() else null\n  return u?.b() ?: -1\n}", 0, "-1")]
  public void Receivers_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // A lambda with a receiver where a plain function is expected; a call on a receiver the function
  // type does not take; suspend function types; a function of no parameters called on a receiver; a
  // function value of the name of a property of the receiver's class, which the subset leaves to the
  // property.
  [TestCase(Counter + "fun f(a: Int): Int {\n  val b: U.() -> Unit = { add(a) }\n  val c: () -> Unit = b\n  return 1\n}", "PLY1630")]
  [TestCase(Counter + "fun f(a: Int): Int {\n  val b: U.() -> Unit = { add(a) }\n  a.b()\n  return 1\n}", "PLY1601")]
  [TestCase(Counter + "fun f(b: suspend U.() -> Unit): Int = 1", "PLY1600")]
  [TestCase(Counter + "fun f(a: Int): Int {\n  val g: () -> Int = { a }\n  return U().g()\n}", "PLY1630")]
  [TestCase(Counter + "fun f(a: Int): Int {\n  val n: U.() -> Int = { 1 }\n  return U().n()\n}", "PLY1630")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  /// <summary>A member of the receiver's class of the name of a variable wins over the call of the variable on the receiver.</summary>
  [Test]
  public void AMember_WinsOverAFunctionVariableOfItsName()
    => Assert.That(Run(Counter + "fun f(a: Int): Int {\n  val add: U.(Int) -> Unit = { k -> n += k * 100 }\n  val u = U()\n  u.add(a)\n  return u.n\n}", 2), Is.EqualTo("2"));

  /// <summary>A function type with a receiver takes the receiver as its first parameter.</summary>
  [Test]
  public void AFunctionTypeWithAReceiver_TakesItFirst() {
    var module = Import(Counter + "fun g(b: U.(Int) -> String): Int = 1");
    var parameter = module.Functions.Single(function => function.Name == "g").Parameters[0];
    Assert.That(parameter.Type.Signature!.ToString(), Is.EqualTo("fn(U, i32) -> str"));
  }

  /// <summary>The receiver of a function type is read with its qualifier, type arguments and question mark; that of an extension with its qualifier.</summary>
  [Test]
  public void Receivers_AreReadWhole() {
    var file = KotlinParser.Parse("val a: Outer.Inner<Int>?.(Int) -> Unit = {}\nfun A.B.C.f() = 1\nfun A.B?.g() = 2\nval A.B<Int>.p: Int get() = 1");
    var type = ((KProperty)file.Declarations[0]).Type!;
    Assert.Multiple(() => {
      Assert.That((type.Receiver!.Name, type.Receiver.Nullable, type.Receiver.Arguments.Count), Is.EqualTo(("Outer.Inner", true, 1)));
      Assert.That(((KLambda)((KProperty)file.Declarations[0]).Initializer!).WithReceiver, Is.True);
      Assert.That(((KFunction)file.Declarations[1]).Receiver!.Name, Is.EqualTo("A.B.C"));
      Assert.That(((KFunction)file.Declarations[2]).Receiver!.Nullable, Is.True);
      Assert.That(((KProperty)file.Declarations[3]).Receiver!.Name, Is.EqualTo("A.B"));
    });
  }

}
