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
/// The statements a call's lowering needs run where the call stands (#4303): after the operands Kotlin evaluates
/// before it in its statement, which they could change. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinOperandOrderTests {

  private const string Counter = "class T {\n  var calls = 0\n  private fun sc(x: Int): Int { calls++; return x * 10 }\n"
    + "  private fun three(a: Int, b: Int, c: List<Int>) = \"$a $b $c\"\n"
    + "  fun template(): String = \"${sc(3)} $calls ${listOf(1, 2).map { sc(it) }} $calls\"\n"
    + "  fun argument(): String = three(sc(3), calls, listOf(1).map { sc(it) })\n"
    + "  fun binary(): Int = sc(1) + calls * 100 + listOf(1).map { sc(it) }.size + calls * 1000\n"
    + "  fun first(): Int = listOf(1).map { sc(it) }.size + calls\n}\n"
    + "fun f(): String = T().template() + \"|\" + T().argument() + \"|\" + T().binary() + \"|\" + T().first() + \"|\" + \"a ${listOf(1).map { it }}\"\n";

  private const string Expected = "30 1 [10, 20] 3|30 1 [10]|2111|2|a [1]";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  // A template, an argument, a binary operator; first in the statement; only literals before it.
  [Test]
  public void OperandsBeforeAnInlinedCall_RunFirst()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Counter), new PrototypeCall("f", [])), Is.EqualTo(Expected));

  private const string Counted = "var c = 0\nfun s(x: Int): Int { c++\n return x * 10 }\n";

  [TestCase("fun f(): String { var x = 1\n val g = { x++ }\n fun h(): Int { x += 7\n return x }\n return \"${x + listOf(1, 2).sumOf { g() } + x} $x ${listOf(1).map { h() }} $x\" }", "7 3 [10] 10", TestName = "{m}(a closure or a local function changes the variable read before)")]
  [TestCase("class B(val n: Int) { fun t(b: List<Int>) = \"$n $b\" }\nfun f(): String { var b = B(1)\n return b.t(listOf(1).map { b = B(it + 5)\n it }) + b.n }", "1 [1]6", TestName = "{m}(the receiver is replaced)")]
  [TestCase("fun g(n: Int): Int = s(1) + (s(2) - listOf(1, 2).sumOf { if (it == n) return c\n s(it) })\nfun f(): String = \"${g(1)} ${g(2)} ${g(5)} $c\"", "2 5 0 9", TestName = "{m}(a return leaves from the lambda)")]
  [TestCase("fun g(x: Int?): Int { val r = s(1) + listOf(1).sumOf { it + (x ?: return c * 1000) }\n return r }\nfun f(): String = \"${g(null)} ${g(3)}\"", "1000 14", TestName = "{m}(a return on the right of an elvis in the lambda)")]
  [TestCase("fun f(): String { var t = \"\"\n for (i in 1..3) t += s(i) + listOf(i).sumOf { if (it == 2) continue\n it }\n for (i in 1..3) t += s(i) + listOf(i).sumOf { if (it == 3) break\n it }\n return \"$t $c\" }", "11331122 6", TestName = "{m}(a break and a continue leave from the lambda)")]
  [TestCase("fun f(): String { var t = \"\"\n outer@ for (i in 1..3) t += s(i) + listOf(1, 2).sumOf { a -> listOf(a).sumOf { if (it == 2 && i == 2) continue@outer\n var k = 0\n for (j in 1..5) { if (j == 3) break\n k += j }\n k } }\n return \"$t $c\" }", "1636 3", TestName = "{m}(a labelled continue leaves two lambdas, a break of a loop in the lambda none)")]
  [TestCase("fun f(): String { var t = \"\"\n for (n in 1..3) { var x = 1\n x += listOf(1, 2).sumOf { x = 50\n if (it == n) continue\n it }\n t += \"$x;\" }\n return t }", "4;", TestName = "{m}(a jump of a lambda after a compound assignment read its variable)")]
  [TestCase("fun t(a: List<Int>, b: MutableList<Int>, m: Int) = \"$a $b $m\"\nfun g(n: Int): String = t(emptyList(), mutableListOf(), listOf(1, 2).sumOf { if (it == n) return \"r\"\n it })\nfun f(): String = g(2) + g(9)", "r[] [] 3", TestName = "{m}(an empty collection before a jump keeps the type of its parameter)")]
  [TestCase("fun t(a: Int = s(1), b: Int = s(2), d: Int = b + s(3), e: Int = c) = \"$a $b $d $e\"\nfun f(): String = \"${t()} ${t(b = s(9))} ${t(s(8))} $c\"", "10 20 50 3 10 90 120 6 80 20 50 9 9", TestName = "{m}(a default read by a later one is computed once and in order)")]
  [TestCase("fun t(a: Int, b: Int = c, d: Int = listOf(1, 2).sumOf { s(it) } + a) = \"$a $b $d\"\nfun f(): String = t(s(1)) + \" $c\"", "10 1 40 3", TestName = "{m}(a default before one whose loop changes what it reads)")]
  [TestCase("class B(val n: Int = c + listOf(1, 2).sumOf { s(it) } + c, val v: String = \"$n $c ${listOf(1).map { s(it) }} $c\")\nfun f(): String = \"${B().v} ${B(5).v}\"", "32 2 [10] 3 5 3 [10] 4", TestName = "{m}(the defaults of a constructor)")]
  [TestCase("interface I { fun t(): Int }\nfun f(): String { val i = object : I { override fun t() = c + listOf(1, 2).sumOf { s(it) } + c }\n val g: (Int) -> Int = { s(it) + listOf(it).sumOf { q -> s(q) } + c }\n return \"${i.t()} ${g(2)}\" }", "32 44", TestName = "{m}(the bodies of an object expression and of a lambda)")]
  public void WhatStandsBeforeAnInlinedCall_IsEvaluatedFirst(string source, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Counted + source), new PrototypeCall("f", [])), Is.EqualTo(expected));

  // Where nothing unsettled runs before the call, its statements stay in front of the statement.
  [TestCase("fun f(): String = \"a ${listOf(1).map { it }}\"")]
  [TestCase("fun f(): Int { val k = 2\n return k + listOf(1).map { it }.size }")]
  public void SettledOperandsBefore_KeepTheStatementsInFront(string source)
    => Assert.That(IrTree.Nodes(Import(source).Functions.Single(function => function.Name == "f").Body).OfType<IrBlockValue>(), Is.Empty);

  [Test]
  public void InCSharp_OperandsBeforeAnInlinedCallRunFirst() {
    var text = LegalizedCSharp.Emit(Import(Counter), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(Expected));
  }
}
