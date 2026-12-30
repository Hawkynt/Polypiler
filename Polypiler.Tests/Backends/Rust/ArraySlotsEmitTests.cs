using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// Variables that hand an array parameter and new arrays back and forth (#2540), the ping-pong of a merge sort's
/// source and target in the Huffman coders of ACE, RAR and Zling: each is the position of its array, 0 for the
/// parameter and n for the nth new array of a local list, and every read, write, step, length and identity goes
/// to the array the position names. A function with any other use of them stays as it was.
/// </summary>
[TestFixture]
public sealed class ArraySlotsEmitTests {

  private static string Emitted(string source) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("slots.mjs", source).Module!));

  private static string[] Problems(string source) => [.. RustCrates.Check(JavaScriptFrontend.Import("slots.mjs", source).Module!).Select(problem => problem.Message)];

  private const string Refusal = "the parameter 'p' and a new array in one variable";

  /// <summary>A merge pass from one array into the other, swapped after each pass; USE stands for one more statement.</summary>
  private const string PingPong = """
    /** @param {int32[]} p @param {int32} n */
    function sort(p, n) {
      /** @type {int32[]} */
      let src = p;
      /** @type {int32[]} */
      let dst = new Int32Array(n);
      for (let width = 1; width < n; width *= 2) {
        for (let k = 0; k < n; ++k) dst[k] = src[n - 1 - k] + src.length;
        dst[0]++;
        /** @type {int32[]} */
        const swap = src;
        src = dst;
        dst = swap;
      }
      USE
      if (src !== p) {
        for (let k = 0; k < n; ++k) p[k] = src[k];
      }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      /** @type {int32[]} */
      const a = new Int32Array(4);
      a[1] = k;
      sort(a, 4);
      /** @type {int32[]} */
      const b = new Int32Array(2);
      b[0] = k;
      sort(b, 2);
      return a[0] + a[1] + b[0];
    }
    """;

  [Test]
  public void ThePingPongOfAParameterAndANewArray_IsPositionsInAList() {
    var text = Emitted(PingPong.Replace("USE", ""));
    Assert.That(text, Does.Contain("fn sort(p: &mut [i32], n: i32)"), text);
    Assert.That(text, Does.Contain("let mut p_slots: Vec<Vec<i32>> = Vec::new();").And.Contain("let mut src_at: i32 = 0;"), text);
    Assert.That(text, Does.Contain("p_slots.push(").And.Contain("let mut dst_at: i32 = p_slots.len() as i32;"), text);
    Assert.That(text, Does.Contain("if src_at != 0 {").Or.Contain("if !(src_at == 0)"), text);
  }

  [TestCase("let unused = 0;", TestName = "AFunctionWithoutAnyOtherUse_IsRewritten")]
  public void AnotherStatement_KeepsTheRewrite(string use)
    => Assert.That(Problems(PingPong.Replace("USE", use)), Is.Empty);

  [TestCase("const t = src[0]++ + 1; p[0] = t;", TestName = "AStepInsideAnExpression_LeavesTheFunction")]
  [TestCase("p[0] = first(src);", TestName = "AVariableHandedToAFunction_LeavesTheFunction")]
  [TestCase("const g = () => src[0]; p[0] = g();", TestName = "AVariableALambdaCaptures_LeavesTheFunction")]
  public void AnyOtherUse_LeavesTheFunctionAsItWas(string use)
    => Assert.That(Problems(PingPong.Replace("USE", use) + """
      /** @param {int32[]} q @returns {int32} */
      function first(q) { return q[0]; }
      """), Has.Some.Contains(Refusal));

  /// <summary>A variable given the parameter or a new array but never another's array stands as it was: no list.</summary>
  [Test]
  public void AVariableNeverGivenAnothersArray_IsNoPosition() {
    var text = Emitted("""
      /** @param {int32[]} p @param {boolean} c @returns {int32} */
      function pick(p, c) {
        /** @type {int32[]} */
        let a = p;
        if (c) a = new Int32Array(2);
        return a[0];
      }
      /** @param {int32} k @returns {int32} */
      export function run(k) { /** @type {int32[]} */ const a = new Int32Array(2); a[0] = k; return pick(a, k > 0); }
      """);
    Assert.That(text, Does.Not.Contain("_slots"), text);
  }

  /// <summary>A parameter the function assigns is #2535's, not this one's.</summary>
  [Test]
  public void AParameterTheFunctionAssigns_IsNoPosition() {
    var text = Emitted("""
      /** @param {int32[]} p @returns {int32} */
      function pad(p) {
        /** @type {int32[]} */
        let a = p;
        /** @type {int32[]} */
        const b = a;
        if (p.length < 4) { p = new Int32Array(4); a = p; }
        return a[0] + b[0];
      }
      /** @param {int32} k @returns {int32} */
      export function run(k) { /** @type {int32[]} */ const a = new Int32Array(2); a[0] = k; return pad(a); }
      """);
    Assert.That(text, Does.Not.Contain("_slots"), text);
  }

  /// <summary>
  /// The ping-pong between two parameters, <c>stableSortByRankPairs(sa, scratch, ...)</c> of compression/bzip2.js (#3163): the other
  /// parameter's position is -1, and with no new array no list holds any. <c>DST</c> is what <c>dst</c> starts as.
  /// </summary>
  private const string TwoParameters = """
    /** @param {int32[]} p @param {int32[]} q @param {int32} n */
    function sort(p, q, n) {
      /** @type {int32[]} */
      let src = p;
      /** @type {int32[]} */
      let dst = DST;
      for (let width = 1; width < n; width *= 2) {
        for (let k = 0; k < n; ++k) dst[k] = src[n - 1 - k] + src.length;
        /** @type {int32[]} */
        const swap = src;
        src = dst;
        dst = swap;
      }
      if (src !== p) {
        for (let k = 0; k < n; ++k) p[k] = src[k];
      }
      CHANGE
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const a = new Int32Array(4);
      a[1] = k;
      sort(a, new Int32Array(4), k > 9 ? 4 : 3);
      return a[0] + a[1];
    }
    """;

  [Test]
  public void ThePingPongOfTwoParameters_IsTheirPositions() {
    var text = Emitted(TwoParameters.Replace("DST", "q", System.StringComparison.Ordinal).Replace("CHANGE", "", System.StringComparison.Ordinal));
    Assert.That(text, Does.Contain("fn sort(p: &mut [i32], q: &mut [i32], n: i32)"), text);
    Assert.That(text, Does.Contain("let mut src_at: i32 = 0;").And.Contain("let mut dst_at: i32 = -1;"), text);
    Assert.That(text, Does.Not.Contain("p_slots"), text);
  }

  /// <summary>Two parameters and a new array: the positions -1 of the other parameter and 1 of the new one.</summary>
  [Test]
  public void ThePingPongOfTwoParametersAndANewArray_IsPositionsInAList() {
    var text = Emitted(TwoParameters.Replace("DST", "n > 2 ? q : new Int32Array(n)", System.StringComparison.Ordinal).Replace("CHANGE", "", System.StringComparison.Ordinal)
      .Replace("let dst = n > 2 ? q : new Int32Array(n);", "let dst = q;\n  if (n <= 2) dst = new Int32Array(n);", System.StringComparison.Ordinal));
    Assert.That(text, Does.Contain("let mut dst_at: i32 = -1;").And.Contain("p_slots.push("), text);
    Assert.That(Problems(TwoParameters.Replace("DST", "q", System.StringComparison.Ordinal).Replace("CHANGE", "", System.StringComparison.Ordinal)), Is.Empty);
  }

  /// <summary>The other parameter given another array: its variable is no place of its own, and the function stays as it was.</summary>
  [Test]
  public void ThePingPongOfTwoParameters_TheOtherAssigned_LeavesTheFunction()
    => Assert.That(Problems(TwoParameters.Replace("DST", "q", System.StringComparison.Ordinal).Replace("CHANGE", "q = new Int32Array(1); q[0] = 1;", System.StringComparison.Ordinal)),
      Has.Some.Contain("cannot be expressed in Rust"));

  /// <summary>
  /// The ping-pong of two parameters without a copy back: TAIL is what stands after the passes, CALLER what calls it, and
  /// <c>src !== p</c> asks whether the two parameters are one array.
  /// </summary>
  private const string Compared = """
    /** @param {int32[]} p @param {int32[]} q @param {int32} n @returns {int32} */
    function sort(p, q, n) {
      /** @type {int32[]} */
      let src = p;
      /** @type {int32[]} */
      let dst = q;
      for (let k = 0; k < n; ++k) {
        STORE
        /** @type {int32[]} */
        const swap = src;
        src = dst;
        dst = swap;
      }
      return TAIL;
    }
    CALLER
    """;

  private static string ComparedBy(string caller, string tail = "src !== p ? 1 : 0", string store = "dst[k] = src[k] + 1;")
    => Compared.Replace("CALLER", caller, System.StringComparison.Ordinal).Replace("TAIL", tail, System.StringComparison.Ordinal).Replace("STORE", store, System.StringComparison.Ordinal);

  private const string Run = "/** @param {int32} k @returns {int32} */ export function run(k) { const a = new Int32Array(4), b = new Int32Array(4); a[1] = k; ";

  /// <summary>Arrays that are two whatever happens: the identity of the variables is the equality of their positions.</summary>
  [TestCase(Run + "return sort(a, b, 3); }", TestName = "TwoVariablesOfNewArrays_AreCompared")]
  [TestCase(Run + "return sort(a, new Int32Array(4), 3) + b[0]; }", TestName = "AVariableAndANewArray_AreCompared")]
  [TestCase("/** @param {int32[]} a @returns {int32} */ export function run(a) { const b = new Int32Array(4); return sort(a, b, 3); }", TestName = "AParameterAndANewArray_AreCompared")]
  [TestCase("/** @param {int32[]} c @param {int32[]} d @returns {int32} */ function mid(c, d) { return sort(c, d, 3); } " + Run + "return mid(a, b); }", TestName = "ParametersOfTheCallerGivenTwoArrays_AreCompared")]
  [TestCase("/** @param {int32[]} c @param {int32[]} d @param {int32} n @returns {int32} */ function mid(c, d, n) { return n > 0 ? mid(c, d, n - 1) : sort(c, d, 3); } " + Run + "return mid(a, b, 2); }", TestName = "ParametersOfACallerThatCallsItself_AreCompared")]
  public void TwoParametersNoCallGivesOneArray_AreComparedByPosition(string caller) {
    var text = Emitted(ComparedBy(caller));
    Assert.That(text, Does.Contain("let mut dst_at: i32 = -1;"), text);
  }

  /// <summary>
  /// One array as both parameters is one array under two positions: their comparison would give the wrong answer without a word,
  /// so the function is left as it was and the identity refused by name.
  /// </summary>
  [TestCase(Run + "return sort(a, a, 3) + b[0]; }", TestName = "OneArrayTwice_IsRefused")]
  [TestCase(Run + "return sort(a, b, 3) + sort(a, a, 3); }", TestName = "OneArrayTwiceInOneOfTwoCalls_IsRefused")]
  [TestCase("/** @param {int32[]} c @param {int32[]} d @returns {int32} */ function mid(c, d) { return sort(c, d, 3); } " + Run + "return mid(a, a) + b[0]; }", TestName = "OneArrayTwiceThroughTheCaller_IsRefused")]
  [TestCase("class K { constructor() { /** @type {int32[]} */ this.a = new Int32Array(4); } go() { return sort(this.a, this.a, 3); } } /** @returns {int32} */ export function run() { return new K().go(); }", TestName = "OneFieldTwice_IsRefused")]
  [TestCase("/** @param {int32} k @returns {int32} */ export function run(k) { let a = new Int32Array(4), b = new Int32Array(4); a[1] = k; if (k > 1) b = a; return sort(a, b, 3); }", TestName = "AVariableGivenTheOthersArray_IsRefused")]
  [TestCase("/** @param {int32[]} c @param {int32[]} d @param {int32} k @returns {int32} */ function mid(c, d, k) { if (k > 1) d = c; return sort(c, d, 3); } " + Run + "return mid(a, b, k); }", TestName = "AParameterGivenTheOthersArray_IsRefused")]
  [TestCase("/** @param {int32} k @returns {int32} */ export function run(k) { let a = new Int32Array(4), b = new Int32Array(4); const g = () => { b = a; }; if (k > 1) g(); return sort(a, b, 3); }", TestName = "AVariableAClosureAssigns_IsRefused")]
  [TestCase(Run + "return sort(a, k > 1 ? a : b, 3); }", TestName = "AChoiceOfTheArrays_IsRefused")]
  [TestCase(Run + "const g = k > 1 ? sort : sort; return g(a, b, 3) + g(a, a, 3); }", TestName = "AFunctionUsedAsAValue_IsRefused")]
  public void OneArrayAsBothParameters_IsNotComparedByPosition(string caller)
    => Assert.That(Problems(ComparedBy(caller)), Has.Some.Contains("the identity of an array"));

  /// <summary>The parameters themselves compared, beside variables that may hold either.</summary>
  [Test]
  public void TheParametersCompared_OneArrayTwice_IsRefused()
    => Assert.That(Problems(ComparedBy(Run + "return sort(a, a, 3) + b[0]; }", "p === q ? 1 : 0")), Has.Some.Contains("the identity of an array"));

  /// <summary>Nothing written through the variables: a caller outside may pass one slice twice, so nothing is said of their identity.</summary>
  [Test]
  public void ParametersOnlyRead_AreNotComparedByPosition()
    => Assert.That(Problems(ComparedBy(Run + "return sort(a, b, 3); }", "src !== p ? 1 : 0", "n -= src[k];")), Has.Some.Contains("the identity of an array"));

  /// <summary>A method is reached by calls that name no function, an override's among them: its arguments are not known.</summary>
  [Test]
  public void AMethod_IsNotComparedByPosition()
    => Assert.That(Problems("""
      class K {
        constructor() { this.n = 3; }
        /** @param {int32[]} p @param {int32[]} q @returns {int32} */
        sort(p, q) {
          /** @type {int32[]} */
          let src = p;
          /** @type {int32[]} */
          let dst = q;
          for (let k = 0; k < this.n; ++k) { dst[k] = src[k] + 1; /** @type {int32[]} */ const swap = src; src = dst; dst = swap; }
          return src !== p ? 1 : 0;
        }
      }
      /** @returns {int32} */
      export function run() { const a = new Int32Array(4), b = new Int32Array(4); const o = new K(); return o.sort(a, b) + o.sort(a, a); }
      """), Has.Some.Contains("the identity of an array"));

  /// <summary>Without a comparison one array under two positions is read and written as one: the function is rewritten.</summary>
  [Test]
  public void OneArrayAsBothParameters_NothingCompared_IsPositions()
    => Assert.That(Problems(ComparedBy(Run + "return sort(a, a, 3) + b[0]; }", "src[0] + dst[1]")), Is.Empty);

  /// <summary>A variable of the source with the name a position would take keeps its value: the positions take other names.</summary>
  [Test]
  public void AVariableNamedAsAPosition_IsNotThePosition() {
    var text = Emitted(TwoParameters.Replace("let dst = DST;", "let dst = q; let srcAt = 5; let dstAt = 9;", System.StringComparison.Ordinal)
      .Replace("+ src.length;", "+ srcAt; srcAt += dstAt;", System.StringComparison.Ordinal).Replace("CHANGE", "", System.StringComparison.Ordinal));
    Assert.That(text, Does.Contain("let mut src_at2: i32 = 0;").And.Contain("let mut dst_at2: i32 = -1;"), text);
    Assert.That(text, Does.Contain("let mut src_at: "), text);
  }

}
