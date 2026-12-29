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
