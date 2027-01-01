using System;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// An exception that leaves the initializer of an object is the cause of an <c>ExceptionInInitializerError</c>, and every
/// later use of the object throws a <c>NoClassDefFoundError</c> (#3968). The C# is compiled and run; the lines it prints are
/// those kotlinc 2.4.21 prints for the same program with <c>main</c> for <c>f</c>.
/// </summary>
[TestFixture, NonParallelizable]
public sealed class KotlinInitializerErrorTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Emitted(string source) => LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;

  /// <summary>The lines <c>f</c> of the program prints in C#, each ended by '~'.</summary>
  private static string Printed(string source) {
    var compiled = GeneratedCSharp.Compile(Emitted(source), false);
    using var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "~" };
    var previous = Console.Out;
    try {
      Console.SetOut(output);
      compiled.Method("f").Invoke(null, []);
    } finally {
      Console.SetOut(previous);
    }

    return output.ToString();
  }

  private const string Show = "catch (e: Throwable) { println(e::class.simpleName + \" \" + e.message + \" \" + e.cause?.message) }";

  private const string Boom = "object O { val x: Int = error(\"boom\") }\n";

  // 1 - the program of the issue
  [Test]
  public void AnInitializerThatThrows_IsAnErrorAndTheObjectIsLost()
    => Assert.That(Printed(Boom + "fun f() {\n  try { println(O.x) } catch (e: Throwable) { println(e::class.simpleName + \" \" + e.cause?.message) }\n"
      + "  try { println(O.x) } catch (e: Throwable) { println(e::class.simpleName) }\n}"), Is.EqualTo("ExceptionInInitializerError boom~NoClassDefFoundError~"));

  // 2 - an init block of a companion, met by an instance of the class; the name has the package and the classes around it.
  [Test]
  public void AnInitBlockOfACompanion_FailsTheSameWay()
    => Assert.That(Printed("package p.q\nclass Outer {\n  class C(val n: Int) { companion object { init { throw IllegalStateException(\"x\") } } }\n}\n"
      + $"fun f() {{\n  for (i in 0..1) try {{ println(Outer.C(3).n) }} {Show.Replace(" + \" \" + e.cause?.message", "", StringComparison.Ordinal)}\n}}"),
      Is.EqualTo("ExceptionInInitializerError null~NoClassDefFoundError Could not initialize class p.q.Outer$C~"));

  // 3 - an initializer that may throw and does not: once, and the object works on.
  [Test]
  public void AnInitializerThatCompletes_RunsOnce()
    => Assert.That(Printed("fun y(i: Int) = 12 / i\nobject O { val x = y(3).also { println(\"init\") } }\nfun f() {\n  for (i in 0..1) try { println(O.x) } " + Show + "\n}"), Is.EqualTo("init~4~4~"));

  // 4 - the last statement throws: the ones before it ran once.
  [Test]
  public void AThrowInTheLastStatement_FollowsTheOthersOnce()
    => Assert.That(Printed("object O {\n  val a = 1\n  init { println(\"first\") }\n  init { println(\"second \" + a) }\n  val b = \"z\".toInt()\n}\nfun f() {\n  for (i in 0..1) try { println(O.b) } catch (e: Throwable) { println(e::class.simpleName) }\n}"),
      Is.EqualTo("first~second 1~ExceptionInInitializerError~NoClassDefFoundError~"));

  // 5 - which clauses take the errors: Error, LinkageError, the class itself and Throwable; no class of Exception, and not the other error.
  [TestCase("Error", "caught~caught~")]
  [TestCase("LinkageError", "caught~caught~")]
  [TestCase("java.lang.Error", "caught~caught~")]
  [TestCase("Throwable", "caught~caught~")]
  [TestCase("ExceptionInInitializerError", "caught~past~")]
  [TestCase("NoClassDefFoundError", "past~caught~")]
  [TestCase("Exception", "past~past~")]
  [TestCase("RuntimeException", "past~past~")]
  [TestCase("IllegalStateException", "past~past~")]
  public void AClause_TakesTheErrorsItsClassHas(string type, string expected)
    => Assert.That(Printed(Boom + $"fun f() {{\n  for (i in 0..1)\n    try {{\n      try {{ println(O.x) }} catch (e: {type}) {{ println(\"caught\") }}\n    }} catch (e: Throwable) {{ println(\"past\") }}\n}}"), Is.EqualTo(expected));

  // An ordinary exception is still one of Exception and not an Error, also beside an object that may fail.
  [Test]
  public void AnotherException_IsNoError()
    => Assert.That(Printed(Boom + "fun f() {\n  try { println(\"q\".toInt()) } catch (e: Error) { println(\"error\") } catch (e: Exception) { println(e::class.simpleName) }\n  println(runCatching { O.x }.getOrDefault(-1))\n}"),
      Is.EqualTo("NumberFormatException~-1~"));

  // The error of an object an initializer uses leaves as it is, and both objects are lost.
  [Test]
  public void AnErrorOfAnotherObject_IsNotWrappedAgain()
    => Assert.That(Printed(Boom + "object P { val y = O.x + 1 }\nfun f() {\n  try { println(P.y) } catch (e: Error) { println(e::class.simpleName + \" \" + e.cause?.message) }\n"
      + "  try { println(P.y) } catch (e: Error) { println(e.message) }\n  try { println(O.x) } catch (e: Error) { println(e.message) }\n}"),
      Is.EqualTo("ExceptionInInitializerError boom~Could not initialize class P~Could not initialize class O~"));

  // A property whose initializer calls a function of the file throws at the first use, not where the module is loaded.
  [Test]
  public void AThrowingCall_WaitsForTheFirstUse()
    => Assert.That(Printed("fun zero() = 0\nobject O { val q = 7 / zero() }\nfun f() {\n  println(\"start\")\n  try { println(O.q) } catch (e: Error) { println(e::class.simpleName) }\n}"), Is.EqualTo("start~ExceptionInInitializerError~"));

  /// <summary>Whether the initializer of an object with these members gets a try: the calm ones have none.</summary>
  [TestCase("var a = 1; init { a = 2 }", false)]
  [TestCase("val a = 3; val b = -a * 2 + a / 4; init { println(\"$a $b\") }", false)]
  [TestCase("val z = IntArray(4); val a = mutableListOf(1, 2); val c = intArrayOf(1, 2); init { println(a) }", false)]
  [TestCase("val a = Int.MAX_VALUE; init { val t = a; if (t > 3) println(t) else { println(1) } }", false)]
  [TestCase("val a = 3; val b = 4 / (a - 3); init { println(b) }", true)]
  [TestCase("val z = IntArray(4); val a = 1; init { z[4] = 1 }", true)]
  [TestCase("var a = 1; init { a = \"5\".toInt() }", true)]
  [TestCase("val a = ArrayList<Int>(-1); init { println(a) }", true)]
  public void OnlyAnInitializerThatMayThrow_IsGuarded(string members, bool guarded) {
    var module = Import($"object O {{\n  {members.Replace("; ", "\n  ", StringComparison.Ordinal)}\n}}\nfun g() {{ println(O.a) }}\nfun f(): Int = try {{ \"1\".toInt() }} catch (e: Exception) {{ 0 }}");
    Assert.That(module.Globals.Any(global => global.Name.EndsWith("kotlin_failed", StringComparison.Ordinal)), Is.EqualTo(guarded));
    Assert.That(module.Types.OfType<IrClassType>().Count(type => type.Name is "ExceptionInInitializerError" or "NoClassDefFoundError"), Is.EqualTo(guarded ? 2 : 0));
  }

  // A program that catches nothing keeps the initializer it had.
  [Test]
  public void AProgramWithoutACatch_HasNoErrors()
    => Assert.That(Emitted(Boom + "fun f() = O.x"), Does.Not.Contain("ExceptionInInitializerError").And.Not.Contain("catch").And.Contain("throw new global::System.InvalidOperationException(\"boom\");"));

  // The class of an exception: the most derived one known, a class of the program among them.
  [TestCase("throw IllegalArgumentException(\"a\")", "IllegalArgumentException")]
  [TestCase("throw IllegalStateException(\"a\")", "IllegalStateException")]
  [TestCase("throw UnsupportedOperationException(\"a\")", "UnsupportedOperationException")]
  [TestCase("throw NoSuchElementException(\"a\")", "NoSuchElementException")]
  [TestCase("throw Own(\"a\")", "Own")]
  [TestCase("println(1 / zero())", "ArithmeticException")]
  [TestCase("println(IntArray(zero() - 1).size)", "NegativeArraySizeException")]
  [TestCase("println(\"q\".toInt())", "NumberFormatException")]
  public void TheClassOfAnException_IsTheOneItHas(string statement, string expected)
    => Assert.That(Printed($"open class Own(message: String) : IllegalArgumentException(message)\nfun zero() = 0\nfun f() {{\n  try {{ {statement} }} catch (e: Throwable) {{ println(e::class.simpleName) }}\n}}"), Is.EqualTo(expected + "~"));

  // An index outside is one of three classes of the JVM, which the IR does not tell apart: no name rather than a wrong one.
  [TestCase("println(intArrayOf(1)[zero() + 1])")]
  [TestCase("throw RuntimeException(\"a\")")]
  public void AClassTheIrDoesNotKnow_HasNoName(string statement)
    => Assert.That(Printed($"fun zero() = 0\nfun f() {{\n  try {{\n    try {{ {statement} }} catch (e: Throwable) {{ println(e::class.simpleName) }}\n  }} catch (e: UnsupportedOperationException) {{ println(\"unknown\") }}\n}}"), Is.EqualTo("unknown~"));

  // The cause of any other exception is null, as the subset makes none with a cause.
  [Test]
  public void AnExceptionWithoutACause_HasNone()
    => Assert.That(Printed("fun f() {\n  try { error(\"a\") } catch (e: Exception) { println(e.cause?.message)\n    println(e.message) }\n}"), Is.EqualTo("null~a~"));

  // Where no initializer may throw, no exception of the module is an Error: a clause of one is refused as before.
  [TestCase("Error")]
  [TestCase("ExceptionInInitializerError")]
  public void AClauseOfAnError_WithoutSuchAnObject_IsRefused(string type) {
    var result = KotlinFrontend.Import("Snippet.kt", $"fun f(): Int = try {{ 1 }} catch (e: {type}) {{ 2 }}");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.ToString()), Has.Some.Contains($"a catch of {type}"));
  }

}
