using System;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The unsigned compare, division and remainder of <c>java.lang.Long</c> and <c>Integer</c> (#2952). The
/// outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinJavaUnsignedTests {

  private const string Source = "fun f(a: Int): String {\n  val l = a.toLong() - 2L\n  val big = Long.MIN_VALUE + a\n  val i = a - 2\n  return \"\" + java.lang.Long.compareUnsigned(l, 3L) + \" \" + java.lang.Long.compareUnsigned(big, Long.MAX_VALUE) + \" \" + java.lang.Long.compareUnsigned(l, l) +\n    \" \" + java.lang.Long.divideUnsigned(l, 7L) + \" \" + java.lang.Long.remainderUnsigned(l, 7L) + \" \" + Integer.compareUnsigned(i, 1) +\n    \" \" + Integer.divideUnsigned(i, 3) + \" \" + Integer.remainderUnsigned(i, 3) + \" \" + java.lang.Long.divideUnsigned(-1L, l.coerceAtLeast(1L))\n}\nfun g(a: Int): String = try { \"\" + java.lang.Long.divideUnsigned(5L, a.toLong()) } catch (e: ArithmeticException) { \"zero\" }";

  private static string Run(string function, int a) {
    var result = KotlinFrontend.Import("Snippet.kt", Source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    return PrototypeFixture.InterpretedOutcome(module, new PrototypeCall(function, [a]));
  }

  // Negative values read as large unsigned ones, equal values, the minimum against the maximum, -1 divided.
  [TestCase("f", 0, "1 1 0 2635249153387078802 0 1 1431655764 2 -1")]
  [TestCase("f", 2, "-1 1 0 0 0 -1 0 0 -1")]
  [TestCase("f", 5, "0 1 0 0 3 1 1 0 6148914691236517205")]
  // A zero divisor throws ArithmeticException.
  [TestCase("g", 0, "zero")]
  [TestCase("g", 2, "2")]
  public void TheUnsignedArithmetic_IsTheJvms(string function, int a, string expected)
    => Assert.That(Run(function, a), Is.EqualTo(expected));

}
