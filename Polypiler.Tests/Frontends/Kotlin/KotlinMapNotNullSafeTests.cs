using System;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>mapNotNull</c> of a lambda whose value is a safe call drops the nulls (#2740): the lambda's
/// result is nullable, also where the safe call's <c>let</c> takes a callable reference. The outcomes
/// are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinMapNotNullSafeTests {

  private const string Classes = "class Box(val s: String)\nclass C(val v: Int)\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Classes + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  private const string Names = "fun f(a: Int): String = listOf(\"x\", \"\", \"y$a\").mapNotNull { it.takeIf { s -> s.isNotEmpty() }?.let(::Box) }.joinToString(\",\") { it.s }";
  private const string References = "fun f(a: Int): Int = listOf(a, 0, 2).mapNotNull { it.takeIf { x -> x != 0 }?.let(::C) }.size";
  private const string Lambda = "fun f(a: Int): Int = listOf(a, 0, 2).mapNotNull { it.takeIf { x -> x != 0 }?.let { x -> C(x) } }.sumOf { it.v }";
  private const string Member = "fun f(a: Int): Int = listOf(\"ab\", \"\", \"c\".repeat(a)).mapNotNull { it.takeIf { s -> s.isNotEmpty() }?.length }.sumOf { it }";
  private const string Plain = "fun f(a: Int): Int = listOf(a, 0, 2).mapNotNull { if (it == 0) null else C(it) }.size";

  // A safe call of let of a constructor reference, of let of a lambda and of a member on the nullable value takeIf gives; a lambda giving null itself.
  [TestCase(Names, 0, "x,y0")]
  [TestCase(Names, 3, "x,y3")]
  [TestCase(References, 0, "1")]
  [TestCase(References, 3, "2")]
  [TestCase(Lambda, 0, "2")]
  [TestCase(Lambda, 1, "3")]
  [TestCase(Lambda, 3, "5")]
  [TestCase(Member, 0, "2")]
  [TestCase(Member, 3, "5")]
  [TestCase(Plain, 0, "1")]
  [TestCase(Plain, 3, "2")]
  public void MapNotNullOfASafeCall_DropsTheNulls(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  private const string Shapes = "open class Base(val b: Int)\nclass Sub(b: Int, val s: String) : Base(b)\nfun all(a: Int): List<Base> = listOf(Base(a), Sub(a, \"x\"), Base(3))\n";

  /// <summary>A lambda whose value is a safe cast, or a cast to a nullable type, is nullable too (#2746).</summary>
  [TestCase("fun f(a: Int): String = all(a).mapNotNull { it as? Sub }.joinToString(\",\") { it.s + it.b }", "x5")]
  [TestCase("fun f(a: Int): String = all(a)[0].let { it as? Sub }?.s ?: \"none\"", "none")]
  [TestCase("fun f(a: Int): String = all(a)[1].let { it as? Sub }?.s ?: \"none\"", "x")]
  [TestCase("fun g(b: Base): Sub? = b.let { it as Sub? }\nfun f(a: Int): String = g(all(a)[1])?.s ?: \"none\"", "x")]
  [TestCase("fun f(a: Int): String = all(a).filter { it is Sub }.map { it as Sub }.joinToString(\",\") { it.s }", "x")]
  public void ALambdaOfASafeCast_KeepsItsNull(string source, string expected)
    => Assert.That(Run(Shapes + source, 5), Is.EqualTo(expected));

  /// <summary><c>map</c> keeps the nulls of a safe cast, and a list of nullable elements is refused by name (#2746), not a trap when it runs.</summary>
  [Test]
  public void AMapOfASafeCast_IsRefusedByName()
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", Classes + Shapes + "fun f(a: Int): Int = all(a).map { it as? Sub }.size").Diagnostics),
      Does.Contain("a List<Sub?> of nullable elements is outside the imported subset"));

}
