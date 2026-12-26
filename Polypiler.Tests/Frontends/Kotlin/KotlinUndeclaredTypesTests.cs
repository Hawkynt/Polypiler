using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// A type the program names but never declares - one from a file the translation does not have - is refused as
/// outside the subset (PLY1640) wherever it stands, never an internal error (#3516).
/// </summary>
[TestFixture]
public sealed class KotlinUndeclaredTypesTests {

  [TestCase("data class A(val q: Quality)\nfun f(a: A, b: A): Boolean = a == b\n")]
  [TestCase("data class A(val q: Quality)\ndata class L(val v: List<A>)\nfun f(l: L): String = \"$l\"\n")]
  [TestCase("data class A(val q: Quality)\ndata class L(val v: List<A>)\nfun f(a: L, b: L): Boolean = a == b\n")]
  [TestCase("data class A(val q: Quality)\nfun f(m: Map<A, Int>): Int = m.size\n")]
  [TestCase("data class A(val q: Quality, val n: Int)\nfun f(a: A): Int {\n  val (q, n) = a\n  return n\n}\n")]
  [TestCase("data class A(val q: Quality)\nfun f(a: A): A = a.copy()\n")]
  [TestCase("data class A(val n: Int, val q: Quality)\nfun f(a: A): Int = a.n\n")]
  [TestCase("class A(val q: Quality)\nclass B(val a: List<A>)\n")]
  [TestCase("data class A(val q: List<Quality>)\ndata class L(val v: Set<A>)\n")]
  [TestCase("data class A(val q: Quality?)\ndata class L(val v: List<A>)\n")]
  [TestCase("data class A(val n: Int) {\n  val q: Quality = Quality.NONE\n}\ndata class L(val v: List<A>)\n")]
  [TestCase("data class A(val q: Quality)\ndata class L(val v: Pair<A, Int>)\nfun f(l: L): String = l.toString()\n")]
  [TestCase("data class FileEntry(val quality: Quality)\ndata class Listing(val videos: List<FileEntry>)\n")]
  public void AnUndeclaredType_IsRefusedByName(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    var text = string.Join(Environment.NewLine, result.Diagnostics);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.None.EqualTo("PLY0001"), text);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain("PLY1640"), text);
      Assert.That(text, Does.Contain("'Quality'"));
    });
  }

}
