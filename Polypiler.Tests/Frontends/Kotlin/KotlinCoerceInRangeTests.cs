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
/// <c>x.coerceIn(range)</c> of an <c>Int</c> with an <c>IntRange</c> and of a <c>Long</c> with a <c>LongRange</c>
/// (#4381). The expected values are those kotlinc 2.4.21 prints.
/// </summary>
[TestFixture]
public sealed class KotlinCoerceInRangeTests {

  private const string Source = "object Xbrz {\n  val FACTORS = 2..6\n}\n"
    + "fun f(a: Int): String {\n  val r = 2..6\n  val l = 10L..20L\n"
    + "  val e = try { a.coerceIn(5..4).toString() } catch (x: IllegalArgumentException) { x.message }\n"
    + "  val d = try { a.coerceIn(IntRange.EMPTY).toString() } catch (x: IllegalArgumentException) { x.message }\n"
    + "  return \"${a.coerceIn(r)} ${(a * 3L).coerceIn(l)} ${a.coerceIn(1..1)} ${a.coerceIn(Xbrz.FACTORS)} $e | $d\"\n}\n";

  private const string Empty = "Cannot coerce value to an empty range: 5..4. | Cannot coerce value to an empty range: 1..0.";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  [TestCase(0, "2 10 1 2 " + Empty)]
  [TestCase(2, "2 10 1 2 " + Empty)]
  [TestCase(4, "4 12 1 4 " + Empty)]
  [TestCase(6, "6 18 1 6 " + Empty)]
  [TestCase(9, "6 20 1 6 " + Empty)]
  public void CoerceIn_ClampsToTheRange(int a, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Source), new PrototypeCall("f", [a])), Is.EqualTo(expected));

  [Test]
  public void CoerceIn_RunsInCSharp() {
    var text = LegalizedCSharp.Emit(Import(Source), CSharpProfile.Default)[0].Content;
    var compiled = GeneratedCSharp.Compile(text, false);
    Assert.Multiple(() => {
      Assert.That(compiled.Method("f").Invoke(null, [0]), Is.EqualTo("2 10 1 2 " + Empty), text);
      Assert.That(compiled.Method("f").Invoke(null, [9]), Is.EqualTo("6 20 1 6 " + Empty), text);
    });
  }

  // kotlinc refuses a LongRange for an Int; a list is no range.
  [TestCase("fun f(a: Int): Int = a.coerceIn(1L..2L)", "PLY1601")]
  [TestCase("fun f(a: Int): Int = a.coerceIn(listOf(1, 2))", "PLY1601")]
  public void OtherArguments_AreRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), string.Join("\n", result.Diagnostics));
    });
  }
}
