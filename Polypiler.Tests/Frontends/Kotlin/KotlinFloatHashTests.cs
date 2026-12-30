using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>hashCode()</c> of a <c>Float</c> and a <c>Double</c>, and <c>contentHashCode()</c> of a <c>FloatArray</c> and a
/// <c>DoubleArray</c>, as the JVM computes them (#3514): the canonical bits, a <c>Double</c>'s folded, and
/// <c>Arrays.hashCode</c> over them. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinFloatHashTests {

  private const string Hashes = "class W(val rows: DoubleArray, val p: Float) { override fun hashCode(): Int = rows.contentHashCode() * 31 + p.hashCode() }\nfun f(): String {\n  val none: DoubleArray? = null\n  val some: DoubleArray? = doubleArrayOf(2.0)\n  return \"${1.5f.hashCode()} ${(-0.0f).hashCode()} ${0.0f.hashCode()} ${Float.NaN.hashCode()} ${Float.fromBits(0x7fc00001).hashCode()} \" +\n    \"${1.5.hashCode()} ${(-0.0).hashCode()} ${Double.NaN.hashCode()} \" +\n    \"${doubleArrayOf(1.0, -0.0).contentHashCode()} ${doubleArrayOf().contentHashCode()} ${doubleArrayOf(Double.NaN).contentHashCode()} ${none.contentHashCode()} ${some.contentHashCode()} \" +\n    \"${floatArrayOf(0.5f).contentHashCode()} ${floatArrayOf(1.5f, Float.NaN).contentHashCode()} ${W(doubleArrayOf(1.0), 2f).hashCode()}\"\n}\n";

  private const string Expected = "1069547520 -2147483648 0 2143289344 2143289344 1073217536 -2147483648 2146959360 1041236929 1 2146959391 0 1073741855 1056964639 939525057 -32504895";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  // Float and Double, -0.0 and NaN, a NaN with a payload; both arrays, empty, null and not; inside an overridden hashCode.
  [Test]
  public void TheHashes_AreTheJvms()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Hashes), new PrototypeCall("f", [])), Is.EqualTo(Expected));

  [Test]
  public void ContentDeepHashCode_IsRefused()
    => Assert.That(KotlinFrontend.Import("Snippet.kt", "fun f(): Int = arrayOf(doubleArrayOf(1.0)).contentDeepHashCode()").Module, Is.Null);

  [Test]
  public void InCSharp_TheHashesAreTheJvms() {
    var text = LegalizedCSharp.Emit(Import(Hashes), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(Expected));
  }

  // Any?.hashCode() is 0 for null, of a parameter, a field and a call, which is made once; a smart cast, ?. and !! keep the value's hash.
  [TestCase("fun h(a: Float?): Int = a.hashCode()\nfun f(): String = \"${h(null)} ${h(1.5f)} ${h(-0.0f)} ${h(Float.NaN)}\"", "0 1069547520 -2147483648 2143289344")]
  [TestCase("fun h(a: Double?): Int = a.hashCode()\nfun f(): String = \"${h(null)} ${h(1.5)} ${h(-0.0)} ${h(Double.NaN)}\"", "0 1073217536 -2147483648 2146959360")]
  [TestCase("fun h(a: String?): Int = a.hashCode()\nfun f(): String = \"${h(null)} ${h(\"\")} ${h(\"a\")}\"", "0 0 97")]
  [TestCase("class N(val a: Float?, val b: Double?) { override fun hashCode(): Int = 31 * a.hashCode() + b.hashCode() }\nfun f(): String = \"${N(null, null).hashCode()} ${N(1f, 2.0).hashCode()}\"", "0 -260046848")]
  [TestCase("var n = 0\nfun g(): Double? { n++\n  return if (n > 1) 1.5 else null }\nfun f(): String = \"${g().hashCode()} $n ${g().hashCode()} $n\"", "0 1 1073217536 2")]
  [TestCase("fun h(a: Double?): Int { if (a != null) return a.hashCode()\n  return 9 }\nfun k(a: Float?): Int = a?.hashCode() ?: 7\nfun m(a: Double?): Int = a!!.hashCode()\nfun f(): String = \"${h(null)} ${h(2.5)} ${k(null)} ${k(1.5f)} ${m(2.5)}\"", "9 1074003968 7 1069547520 1074003968")]
  public void OfANullableValue_TheHashIsZeroForNull(string source, string expected)
    => AssertOutcome(source, expected);

  // What stands before the call is read before the receiver writes it.
  [TestCase("var n = 1\nfun g(): Float { n *= 2\n  return n.toFloat() }\nfun f(): String = \"${n + g().hashCode() * 3 + n}\"", "-1073741821")]
  [TestCase("var n = 4\nfun b(): DoubleArray? { n *= 3\n  return doubleArrayOf(n.toDouble()) }\nfun f(): String = \"${n + b().contentHashCode() + n}\"", "1076363311")]
  [TestCase("var n = 4\nfun b(): Double? { n *= 3\n  return n.toDouble() }\nfun f(): String = \"${n + b().hashCode() + n}\"", "1076363280")]
  public void OperandsBeforeTheHash_AreReadFirst(string source, string expected)
    => AssertOutcome(source, expected);

  // A function the file declares for the arrays is called, not the library's.
  [TestCase("fun DoubleArray.contentHashCode(): Int = 42\nfun f(): String = \"${doubleArrayOf(1.0).contentHashCode()} ${floatArrayOf(1f).contentHashCode()}\"", "42 1065353247")]
  [TestCase("fun DoubleArray?.contentHashCode(): Int = 43\nfun f(): String { val d: DoubleArray? = null\n  return \"${d.contentHashCode()} ${doubleArrayOf(1.0).contentHashCode()}\" }", "43 43")]
  public void AnExtensionOfTheFile_IsCalled(string source, string expected)
    => AssertOutcome(source, expected);

  [TestCase("fun f(): Int = 1.5.hashCode(1)")]
  [TestCase("fun f(): Int = doubleArrayOf(1.0).contentHashCode(1)")]
  public void AHashWithAnArgument_IsRefused(string source)
    => Assert.That(KotlinFrontend.Import("Snippet.kt", source).Module, Is.Null);

  private static void AssertOutcome(string source, string expected) {
    var module = Import(source);
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [])), Is.EqualTo(expected));
    Assert.That(GeneratedCSharp.Compile(LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content, false).Method("f").Invoke(null, []), Is.EqualTo(expected));
  }
}
