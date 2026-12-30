using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// Closures lifted into functions of the module in Rust (#2550), built by <c>rustc</c>: one a variable holds that
/// reads an array, one that writes an array and counts a number on, one called where it is made. They give what the
/// interpreter gives, and what node gives; so do function declarations that call each other (block/darkcrypt-khufu512.js).
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustLambdaLiftingTests {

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

  [Test]
  public async Task LiftedClosures_RunAsTheInterpreterDoes() {
    var module = JavaScriptFrontend.Import("lifted.mjs", Shapes).Module!;
    PrototypeCall[] calls = [new("run", [1]), new("run", [6])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "409551450", "687049105" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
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
  public async Task FunctionDeclarationsThatCallEachOther_RunAsTheInterpreterDoes() {
    var module = JavaScriptFrontend.Import("declared.mjs", Declared).Module!;
    PrototypeCall[] calls = [new("run", [1]), new("run", [6]), new("run", [200])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "8778951", "13707702", "200131861" }), "what node gives");
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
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
  public async Task FunctionDeclarationsWhoseCapturesChangeBetweenCalls_RunAsTheInterpreterDoes() {
    var module = JavaScriptFrontend.Import("ordered.mjs", Ordered).Module!;
    PrototypeCall[] calls = [new("run", [1]), new("run", [6]), new("run", [-40])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "-527065268", "1434316963", "1203569723" }), "what node gives");
    Assert.That(await RustRun.OutcomesAsync(module, calls, OverflowChecks.Panic), Is.EqualTo(expected));
  }

}
