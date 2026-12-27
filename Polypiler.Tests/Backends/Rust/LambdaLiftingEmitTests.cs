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
    Assert.That(text, Does.Contain("fn coder_mix_lambda0(this: &Coder, key: &[i32], i: i32) -> i32 {"));
    Assert.That(text, Does.Contain("coder_mix_lambda0(self, key, i)"));
  }

  [Test]
  public void ANumberTheClosureCountsOn_IsAnArrayOfOneElement() {
    var text = Emitted(Shapes);
    Assert.That(text, Does.Contain("let mut si_box: Vec<f64> = vec![0.0];"));
    Assert.That(text, Does.Contain("schedule_lambda0(&mut sk, &mut si_box, w, 0, 1);"));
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

}
