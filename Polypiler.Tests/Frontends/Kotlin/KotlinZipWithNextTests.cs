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
/// <c>zipWithNext</c> (#4278): the transform of each two neighbouring elements, or their pairs, in the order of the
/// receiver, which is evaluated once. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinZipWithNextTests {

  private const string Frame = "class Frame(val ptsMs: Long)\nfun frames(vararg at: Long): List<Frame> = at.map { Frame(it) }\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Frame + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", []));

  private const string Steps = "fun steps(xs: List<Int>): String = xs.zipWithNext { a, b -> b - a }.joinToString(\",\")\n";
  private const string Pairs = "fun pairs(xs: List<String>): String = xs.zipWithNext().joinToString(\";\")\n";
  private const string Ordered = "fun ordered(xs: List<Frame>): Boolean = xs.zipWithNext().all { (a, b) -> b.ptsMs >= a.ptsMs }\n";
  private const string Once = "var calls = 0\nfun source(): List<Int> { calls++; return listOf(1, 4, 9) }\n";

  // The transform of neighbours, none for one or no element; their pairs; the parts of a pair; destructured;
  // a Long and a Double; a range, a set; the receiver evaluated once; forEach destructured.
  [TestCase(Steps + "fun f(): String = steps(listOf(1, 4, 9, 16))", "3,5,7")]
  [TestCase(Steps + "fun f(): String = steps(listOf(5)) + \"|\" + steps(listOf())", "|")]
  [TestCase(Steps + "fun f(): String = steps(listOf(3, 3))", "0")]
  [TestCase(Pairs + "fun f(): String = pairs(listOf(\"a\", \"b\", \"c\"))", "(a, b);(b, c)")]
  [TestCase(Pairs + "fun f(): String = pairs(listOf(\"a\")) + \"|\" + pairs(listOf(\"a\", \"b\"))", "|(a, b)")]
  [TestCase("fun f(): String = listOf(\"x\", \"y\", \"z\").zipWithNext().map { it.first + it.second }.joinToString(\",\")", "xy,yz")]
  [TestCase(Ordered + "fun f(): String = ordered(frames(1, 2, 2)).toString() + \" \" + ordered(frames(3, 2)) + \" \" + ordered(frames())", "true false true")]
  [TestCase("fun f(): String = frames(0, 40, 81, 121).zipWithNext { a, b -> b.ptsMs - a.ptsMs }.joinToString(\",\")", "40,41,40")]
  [TestCase("fun f(): String = listOf(1.0, 2.0, 4.5).zipWithNext { a, b -> (b - a) / 2 }.joinToString(\",\")", "0.5,1.25")]
  [TestCase("fun r(n: Int): String = (1..n).zipWithNext { a, b -> a * b }.joinToString(\",\")\nfun f(): String = r(4) + \"|\" + r(1)", "2,6,12|")]
  [TestCase("fun f(): String = linkedSetOf(3, 1, 2).zipWithNext { a, b -> \"$a$b\" }.joinToString(\",\")", "31,12")]
  [TestCase(Once + "fun f(): String = source().zipWithNext { a, b -> b - a }.size.toString() + \" \" + calls", "2 1")]
  [TestCase("fun f(): String { val out = StringBuilder(); listOf(0f, 0.5f, 2f).zipWithNext().forEach { (a, b) -> out.append(b - a).append(' ') }; return out.toString() }", "0.5 1.5 ")]
  public void ZipWithNext_HasKotlinsMeaning(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  // A zipWithNext the program declares is the one it calls: a class's, an interface's through a safe call, an
  // extension, with a default too; an extension of another type or other parameters leaves the library's.
  [TestCase("class P(val n: Int) { fun zipWithNext(): Int = n + 1 }\nfun f(): String = P(4).zipWithNext().toString()", "5")]
  [TestCase("interface Z { fun zipWithNext(): Int }\nclass P(val n: Int) : Z { override fun zipWithNext(): Int = n + 1 }\nfun g(z: Z?): Int = z?.zipWithNext() ?: -1\nfun f(): String = \"${g(P(4))} ${g(null)}\"", "5 -1")]
  [TestCase("fun List<Int>.zipWithNext(): Int = size * 7\nfun f(): String = listOf(1, 2).zipWithNext().toString()", "14")]
  [TestCase("fun List<Int>.zipWithNext(by: Int = 3): Int = size * by\nfun f(): String = listOf(1, 2).zipWithNext().toString()", "6")]
  [TestCase("fun List<String>.zipWithNext(): Int = 7\nfun f(): String = listOf(1, 2).zipWithNext().joinToString(\";\")", "(1, 2)")]
  [TestCase("fun List<Int>.zipWithNext(by: Int): Int = by\nfun f(): String = listOf(1, 2).zipWithNext().joinToString(\";\") + listOf(1, 2).zipWithNext(9)", "(1, 2)9")]
  [TestCase("fun List<Int>.zipWithNext(by: Int): Int = by\nfun f(): String = listOf(1, 2).zipWithNext { a, b -> a + b }.joinToString()", "3")]
  [TestCase("open class B { fun <T> zipWithNext(x: T): T = x }\nclass P : B()\nfun f(): String = P().zipWithNext(4).toString()", "4")]
  [TestCase("object O { fun zipWithNext(): Int = 8 }\nfun f(): String = O.zipWithNext().toString()", "8")]
  public void AZipWithNextOfTheProgram_IsTheOneCalled(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  [TestCase("fun f(): String = \"abc\".zipWithNext().joinToString()", "zipWithNext of a String")]
  [TestCase("fun f(): String = listOf<Int?>(1, null).zipWithNext { a, b -> a == b }.joinToString()", "zipWithNext of a list of nullable")]
  public void TheOutOfScopeForms_AreRefusedByName(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", Frame + source);
    Assert.That(string.Join("\n", result.Diagnostics.Select(diagnostic => diagnostic.Message)), Does.Contain(message));
  }

  // An extension or a member that takes a trailing lambda hides the library's too, and leaves the form without one.
  [TestCase("fun List<Int>.zipWithNext(g: (Int, Int) -> Int): Int = g(3, size)\nfun f(): String = \"${listOf(1, 2).zipWithNext { a, b -> a * b }} ${listOf(1, 2).zipWithNext()}\"", "6 [(1, 2)]")]
  [TestCase("fun List<Int>.zipWithNext(k: Int = 5, g: (Int) -> Int): Int = g(k)\nfun f(): String = \"${listOf(1, 2).zipWithNext { it + 1 }} ${listOf(1, 2).zipWithNext(8) { it + 1 }}\"", "6 9")]
  [TestCase("class P(val n: Int) { fun zipWithNext(g: (Int, Int) -> Int): Int = g(n, 2) }\nfun f(): String = P(4).zipWithNext { a, b -> a * b }.toString()", "8")]
  [TestCase("class C(val k: Int) { fun List<Int>.zipWithNext(): Int = size * k; fun g(): Int = listOf(1, 2, 3).zipWithNext() }\nfun f(): String = \"${C(7).g()} ${listOf(1, 2).zipWithNext()}\"", "21 [(1, 2)]")]
  public void ADeclaredZipWithNextWithALambdaOrTwoReceivers_IsTheOneCalled(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  // The list is the receiver of run, with and apply or of an extension around the call; a jump out of the lambda.
  [TestCase("fun f(): String { val xs = listOf(1, 4, 9); return \"${xs.run { zipWithNext { a, b -> b - a } }} ${with(xs) { zipWithNext() }}\" }", "[3, 5] [(1, 4), (4, 9)]")]
  [TestCase("fun zipWithNext(): Int = -1\nfun f(): String { val xs = listOf(1, 4, 9); return \"${xs.run { zipWithNext() }} ${zipWithNext()}\" }", "[(1, 4), (4, 9)] -1")]
  [TestCase("fun List<Int>.gaps(): List<Int> = zipWithNext { a, b -> b - a }\nfun f(): String = listOf(1, 4, 9).gaps().toString()", "[3, 5]")]
  [TestCase("fun g(xs: List<Int>): String { xs.zipWithNext { a, b -> if (b < a) return \"down\"; a }; return \"up\" }\nfun f(): String = g(listOf(1, 2, 1)) + g(listOf(1, 2, 3))", "downup")]
  public void ZipWithNext_OfAReceiverInScope_HasKotlinsMeaning(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  [Test]
  public void InCSharp_TheNeighboursAreKotlins() {
    var source = Steps + Pairs + Ordered + Once
      + "fun f(): String = steps(listOf(1, 4, 9, 16)) + \"|\" + steps(listOf(5)) + \"|\" + pairs(listOf(\"a\", \"b\", \"c\")) + \"|\" + ordered(frames(3, 2))"
      + " + \"|\" + frames(0, 40, 81).zipWithNext { a, b -> b.ptsMs - a.ptsMs }.joinToString(\",\") + \"|\" + (1..4).zipWithNext { a, b -> a * b }.joinToString(\",\")"
      + " + \"|\" + linkedSetOf(3, 1, 2).zipWithNext { a, b -> \"$a$b\" }.joinToString(\",\") + \"|\" + source().zipWithNext { a, b -> b - a }.size + \" \" + calls";
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("3,5,7||(a, b);(b, c)|false|40,41|2,6,12|31,12|2 1"));
  }
}
