using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// A call by a simple name behind a nearer function of the name that does not take its arguments (#4806): the function of the
/// nearest scope that does. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinOuterFunctionTests {

  /// <summary>The snippets, each with the arguments of <c>f</c> and what <c>kotlinc</c>'s code gives for them.</summary>
  private static readonly (string Source, (int Argument, string Expected)[] Calls)[] _snippets = [
    ("object P41 {\n  private fun u(b: IntArray, at: Int): Int = b[at] * 2\n  class B(val d: IntArray) { fun u(at: Int): Int = u(d, at) + 1 }\n}\nfun f(a: Int): String = \"${P41.B(intArrayOf(5, 6, 7)).u(a)}\"", [(0, "11"), (2, "15")]),
    ("fun g42(x: Int, y: Int): String = \"top $x $y\"\nclass C42 { fun g42(x: Int): String = \"own $x\"\n  fun both(a: Int): String = g42(a) + g42(a, a) }\nfun f(a: Int): String = C42().both(a)", [(1, "own 1top 1 1")]),
    ("fun g43(x: String): String = \"top $x\"\nclass C43 { fun g43(x: Int): String = \"own $x\"\n  fun both(a: Int): String = g43(a) + g43(\"s$a\") }\nfun f(a: Int): String = C43().both(a)", [(1, "own 1top s1")]),
    ("fun g44(x: Int): String = \"top $x\"\nclass C44 { fun g44(x: Int): String = \"own $x\"\n  fun both(a: Int): String = g44(a) + g44(x = a) }\nfun f(a: Int): String = C44().both(a)", [(1, "own 1own 1")]),
    ("class O45(val k: Int) {\n  fun g(x: Int, y: Int): Int = x * y * k\n  inner class I { fun g(x: Int): Int = g(x, x) + k }\n  fun run1(a: Int): Int = I().g(a)\n}\nfun f(a: Int): String = \"${O45(3).run1(a)}\"", [(2, "15"), (5, "78")]),
    ("open class S46 { fun g46(x: Int, y: Int): String = \"super $x $y\" }\nfun g46(s: String, x: Int): String = \"top $s$x\"\nclass C46 : S46() {\n  fun g46(x: Int): String = \"own $x\"\n  fun all(a: Int): String = g46(a) + g46(a, 2) + g46(\"q\", a)\n}\nfun f(a: Int): String = C46().all(a)", [(1, "own 1super 1 2top q1")]),
    ("class C47 {\n  fun g47(x: Int): String = \"own $x\"\n  fun all(a: Int): String = g47(a) + g47(a, 1) + g47 { a * 2 }\n  companion object {\n    fun g47(x: Int, y: Int): String = \"comp $x $y\"\n  }\n}\nfun g47(h: () -> Int): String = \"top ${h()}\"\nfun f(a: Int): String = C47().all(a)", [(4, "own 4comp 4 1top 8")]),
    ("fun g48(x: Int, y: Int = 5): String = \"top $x $y\"\nclass C48 {\n  fun g48(): String = \"own\"\n  fun all(a: Int): String = g48() + g48(a) + g48(y = a, x = 1)\n}\nfun f(a: Int): String = C48().all(a)", [(4, "owntop 4 5top 1 4")])
  ];

  private static IEnumerable<TestCaseData> Calls()
    => _snippets.SelectMany((snippet, index) => snippet.Calls.Select(call => new TestCaseData(snippet.Source, call.Argument, call.Expected).SetArgDisplayNames($"{index}", $"{call.Argument}")));

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  [TestCaseSource(nameof(Calls))]
  public void TheValue_IsKotlincs(string source, int argument, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [argument])), Is.EqualTo(expected));

  /// <summary>Every snippet in one module, its <c>f</c> numbered, as compiled C#.</summary>
  [Test]
  public void InCSharp_TheValuesAreKotlincs() {
    var source = string.Join("\n", _snippets.Select((snippet, index) => snippet.Source.Replace("fun f(", $"fun f{index}(", StringComparison.Ordinal)));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content, false);
    Assert.Multiple(() => {
      foreach (var (snippet, index) in _snippets.Select((snippet, index) => (snippet, index)))
        foreach (var (argument, expected) in snippet.Calls)
          Assert.That(compiled.Method($"f{index}").Invoke(null, [argument]), Is.EqualTo(expected), $"{snippet.Source} of {argument}");
    });
  }

  [TestCase("fun g(x: String): Int = x.length\nclass C {\n  fun g(x: Int): Int = x\n  fun h(): Int = g(1, 2)\n}\nfun f(a: Int): Int = C().h()", "PLY1630", "no function 'g' takes these 2 arguments")]
  [TestCase("fun g(x: String): Int = x.length\nclass C {\n  fun g(x: Int): Int = x\n  fun h(): Int = g(true)\n}\nfun f(a: Int): Int = C().h()", "PLY1601", "a Boolean where an Int is expected")]
  public void OutsideTheSubset_IsRefused(string source, string code, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.StartsWith(code).And.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
