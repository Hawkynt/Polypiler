using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// Closures only their own function calls, lifted into functions of the module (#2550), in the shapes of
/// darkcrypt-mir, darkcrypt-sosemanuk and space-time-block-code: a closure a variable holds that reads an array, one
/// that writes an array and counts a number on, and one called where it is made.
/// </summary>
[TestFixture]
public sealed class LambdaLiftingEmitTests {

  private const string Shapes = """
    class Coder {
      constructor() {
        /** @type {int32[]} */
        this.table = [3, 1, 4, 1, 5, 9, 2, 6];
      }
      /** @param {int32} i @returns {int32} */
      look(i) { return this.table[i & 7]; }
      /** @param {int32[]} key @returns {int32} */
      mix(key) {
        const s = (i) => this.look(key[i]);
        let r = 0;
        for (let i = 0; i < key.length; i++) r = r * 3 + s(i);
        return r;
      }
    }
    /** @param {int32[]} w @returns {int32[]} */
    function schedule(w) {
      /** @type {int32[]} */
      const sk = new Array(8).fill(0);
      let si = 0;
      const put = (a, b) => { sk[si++] = w[a] ^ b; sk[si++] = w[b] + a; };
      put(0, 1);
      put(2, 3);
      put(1, 0);
      put(3, 2);
      return sk;
    }
    /** @param {int32[]} values @returns {int32} */
    function total(values) {
      /** @type {int32[]} */
      const list = [];
      for (let i = 0; i < values.length; i++) list.push(values[i] * 2);
      const doubled = values.length > 2 ? (() => { let t = 0; for (let i = 0; i < list.length; i++) t += list[i]; return t; })() : list.length;
      const add = (x) => x + doubled;
      return add(1) + add(2);
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const key = [k, (k + 1) | 0, (k + 2) | 0, (k + 3) | 0];
      const c = new Coder();
      const sk = schedule(key);
      let r = c.mix(key);
      for (let i = 0; i < sk.length; i++) r = r * 7 + sk[i];
      return r + total(key);
    }
    """;

