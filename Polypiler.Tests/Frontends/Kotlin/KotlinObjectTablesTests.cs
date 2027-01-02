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
/// The arrays of constants of an object named as its file, whose properties are the module's (#4810): one that is written or
/// used as a value is an array of its own, one only read by its indices a constant table.
/// </summary>
[TestFixture]
public sealed class KotlinObjectTablesTests {

  /// <summary>The snippets, each with what <c>f(1)</c> gives under <c>kotlinc</c> 2.4.21 on JDK 27.</summary>
  private static readonly TestCaseData[] _snippets = [
    new TestCaseData("object Snippet {\n  private val MAGIC = byteArrayOf(0x1A, 0x45, 0xDF.toByte())\n  fun f(a: Int): String = \"${byteArrayOf(0x1A, 0x45, 0xDF.toByte(), a.toByte()).copyOf(3).contentEquals(MAGIC)} ${MAGIC.sum()} ${Snippet.MAGIC.contentEquals(byteArrayOf(a.toByte()))}\"\n}", "true 62 false").SetArgDisplayNames("of an object named as its file, as a value"),
    new TestCaseData("object Snippet {\n  private val T = intArrayOf(1, 2, 3)\n  private val U = intArrayOf(4, 5)\n  private val V = intArrayOf(6, 7)\n  fun f(a: Int): String { T[0] = a + 8; Snippet.U[1] += 2; V[0]++; ++V[1]; return \"${T[0] + T[1]} ${U[0] + U[1]} ${V[0]} ${V[1]} ${T.size}\" }\n}", "11 11 7 8 3").SetArgDisplayNames("written"),
    new TestCaseData("object Snippet {\n  private val T = intArrayOf(1, 2, 3)\n  fun f(a: Int): String { var s = 0; for (x in T) s += x; return \"${T[a]} ${Snippet.T.size} $s ${T.indices.last}\" }\n}", "2 3 6 2").SetArgDisplayNames("read by index alone"),
    new TestCaseData("open class B(val t: IntArray)\nclass C : B(Snippet.T)\nclass D(val t: IntArray = Snippet.U)\nobject Snippet {\n  val T = intArrayOf(1, 2, 3)\n  val U = intArrayOf(4, 5)\n  val V = intArrayOf(6, 7)\n  fun f(a: Int): String = \"${C().t[a]} ${D().t[a]} ${Snippet.V[a]}\"\n}", "2 5 7").SetArgDisplayNames("handed to classes")
  ];

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  [TestCaseSource(nameof(_snippets))]
  public void TheValue_IsKotlincs(string source, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [1])), Is.EqualTo(expected));

  [TestCaseSource(nameof(_snippets))]
  public void InCSharp_TheValueIsKotlincs(string source, string expected)
    => Assert.That(GeneratedCSharp.Compile(LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content, false).Method("f").Invoke(null, [1]), Is.EqualTo(expected));

  [Test]
  public void ATableOnlyReadByItsIndices_IsAConstant()
    => Assert.That(Import("object Snippet {\n  private val T = intArrayOf(1, 2, 3)\n  fun f(a: Int): Int = T[a] + T.size\n}").Constants.Select(constant => constant.Name), Does.Contain("T"));

}
