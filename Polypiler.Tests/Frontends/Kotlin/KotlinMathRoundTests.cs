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
/// <c>java.lang.Math.round</c> (#4453): a <c>Long</c> of a <c>Double</c> and an <c>Int</c> of a <c>Float</c>, halves towards positive
/// infinity, NaN 0, saturated. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinMathRoundTests {

  /// <summary>The snippets, each with the arguments of <c>f</c> and what <c>kotlinc</c>'s code gives for them.</summary>
  private static readonly (string Source, (int Argument, string Expected)[] Calls)[] _snippets = [
    ("fun f(a: Int): String = \"${Math.round(a / 2.0)} ${kotlin.math.round(a / 2.0)}\"", [(-5, "-2 -2.0"), (-3, "-1 -2.0"), (-1, "0 -0.0"), (0, "0 0.0"), (1, "1 0.0"), (3, "2 2.0"), (5, "3 2.0")]),
    ("fun f(a: Int): String = \"${Math.round(a / 2.0f)} ${java.lang.Math.round(a * 1e30)} ${Math.round(a * 1e30f)}\"", [(-3, "-1 -9223372036854775808 -2147483648"), (-1, "0 -9223372036854775808 -2147483648"), (0, "0 0 0"), (1, "1 9223372036854775807 2147483647"), (5, "3 9223372036854775807 2147483647")]),
    ("fun f(a: Int): String = \"${Math.round(0.49999999999999994 * a)} ${Math.round(4503599627370497.0 * a)} ${Math.round(0.49999997f * a)}\"", [(1, "0 4503599627370497 0"), (-1, "0 -4503599627370497 0")]),
    ("fun f(a: Int): String { val z = a * 0.0; return \"${Math.round(z / z)} ${Math.round(1.0 / z)} ${Math.round(-1.0 / z)} ${Math.round((z / z).toFloat())} ${Math.round((1.0 / z).toFloat())}\" }", [(1, "0 9223372036854775807 -9223372036854775808 0 2147483647")]),
    ("fun ms40(s: Double): Long = Math.round(s * 1000)\nfun f(a: Int): String { val at: Int = Math.round(a * 1.5f); return \"${ms40(a * 1.0005) + 1} ${at + 1}\" }", [(1, "1002 3"), (3, "3003 6"), (-1, "-999 0")])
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

  [TestCase("fun f(a: Int): String = \"${Math.round(a)}\"", "PLY1601", "round of an Int")]
  public void OutsideTheSubset_IsRefused(string source, string code, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.StartsWith(code).And.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
