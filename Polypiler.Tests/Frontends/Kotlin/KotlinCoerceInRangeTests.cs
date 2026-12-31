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

  // The receiver is read before the range runs, whatever the range changes; kotlinc 2.4.21 prints these values.
  [TestCase("var x = a\n  val r = x.coerceIn(x++..x + 3)\n  return \"$r $x\"", "3 4")]
  [TestCase("var x = a.toLong()\n  val r = x.coerceIn(x--..9L)\n  return \"$r $x\"", "3 2")]
  [TestCase("var x = a\n  val r = x.coerceIn(5.let { x = 50; 2..60 })\n  return \"$r $x\"", "3 50")]
  [TestCase("var x = a\n  val r = x.coerceIn(listOf(1, 2).map { x += it; x }.let { it[0]..90 })\n  return \"$r $x\"", "4 6")]
  [TestCase("var x = a\n  return \"$x ${x.coerceIn(x++..x + 3)} $x\"", "3 3 4")]
  [TestCase("var x = 9\n  var r = 2..6\n  x = x.coerceIn(r)\n  r = 1..a\n  return \"${x.coerceIn(r)} $x\"", "3 6")]
  public void CoerceIn_ReadsTheReceiverBeforeTheRange(string body, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import("fun f(a: Int): String {\n  " + body + "\n}\n"), new PrototypeCall("f", [3])), Is.EqualTo(expected));

  [TestCase("a.coerceIn(3 until 3)", "3..2")]
  [TestCase("a.coerceIn(1 until Int.MIN_VALUE)", "1..0")]
  [TestCase("a.coerceIn(-1..-5)", "-1..-5")]
  [TestCase("a.toLong().coerceIn(LongRange.EMPTY)", "1..0")]
  [TestCase("a.toLong().coerceIn(Long.MAX_VALUE..Long.MIN_VALUE)", "9223372036854775807..-9223372036854775808")]
  public void AnEmptyRange_IsNamedInTheMessage(string call, string range)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import("fun f(a: Int): String? = try { " + call + ".toString() } catch (x: IllegalArgumentException) { x.message }"), new PrototypeCall("f", [3])),
      Is.EqualTo($"Cannot coerce value to an empty range: {range}."));

  [TestCase("a.coerceIn(Int.MIN_VALUE..Int.MAX_VALUE).toString()", "3")]
  [TestCase("a.coerceIn(2 until 6).toString()", "3")]
  [TestCase("(a + 9).coerceIn(2..<6).toString()", "5")]
  [TestCase("Long.MIN_VALUE.coerceIn(-1L..5L).toString()", "-1")]
  [TestCase("a.coerceIn(0..a.coerceIn(1..2)).toString()", "2")]
  [TestCase("listOf(1, 4, 9).map { it.coerceIn(2..6) }.toString()", "[2, 4, 6]")]
  public void CoerceIn_OfOtherRanges(string value, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import("fun f(a: Int): String = " + value), new PrototypeCall("f", [3])), Is.EqualTo(expected));

  // kotlinc refuses a LongRange for an Int; a list is no range.
  [TestCase("fun f(a: Int): Int = a.coerceIn(1L..2L)", "PLY1601")]
  [TestCase("fun f(a: Int): Int = a.coerceIn(listOf(1, 2))", "PLY1601")]
  [TestCase("fun f(a: Long): Long = a.coerceIn(1..2)", "PLY1601")]
  public void OtherArguments_AreRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), string.Join("\n", result.Diagnostics));
    });
  }
}
