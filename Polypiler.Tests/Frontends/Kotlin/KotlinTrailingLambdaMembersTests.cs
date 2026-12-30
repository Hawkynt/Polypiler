using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// A trailing lambda as the last argument of a method, a function of an object or a companion, and an extension
/// function (#4297), as it already was of a function of the file. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinTrailingLambdaMembersTests {

  private const string Declarations = "object C { fun d(at: (Int, Int) -> Int): Pair<Int, Int> = Pair(at(1, 2), at(3, 4)) }\n"
    + "class P(val k: Int) { fun each(f: (Int) -> Unit) { for (i in 0 until k) f(i) }\n fun twice(n: Int, f: (Int) -> Int): Int = f(f(n)) }\n"
    + "fun Int.times(f: (Int) -> Int): Int = f(this)\n"
    + "class Box(val v: Int) { companion object { fun of(f: () -> Int): Box = Box(f()) } }\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Declarations + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", []));

  private const string Destructured = "fun f(): String { val (a, b) = C.d { x, _ -> x * 10 }; return \"$a $b\" }";
  private const string Each = "fun f(): String { val sb = StringBuilder(); P(3).each { sb.append(it) }; return sb.toString() }";

  // An object's function destructured; a method of a Unit lambda and of another argument; an extension; a companion; in parentheses.
  [TestCase(Destructured, "10 30")]
  [TestCase(Each, "012")]
  [TestCase("fun f(): Int = P(0).twice(3) { it * 2 }", "12")]
  [TestCase("fun f(): Int = 5.times { it + 1 }", "6")]
  [TestCase("fun f(): Int = Box.of { 7 }.v", "7")]
  [TestCase("fun f(): String = \"\" + C.d({ x, y -> x + y })", "(3, 7)")]
  public void ATrailingLambda_IsTheLastArgument(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  [Test]
  public void InCSharp_TheCallsAreKotlins() {
    var source = Destructured.Replace("fun f(", "fun g(", StringComparison.Ordinal) + "\n" + Each.Replace("fun f(", "fun h(", StringComparison.Ordinal) + "\n"
      + "fun f(): String = g() + \"|\" + h() + \"|\" + P(0).twice(3) { it * 2 } + \"|\" + 5.times { it + 1 } + \"|\" + Box.of { 7 }.v + \"|\" + C.d({ x, y -> x + y })";
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("10 30|012|12|6|7|(3, 7)"));
  }
}
