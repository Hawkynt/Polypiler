using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Optimize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A sort comparator that captures a table written before it is made (#4135, asymmetric/ntru.js, compression/lzwl.js,
/// asymmetric/classic-mceliece.js): the closure is the argument of a call that only calls it, so nothing writes the table while it
/// lives, and the closure owns a copy of it. A table written after the closure is made, in a loop around it, by the closure
/// itself, or by the closure's statement beside it (the array a sort orders), stays refused.
/// </summary>
[TestFixture]
public sealed class SortCaptureEmitTests {

  private const string ByValue = """
    /** @param {int32} n @returns {int32} */
    export function byValue(n) {
      /** @type {int32[]} */
      const order = new Array(4);
      for (let i = 0; i < 4; ++i) order[i] = i;
      const value = new Float64Array(4);
      for (let i = 0; i < 4; ++i) value[i] = (i * n) % 4;
      order.sort(function (a, b) {
        if (value[a] !== value[b]) return value[a] < value[b] ? -1 : 1;
        return a < b ? -1 : (a > b ? 1 : 0);
      });
      AFTER
      return order[0] * 1000 + order[1] * 100 + order[2] * 10 + order[3];
    }
    """;

  private const string Signed = """
    /** @param {int32} n @returns {int32} */
    export function signed(n) {
      /** @type {int32[]} */
      const s = [3, -1, 2, -5];
      s[0] = n;
      s.sort(function (a, b) { return a < b ? -1 : (a > b ? 1 : 0); });
      return s[0] * 1000 + s[1] * 100 + s[2] * 10 + s[3];
    }
    """;

  private const string Keys = """
    class H {
      constructor() { /** @type {float64[]} */ this.xs = []; }
      /** @param {float64} v */
      add(v) { this.xs.push(v); }
    }
    /** @param {int32} n @returns {int32} */
    export function keys(n) {
      const h = new H(); h.add(n); h.add(1);
      const k = new Float64Array(4);
      for (let i = 0; i < 4; ++i) k[i] = (i * n) % 5;
      k.sort();
      return k[0] * 1000 + k[1] * 100 + k[2] * 10 + k[3] + h.xs.length;
    }
    """;

  private const string NullableKeys = """
    class H {
      constructor() { /** @type {float64[]} */ this.xs = []; }
      /** @param {float64} v */
      add(v) { this.xs.push(v); }
      clear() { this.xs = null; }
    }
    /** @param {int32} n @returns {int32} */
    export function keys(n) {
      const h = new H(); h.add(n); h.add(1);
      const k = new Float64Array(4);
      for (let i = 0; i < 4; ++i) k[i] = (i * n) % 5;
      k.sort();
      const m = h.xs.length;
      if (n > 100) h.clear();
      return k[0] * 1000 + k[1] * 100 + k[2] * 10 + k[3] + m;
    }
    """;

  private static string[] Problems(string source)
    => [.. RustCrates.Check(JavaScriptFrontend.Import("sort.mjs", source).Module!).Select(problem => problem.Message)];

  [Test]
  public void AComparatorReadingAnArrayWrittenBefore_IsTaken() => Assert.That(Problems(ByValue.Replace("AFTER", "", System.StringComparison.Ordinal)), Is.Empty);

  [Test]
  public void TheStableSortOfAList_IsTaken() => Assert.That(Problems(Signed), Is.Empty);

  /// <summary>The copy a sort helper makes is a shared list where a field holds a list of its type (compression/lzwl.js): the closure holds its Rc.</summary>
  [Test]
  public void TheCopyOfASortThatIsASharedList_IsTaken() => Assert.That(Problems(Keys), Is.Empty);

  /// <summary>A shared list of a type that may be null (asymmetric/classic-mceliece.js): the closure holds a clone of its Option.</summary>
  [Test]
  public void TheCopyOfASortThatIsASharedListThatMayBeNull_IsItsOptionCloned() {
    var text = RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("sort.mjs", NullableKeys).Module!));
    Assert.That(text, Does.Contain("let copy = copy.clone();"), text);
    Assert.That(text, Does.Not.Contain("Rc::clone(&copy)"), text);
  }

  [TestCase("value[0] = 9;", TestName = "AnArrayWrittenAfterTheSort_IsRefused")]
  public void ATableWrittenWhileTheClosureMayLive(string after)
    => Assert.That(Problems(ByValue.Replace("AFTER", after, System.StringComparison.Ordinal)), Has.Some.Contain("a closure that captures an array that is written"));

  private const string Applied = """
    using System;
    public static class S {
      static int Apply(Func<int, int> f, int v) => f(v);
      public static int F(int n) { var w = new int[4]; for (var i = 0; i < 4; ++i) w[i] = i * n; return Apply(CLOSURE, 2) + w[0]; }
    }
    """;

  /// <summary>
  /// A closure that writes the array it captures, kept a closure where nothing optimizes it away: refused, as its copy would part
  /// from the array (the JavaScript frontend refuses a sort comparator with effects before that).
  /// </summary>
  [TestCase("x => { w[0] = x; return w[x]; }", true, TestName = "AClosureThatWritesTheTable_IsRefused")]
  [TestCase("x => w[x] + 1", false, TestName = "AClosureThatOnlyReadsATableWrittenBefore_IsTaken")]
  public void AClosureOfAFunctionThatOnlyCallsIt(string closure, bool refused) {
    var module = PrototypeFixture.Import("Applied.cs", Applied.Replace("CLOSURE", closure, System.StringComparison.Ordinal));
    var problems = RustEmitter.Check(RustCrates.Legalized(module, level: OptimizationLevel.None), RustProfile.Default).Select(problem => problem.Message);
    Assert.That(problems, refused ? Has.Some.Contain("a closure that captures an array that is written") : Has.None.Contain("a closure that captures"));
  }

  /// <summary>The table the comparator reads is the array the sort orders: the sort writes it while the closure lives.</summary>
  [Test]
  public void ASortOfTheTableTheComparatorReads_IsRefused()
    => Assert.That(Problems(ByValue.Replace("AFTER", "", System.StringComparison.Ordinal).Replace("order.sort(function (a, b) {", "value.sort(function (a, b) {", System.StringComparison.Ordinal)),
      Has.Some.Contain("a closure that captures"));

  [Test]
  public void ASortInALoopThatWritesTheTable_IsRefused()
    // A Windows checkout carries CRLF in raw strings: the anchors are matched with LF.
    => Assert.That(Problems(ByValue.ReplaceLineEndings("\n").Replace("AFTER", "", System.StringComparison.Ordinal)
        .Replace("  order.sort(function (a, b) {", "  for (let r = 0; r < 2; ++r) {\n  value[r] = r;\n  order.sort(function (a, b) {", System.StringComparison.Ordinal)
        .Replace("  });\n", "  });\n  }\n", System.StringComparison.Ordinal)),
      Has.Some.Contain("a closure that captures an array that is written"));

}
