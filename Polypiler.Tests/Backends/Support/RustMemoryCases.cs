using System.Collections.Generic;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Views a field, a variable, a parameter or a result keeps, which nothing writes, nor the array they are of once they are made
/// (#4920): for the forms the Rust backend gives them and for the run of the crate, whose values are node's (22.23.3).
/// </summary>
internal static class RustMemoryCases {

  /// <summary>Every place such a view is kept in, and every array it may be of.</summary>
  public const string Source = """
    class Part {
      /** @param {uint8[]} v @param {int32} tag */
      constructor(v, tag) { /** @type {uint8[]} */ this.v = v; /** @type {int32} */ this.tag = tag; }
      /** @returns {int32} */
      sum() { let s = this.v.length; for (let i = 0; i < this.v.length; ++i) s = s * 3 + this.v[i]; return s; }
    }
    /** @param {int32} n @returns {uint8[]} */
    function made(n) { const out = new Uint8Array(n); for (let i = 0; i < n; ++i) out[i] = i * 7 + 1; return out; }
    /** @param {uint8[]} v @returns {int32} */
    function weigh(v) { let s = 0; for (let i = 0; i < v.length; ++i) s = s * 5 + v[i]; return s; }
    /** @param {int32} from @param {int32} to @returns {int32} */
    export function field(from, to) {
      const a = new Uint8Array([7, 8, 9, 10]);
      a[0] = from;
      return new Part(a.subarray(from, to), 1).sum();
    }
    /** @param {int32} n @returns {int32} */
    export function ofACall(n) {
      const all = made(n);
      const p = new Part(all.subarray(1, n), n);
      return p.sum() * 2 + all[0] + p.tag;
    }
    /** @param {int32} n @returns {Part} */
    function held(n) {
      const t = made(2 * n);
      return new Part(t.subarray(0, n), n);
    }
    /** @param {int32} n @returns {int32} */
    export function returned(n) { const p = held(n); const q = held(n + 1); return p.sum() + q.v[0] * 1000 + weigh(q.v); }
    /** @param {int32} n @param {boolean} whole @returns {int32} */
    export function optional(n, whole) {
      const all = made(n + 2);
      /** @type {uint8[]} */
      let root = null;
      if (whole) {
        root = made(n);
      } else if (n > 0) {
        root = all.subarray(0, n);
      }
      return root[0] * 100 + root.length;
    }
    /** @param {int32} n @returns {int32} */
    export function rounds(n) {
      let s = 0;
      for (let i = 1; i <= n; ++i) {
        const t = new Uint8Array(4);
        t[1] = i;
        const p = new Part(t.subarray(1, 3), i);
        s = s * 2 + p.sum();
      }
      return s;
    }
    """;

  /// <summary>The calls with what node returns; a call node throws from is <c>panic</c>.</summary>
  public static IReadOnlyList<(string Function, object[] Arguments, string Expected)> Calls { get; } = [
    ("field", [1, 3], "51"), ("field", [0, 4], "433"), ("field", [2, 2], "0"), ("field", [4, 4], "0"), ("field", [3, 9], "13"),
    ("ofACall", [1], "2"), ("ofACall", [4], "445"),
    ("returned", [0], "1001"), ("returned", [3], "1551"),
    ("optional", [3, true], "103"), ("optional", [3, false], "103"), ("optional", [0, false], "panic"),
    ("rounds", [0], "0"), ("rounds", [3], "159")
  ];

}
