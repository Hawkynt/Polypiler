using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust.Syntax;
using Polypiler.Core.Optimize;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// An operand that ends in a cast stands in parentheses left of <c>&lt;</c>, <c>&lt;&lt;</c> and <c>&lt;=</c>
/// (#2419): rustc reads <c>i as f64 + n as f64 &lt; m</c> as generic arguments of <c>f64</c>, and so did the
/// reader of the KAT harness, which crashed on it.
/// </summary>
[TestFixture]
public sealed class CastComparisonEmitTests {

  private static string Emitted(string methods) => RustCrates.ModuleText(RustCrates.Emit(RustCrates.Import(methods), level: OptimizationLevel.None));

  /// <summary>Happy path, boundaries and equivalence classes: a sum and a lone cast left of the operator, a negation whose cast is parenthesized already; a cast on the right needs none.</summary>
  [TestCase("public static bool F(int a, int b, double c) => (double)a + (double)b < c;", "(a as f64 + b as f64) < c")]
  [TestCase("public static bool F(int a, int b, double c) => -(double)a <= c;", "-(a as f64) <= c")]
  [TestCase("public static bool F(int a, int b, double c) => (double)a < c;", "(a as f64) < c")]
  [TestCase("public static bool F(int a, int b, double c) => c < (double)a + (double)b;", "c < a as f64 + b as f64")]
  public void OperandEndingInACast_IsParenthesizedBeforeLess(string method, string expected) {
    var text = Emitted(method);
    Assert.That(text, Does.Contain(expected));
    Assert.That(() => RustSyntaxReader.Read(text), Throws.Nothing);
  }

}
