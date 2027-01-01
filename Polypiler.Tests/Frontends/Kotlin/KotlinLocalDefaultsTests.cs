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
/// Defaults of the parameters of a local function in a member of a class (#4333): a call that leaves a parameter out takes
/// its default, evaluated at each call after the arguments the call gives. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinLocalDefaultsTests {

  private const string Defaults = "enum class Sys { AUTO, PAL }\nclass T {\n    private var calls = 0\n    private fun next(): Int { calls++; return calls * 10 }\n    fun g(): String {\n        var base = 1\n        fun of(ms: Int, system: Sys = Sys.AUTO, pal: Boolean = false) = \"$ms/$system/$pal\"\n        fun fresh(x: Int, tag: Int = next(), list: MutableList<Int> = mutableListOf()): String { list.add(x); return \"$tag:${list.size}\" }\n        fun read(x: Int, y: Int = base) = x + y\n        val a = of(40)\n        val b = of(39, Sys.PAL)\n        val c = of(1, pal = true)\n        val d = of(system = Sys.PAL, ms = 2)\n        val e = fresh(1) + \",\" + fresh(2) + \",\" + fresh(3, 7)\n        val r1 = read(1)\n        base = 5\n        val r2 = read(1)\n        val f = of(pal = next() > 0, ms = next())\n        return \"$a $b $c $d $e $r1 $r2 $f $calls\"\n    }\n}\nfun f(): String = T().g()\n";

  private const string Expected = "40/AUTO/false 39/PAL/false 1/AUTO/true 2/PAL/false 10:1,20:1,7:1 2 6 40/AUTO/true 4";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Messages(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics.Select(diagnostic => diagnostic.Message));

  // All left out, one given, named after a skipped one, named out of order, a default per call, a variable read at the call, the order.
  [Test]
  public void Defaults_AreKotlins()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Defaults), new PrototypeCall("f", [])), Is.EqualTo(Expected));

  // A local function with a default that assigns a variable of the member.
  [Test]
  public void ADefaultedFunctionThatAssigns_AssignsTheMembersVariable() {
    var source = "class C(var k: Int) {\n  fun m(): Int {\n    var n = 0\n    fun g(d: Int = 1) {\n      n = k + d\n    }\n    g()\n    return n\n  }\n}\nfun f(): Int = C(1).m()";
    Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [])), Is.EqualTo("2"));
  }

  [TestCase("class S {\n  fun g(): Int {\n    fun h(a: Int, b: Int = a): Int = a + b\n    return h(1)\n  }\n}", "reads the parameter 'a'")]
  [TestCase("class S {\n  fun g(): Int {\n    val k = 1\n    fun h(a: Int = k): Int = a\n    if (k > 0) {\n      val k = 2\n      return h()\n    }\n    return 0\n  }\n}", "reads 'k', which a declaration between them shadows")]
  [TestCase("class S {\n  fun g(a: Int): Int {\n    fun h(vararg n: Int): Int = n.size\n    return h(a, a)\n  }\n}", "with a vararg, is outside the imported subset")]
  public void TheOutOfScopeForms_AreRefusedByName(string source, string message)
    => Assert.That(Messages(source), Does.Contain(message));

  [Test]
  public void InCSharp_DefaultsAreKotlins() {
    var text = LegalizedCSharp.Emit(Import(Defaults), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(Expected));
  }
}
