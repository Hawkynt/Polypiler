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
/// A lambda whose value is an <c>if</c> or a <c>when</c> with a branch that declares variables and ends in branches that
/// read them (#4787). The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinNestedBranchesTests {

  /// <summary>The snippets, each with the arguments of <c>f</c> and what <c>kotlinc</c>'s code gives for them.</summary>
  private static readonly (string Source, (int Argument, string Expected)[] Calls)[] _snippets = [
    ("fun f(a: Int): String = \"\" + listOf(1, 2, 3).mapNotNull { x ->\n  when (x) {\n    2 -> {\n      val end = x + a\n      when {\n        end < 2 -> null\n        else -> end\n      }\n    }\n    else -> null\n  }\n}", [(-1, "[]"), (1, "[3]")]),
    ("fun f(a: Int): String = a.let { x ->\n  if (x > 0) {\n    val s = \"p$x\"\n    if (x > 1) s else s + \"!\"\n  } else {\n    val t = \"n$x\"\n    when (val u = t.length) {\n      2 -> t + u\n      else -> t\n    }\n  }\n}", [(1, "p1!"), (2, "p2"), (0, "n02"), (-5, "n-5")]),
    ("fun f(a: Int): String = a.let { x ->\n  if (x > 0) {\n    val s = x\n    if (s > 1) throw IllegalStateException(\"s\") else \"v$s\"\n  } else {\n    \"n$x\"\n  }\n}", [(0, "n0"), (1, "v1")])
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

  [TestCase("fun f(a: Int): Int = a.let { x -> if (x > 0) { val s = x; if (s > 1) t else s } else { val t = x; t } }", "PLY1630", "the name 't' is not declared")]
  public void OutsideTheSubset_IsRefused(string source, string code, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.StartsWith(code).And.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
