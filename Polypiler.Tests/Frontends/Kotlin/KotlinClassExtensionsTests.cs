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
/// Extension functions declared in a class (#4301): two receivers, the instance of the class and the value the
/// function is called on; the members of the extension receiver seen first, those of the class through its instance.
/// The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinClassExtensionsTests {

  private const string Tester = "class TestPattern(val k: Int) { fun colour(x: Int, y: Int, w: Int, h: Int): Int = k * (x + y) + w - h }\n"
    + "class Tester {\n  private val w = 10\n  private val h = 3\n  var calls = 0\n"
    + "  private fun TestPattern.at(x: Int, y: Int) = colour(x, y, w, h)\n"
    + "  private fun ByteArray.u16(at: Int) = ((this[at].toInt() and 255) shl 8) or (this[at + 1].toInt() and 255)\n"
    + "  private fun Int.scaled(): Int { calls++; return this * w }\n"
    + "  private fun TestPattern.both() = at(1, 1) + k + this.k + w\n"
    + "  fun run(): String {\n    val p = TestPattern(2)\n    val bytes = byteArrayOf(1, 2, -1, 0)\n"
    + "    return \"${p.at(1, 2)} ${bytes.u16(0)} ${bytes.u16(2)} ${3.scaled()} $calls ${p.both()} ${listOf(1, 2).map { it.scaled() }} $calls\"\n  }\n}\n"
    + "object Holder { private val base = 100\n fun Int.plusBase() = this + base\n fun go() = 5.plusBase() }\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", []));

  // Both receivers; the extension receiver alone; a block body that changes the class; one calling another; in a lambda; an object.
  [Test]
  public void BothReceivers_AreKotlins()
    => Assert.That(Run(Tester + "fun f(): String = Tester().run() + \"|\" + Holder.go()"), Is.EqualTo("13 258 65280 30 1 25 [10, 20] 3|105"));

  [TestCase("class C { val p = 1\n val Int.twice: Int get() = this * 2\n fun f() = 3.twice }\nfun f(): Int = C().f()", "the extension property 'Int.twice' of a class")]
  [TestCase("interface I { fun Int.twice(): Int = this * 2 }\nfun f(): Int = 1", "the extension function 'Int.twice' of an interface")]
  public void TheOutOfScopeForms_AreRefusedByName(string source, string message)
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics.Select(diagnostic => diagnostic.Message)), Does.Contain(message));

  [Test]
  public void InCSharp_BothReceiversAreKotlins() {
    var text = LegalizedCSharp.Emit(Import(Tester + "fun f(): String = Tester().run() + \"|\" + Holder.go()"), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("13 258 65280 30 1 25 [10, 20] 3|105"));
  }
}
