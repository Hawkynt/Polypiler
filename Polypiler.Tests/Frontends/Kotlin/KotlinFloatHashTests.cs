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
}
