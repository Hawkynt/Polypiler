using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A loop of a known number of passes that swaps a parameter's array and a new one each pass (#3904, the <c>Hadamard</c> of
/// asymmetric/hqc.js): written two passes a round without the swap, an odd last pass after the loop, no variable holds both
/// arrays and Rust accepts it. A count the function is given, a new array each pass, or a closure that names a swapped
/// variable keeps the refusal.
/// </summary>
[TestFixture]
public sealed class PingPongLoopsEmitTests {

  private const string Source = """
    /** @param {Int32Array} source @returns {Int32Array} */
    function Hadamard(source) {
      let from = source;
      let to = new Int32Array(8);
      for (let pass = 0; pass < PASSES; ++pass) {
        for (let i = 0; i < 4; ++i) {
          /** @type {int32} */
          const even = from[2 * i];
          /** @type {int32} */
          const odd = from[2 * i + 1];
          to[i] = even + odd;
          to[i + 4] = even - odd;
        }
        const swap = from;
        from = to;
        to = swap;
      }
      return from;
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const expanded = new Int32Array(8);
      let s = 0;
      for (let q = 0; q < 3; ++q) {
        for (let i = 0; i < 8; ++i) expanded[i] = (i * 3 + k + q) & 7;
        const t = Hadamard(expanded);
        t[0] -= 5;
        for (let i = 0; i < 8; ++i) s = (s * 31 + t[i] + expanded[i] * 7) | 0;
      }
      return s;
    }
    """;

  private static string Shaped(string passes) => Source.Replace("PASSES", passes, StringComparison.Ordinal);

  private static string[] Problems(string source)
    => [.. RustCrates.Check(JavaScriptFrontend.Import("hadamard.mjs", source).Module!).Select(problem => problem.Message)];

  [TestCase("7", TestName = "SevenPasses_AreThreeRoundsAndALastPass")]
  [TestCase("1", TestName = "OnePass_IsTheLastPassAlone")]
  public void AnOddNumberOfPasses_LeavesTheNewArrayAsTheResult(string passes) {
    Assert.That(Problems(Shaped(passes)), Is.Empty);
    var text = RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("hadamard.mjs", Shaped(passes)).Module!));
    Assert.That(text, Does.Not.Contain("let swap"));
    Assert.That(text, Does.Match(@"fn hadamard\(source: &mut \[i32\]\) -> Vec<i32>"));
  }

  [Test]
  public void ACountTheFunctionIsGiven_StaysRefused() {
    var source = Shaped("passes").Replace("@param {Int32Array} source @returns", "@param {Int32Array} source @param {int32} passes @returns", StringComparison.Ordinal)
      .Replace("function Hadamard(source)", "function Hadamard(source, passes)", StringComparison.Ordinal)
      .Replace("Hadamard(expanded)", "Hadamard(expanded, 7)", StringComparison.Ordinal);
    Assert.That(Problems(source), Has.Some.Contains("the parameter 'source' and a new array in one variable"));
  }

  [TestCase("const swap = from;", "to = new Int32Array(8); const swap = from;", TestName = "ANewArrayEachPass_StaysRefused")]
  [TestCase("return from;", "const peek = () => from[0]; return peek() === 0 ? from : to;", TestName = "AClosureThatNamesASwappedVariable_StaysRefused")]
  public void ALoopThatMayGiveAVariableAnotherArray_StaysRefused(string from, string to) {
    var source = Shaped("7").Replace(from, to, StringComparison.Ordinal);
    Assert.That(Problems(source), Is.Not.Empty);
  }

}
