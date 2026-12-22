using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The properties of the body of an enum class in the Kotlin frontend (#2544): what a snippet
/// computes in the interpreter, and what is refused with the code of its family. The fixture
/// <c>EnumBodies.kt</c> holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinEnumBodiesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private const string Mode = "enum class Mode(val label: String, val weight: Int) {\n  OFF(\"Off\", 0), LOW(\"Low\", 1), MOTION(\"Motion\", 3);\n\n  val moving: Boolean get() = this == MOTION\n  val size = label.length\n  val heavy: Boolean\n    get() {\n      return weight > 1\n    }\n  val code get() = label + weight\n}\n";

  // A getter with an expression and with a block, an initializer of the constructor's properties, an
  // inferred type; read on an entry, a value, in a when, inside another member, on the last entry.
  [TestCase(Mode + "fun f(a: Int): Boolean = Mode.entries[a].moving", 2, "true")]
  [TestCase(Mode + "fun f(a: Int): Boolean = Mode.entries[a].moving", 0, "false")]
  [TestCase(Mode + "fun f(a: Int): Int = Mode.entries[a].size", 2, "6")]
  [TestCase(Mode + "fun f(a: Int): Int = Mode.LOW.size + a", 2, "5")]
  [TestCase(Mode + "fun f(a: Int): Boolean = Mode.entries[a].heavy", 2, "true")]
  [TestCase(Mode + "fun f(a: Int): String = Mode.entries[a].code", 1, "Low1")]
  [TestCase(Mode + "fun f(a: Int): Int {\n  val m = Mode.entries[a]\n  return when {\n    m.moving -> 1\n    m.heavy -> 2\n    else -> 3\n  }\n}", 0, "3")]
  [TestCase("enum class E(val w: Int) {\n  A(1), B(2);\n\n  val double: Int get() = w * 2\n  fun quadruple(): Int = double * 2\n}\nfun f(a: Int): Int = E.entries[a].quadruple()", 1, "8")]
  [TestCase("enum class E {\n  A, B;\n\n  val first: Boolean get() = ordinal == 0\n}\nfun f(a: Int): Boolean = E.entries[a].first", 0, "true")]
  [TestCase("enum class E {\n  ONLY;\n\n  val text: String get() = name + \"!\"\n}\nfun f(a: Int): String = E.ONLY.text", 0, "ONLY!")]
  public void EnumBodyProperties_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // An entry's argument computed from constants: a concatenation, a division of floats, an integer
  // division and remainder by a constant, a negation, a conversion, null and a value of an optional.
  [TestCase("enum class E(val label: String, val text: String) {\n  A(\"a\", \"one \" +\n    \"two\"),\n  B(\"b\", \"three\")\n}\nfun f(a: Int): String = E.entries[a].text", 0, "one two")]
  [TestCase("enum class E(val ratio: Float?) {\n  AUTO(null), WIDE(16f / 9f)\n}\nfun f(a: Int): Boolean = E.entries[a].ratio == null", 0, "true")]
  [TestCase("enum class E(val ratio: Float?) {\n  AUTO(null), WIDE(16f / 9f)\n}\nfun f(a: Int): Int = ((E.entries[a].ratio ?: 0f) * 9f).toInt()", 1, "16")]
  [TestCase("enum class E(val k: Int) {\n  A(7 / 2), B(7 % 2), C(-(3 + 4)), D(3.9.toInt())\n}\nfun f(a: Int): Int = E.entries[a].k", 0, "3")]
  [TestCase("enum class E(val k: Int) {\n  A(7 / 2), B(7 % 2), C(-(3 + 4)), D(3.9.toInt())\n}\nfun f(a: Int): Int = E.entries[a].k", 1, "1")]
  [TestCase("enum class E(val k: Int) {\n  A(7 / 2), B(7 % 2), C(-(3 + 4)), D(3.9.toInt())\n}\nfun f(a: Int): Int = E.entries[a].k", 2, "-7")]
  [TestCase("enum class E(val k: Int) {\n  A(7 / 2), B(7 % 2), C(-(3 + 4)), D(3.9.toInt())\n}\nfun f(a: Int): Int = E.entries[a].k", 3, "3")]
  public void ConstantArguments_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("enum class E {\n  A;\n\n  var n = 0\n}", "PLY1640")]
  [TestCase("enum class E {\n  A;\n\n  val n: Int\n}", "PLY1630")]
  [TestCase("fun g(): Int = 1\nenum class E {\n  A;\n\n  val n = g()\n}", "PLY1640")]
  [TestCase("enum class E {\n  A;\n\n  val n = { 1 }\n}", "PLY1640")]
  [TestCase("enum class E {\n  A;\n\n  val n: Int = 1\n    get() = 2\n}", "PLY1640")]
  [TestCase("enum class E {\n  A;\n\n  val Int.n: Int get() = 1\n}", "PLY1640")]
  [TestCase("enum class E(val k: Int) {\n  A(1 / 0)\n}", "PLY1630")]
  [TestCase("fun g(a: Int): Int = a\nenum class E(val k: Int) {\n  A(4 / g(2))\n}", "PLY1630")]
  [TestCase("enum class E(val k: Int) {\n  A(\"ab\".length)\n}", "PLY1630")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