  private static string Emitted(string source) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("lifted.mjs", source).Module!));

  private static string[] Problems(string source) => [.. RustCrates.Check(JavaScriptFrontend.Import("lifted.mjs", source).Module!).Select(problem => problem.Message)];

  [Test]
  public void TheShapes_Build()
    => Assert.That(Problems(Shapes), Is.Empty);

  [Test]
  public void AClosureAVariableHolds_IsAFunctionGivenItsCaptures() {
    var text = Emitted(Shapes);
    Assert.That(text, Does.Contain("fn coder_mix_lambda0(i: i32, this: &Coder, key: &[i32]) -> i32 {"));
    Assert.That(text, Does.Contain("coder_mix_lambda0(i, self, key)"));
  }

  [Test]
  public void ANumberTheClosureCountsOn_IsAnArrayOfOneElement() {
    var text = Emitted(Shapes);
    Assert.That(text, Does.Contain("let mut si_box: Vec<f64> = vec![0.0];"));
    Assert.That(text, Does.Contain("schedule_lambda0(0, 1, &mut sk, &mut si_box, w);"));
  }

  [Test]
  public void AClosureCalledWhereItIsMade_IsAFunction()
    => Assert.That(Emitted(Shapes), Does.Contain("total_lambda(&list)"));

  [Test]
  public void AClosureOfNumbersOnly_StaysAClosure()
    => Assert.That(Emitted("""
      /** @param {int32} k @returns {int32} */
      export function run(k) { let n = k; const add = (x) => { n += x; return n; }; return add(1) + add(2); }
      """), Does.Not.Contain("run_lambda"));

  [TestCase("const f = (i) => key[i]; return [1, 2].map(f)[0] + f(0);")]
  [TestCase("let f = (i) => key[i]; f = (i) => key[i] + 1; return f(0);")]
  public void AClosureThatIsLentOrGivenAnother_StaysAClosure(string body) {
    var source = $$"""
      /** @param {int32} k @returns {int32} */
      export function run(k) {
        /** @type {int32[]} */
        const key = [k, k + 1];
        {{body}}
      }
      """;
    var problems = Problems(source);
    Assert.That(problems.Length > 0 ? string.Join("\n", problems) : Emitted(source), Does.Not.Contain("run_lambda"));
  }

  /// <summary>
  /// The shape of darkcrypt-khufu512: function declarations, one calling the other, over a buffer they write and a count they
  /// change, the second reading a list of rows through a function that names a row, while a row of that list is written.
  /// </summary>
  private const string Declared = """
    /** @param {int32[][]} o @param {int32} b @returns {int32} */
    function mix(o, b) { const row = o[b & 1]; return row[b]; }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      /** @type {int32[]} */
      const buf = [k, k + 3, k + 5, k + 7];
      /** @type {int32[][]} */
      const rows = [[1, 2, 3, 4], [5, 6, 7, 8]];
      let counter = 0;
      function regen() {
        for (let b = 0; b < 4; b++) buf[b] = (buf[b] + mix(rows, b) + 1) & 255;
        counter = 4;
      }
      function next(lo) {
        if (counter === 0) regen();
        counter--;
        return (buf[counter] % (4 - lo)) + lo;
      }
      let r = 0;
      for (let s = 1; s >= 0; s--) {
        const table = rows[s];
        for (let i = 0; i < 4; i++) {
          const j = next(i);
          const t = table[i];
          table[i] = (table[j] + i) & 1023;
          table[j] = t;
          r = (r * 7 + t + buf[i]) | 0;
        }
      }
      return (r + rows[0][1] * 3 + rows[1][2]) | 0;
    }
    """;

  [Test]
  public void FunctionDeclarationsThatCallEachOther_Build()
    => Assert.That(Problems(Declared), Is.Empty);

  [Test]
  public void AFunctionDeclaration_IsAFunctionGivenItsCaptures_AndWhatTheOneItCallsCaptures() {
    var text = Emitted(Declared);
    Assert.That(text, Does.Not.Contain("let next").And.Not.Contain("let regen"), "no closure is left");
    Assert.That(System.Text.RegularExpressions.Regex.Matches(text, @"fn run_lambda\d\(").Count, Is.EqualTo(2));
  }

  [TestCase("function f(i) { return key[i]; } return f(0) + f(1);", true)]
  [TestCase("const g = (i) => key[i]; function f(i) { return g(i) + 1; } return f(0);", true)]
  [TestCase("function f(i) { return i > 0 ? g(i - 1) : key[0]; } function g(i) { return f(i) + key[1]; } return f(2);", false)]
  [TestCase("function f(i) { return key[i]; } return [1, 0].map(f)[0];", false)]
  [TestCase("function g(i) { return key[i]; } const f = (i) => g(i); return [1, 0].map(f)[0];", false)]
  public void AFunctionDeclaration_IsLiftedOnlyWhereItAndWhatCallsItAreOnlyCalled(string body, bool lifted) {
    var source = $$"""
      /** @param {int32} k @returns {int32} */
      export function run(k) {
        /** @type {int32[]} */
        const key = [k, k + 1, k + 2];
        {{body}}
      }
      """;
    var problems = Problems(source);
    if (lifted)
      Assert.That(problems, Is.Empty);
    else
      Assert.That(problems.Length > 0 ? string.Join("\n", problems) : Emitted(source), Does.Not.Contain("fn run_lambda"));
  }

  /// <summary>
  /// Function declarations whose captures change between their calls: one called before the line that declares it, a
  /// number they count on, one calling the other and counting its calls, and a number the function changes between the
  /// calls or in an argument, which each call reads as it is then.
  /// </summary>
  private const string Ordered = """
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      /** @type {int32[]} */
      const log = [0, 0, 0, 0, 0, 0];
      let n = 0;
      let scale = k;
      let calls = 0;
      const first = note(1);
      function note(v) {
        const prev = log[(n + 5) % 6];
        log[n] = (v * scale + prev) | 0;
        n = (n + 1) % 6;
        return log[(n + 5) % 6];
      }
      function twice(v) { calls++; return (note(v) * 3 - note(v + 1) + calls) | 0; }
      scale = k + 7;
      const a = twice(2);
      scale = (scale * 3) | 0;
      const b = (note(a & 15) * 100 + twice(n)) | 0;
      const c = note((scale = scale + 1) & 7);
      let r = (first * 31 + a * 17 + b + c) | 0;
      for (let i = 0; i < 6; i++) r = (r * 7 + log[i]) | 0;
      return (r + n + calls * 1000) | 0;
    }
    """;

  [Test]
  public void FunctionDeclarationsWhoseCapturesChangeBetweenCalls_AreLifted_AndBuild() {
    Assert.That(Problems(Ordered), Is.Empty);
    Assert.That(Emitted(Ordered), Does.Contain("fn run_lambda"));
  }

}
