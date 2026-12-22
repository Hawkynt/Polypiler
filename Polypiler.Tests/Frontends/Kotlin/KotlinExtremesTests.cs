using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>maxOf</c> and <c>minOf</c> of three and more numbers in the Kotlin frontend (#2694): the values
/// <c>kotlinc</c> gives, the order the arguments are evaluated in, and what is refused. The fixture
/// <c>Extremes.kt</c> holds the behavior against <c>kotlinc</c> over every number type.
/// </summary>
[TestFixture]
public sealed class KotlinExtremesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  // Three and more Ints and Longs, the bounds, literals typed Long by the other arguments, NaN and the
  // zeros of Double in each position.
  [TestCase("fun f(): String = \"\" + maxOf(1, 5, 3) + \",\" + minOf(3, 2, 1, 0, -1) + \",\" + maxOf(Int.MIN_VALUE, Int.MAX_VALUE, 0) + \",\" + minOf(Int.MIN_VALUE, Int.MAX_VALUE, 0, 1)", "5,-1,2147483647,-2147483648")]
  [TestCase("fun f(): String = \"\" + maxOf(1.0, Double.NaN, 2.0).isNaN() + minOf(Double.NaN, 1.0, 2.0).isNaN() + (1.0 / minOf(0.0, -0.0, 1.0) < 0.0) + (1.0 / maxOf(-0.0, 0.0, -1.0) > 0.0)", "truetruetruetrue")]
  [TestCase("fun f(): String = \"\" + minOf(1L, 7L, 3) + \",\" + maxOf(2L, 5, 9, 1, 0)", "1,9")]
  public void Extremes_AreKotlins(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  /// <summary>Every argument is evaluated once, in its order.</summary>
  [Test]
  public void Arguments_AreEvaluatedOnceInOrder()
    => Assert.That(Run("fun f(a: Int): String {\n  val log = mutableListOf<Int>()\n  fun seen(x: Int): Int {\n    log.add(x)\n    return x\n  }\n  return \"\" + maxOf(seen(a), seen(a + 1), seen(a - 1)) + log\n}", 5), Is.EqualTo("6[5, 6, 4]"));

  /// <summary>Three Bytes stay a Byte, computed on 32 bits.</summary>
  [Test]
  public void Bytes_StayBytes()
    => Assert.That(Import("fun f(a: Byte, b: Byte): Byte = maxOf(a, b, 0)").Functions.Single(function => function.Name == "f").ReturnType, Is.EqualTo(IrType.I8));

  // Strings, characters, a spread, a named argument, a lambda.
  [TestCase("fun f() = maxOf(\"a\", \"b\", \"c\")", "PLY1601")]
  [TestCase("fun f() = maxOf('a', 'b', 'c')", "PLY1601")]
  [TestCase("fun f(x: IntArray) = maxOf(1, 2, *x)", "PLY1630")]
  [TestCase("fun f() = maxOf(a = 1, b = 2, c = 3)", "PLY1630")]
  [TestCase("fun f() = minOf(1, 2, 3, 4) + maxOf(1, 2, 3, \"x\")", "PLY1601")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
