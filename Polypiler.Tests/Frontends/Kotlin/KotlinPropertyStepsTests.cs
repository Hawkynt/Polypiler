using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Increments and decrements of properties used as values (#2840): the assignment <c>p += 1</c> run where
/// the expression stands, its value the one after it (a prefix) or before it (a postfix). The outcomes
/// are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinPropertyStepsTests {

  private const string Source = "class S(private val need: Int) {\n  private var calm = 0\n  var level: Int = 5\n    private set\n  var seen = 0L\n"
    + "  fun step(): Int {\n    if (++calm >= need) calm = 0\n    return calm\n  }\n  fun down(): Int = level-- * 10 + this.level\n  fun mark(): Long = seen++ + ++this.seen\n}\n"
    + "var total = 0\nfun bump(): Int = ++total + total++\n"
    + "fun f(a: Int): String {\n  total = a\n  val s = S(a)\n  val r = \"\" + s.step() + s.step() + s.step()\n  return r + \" \" + s.down() + \" \" + s.mark() + s.mark() + \" \" + bump() + total\n}";

  // A prefix increment of a private field in a condition, reaching its limit at once and later; a postfix
  // decrement of a property with a private setter; a Long property through this.; a var of the file.
  [TestCase(1, "000 54 26 43")]
  [TestCase(3, "120 54 26 85")]
  public void TheStep_IsTheAssignmentWhereItStands(int a, string expected) {
    var result = KotlinFrontend.Import("Snippet.kt", Source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [a])), Is.EqualTo(expected));
  }

  /// <summary>A step of a <c>Char</c> of the file beside a <c>UShort</c> is still refused.</summary>
  [Test]
  public void AStepOfACharOfTheFileBesideAUShort_IsRefused() {
    var result = KotlinFrontend.Import("Snippet.kt", "typealias W = UShort\nvar ch = 'a'\nfun f(a: Int): Int = (++ch).code + a");
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("of a Char or UShort property of the file"), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
