using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// Global tables that only ever are read (#2468): a table given to a function that only reads it, or kept in a
/// field nothing writes through, is copied out of its lock - no one can tell the copy from the table. A table a
/// function or a field writes through stays refused.
/// </summary>
[TestFixture]
public sealed class GlobalTableEmitTests {

  private const string Source = """
    const IV = [0xA6, 0xA6, 0xA6, 0xA6];
    const T0 = new Uint32Array([1, 2, 3, 4]);
    class K {
      constructor() { /** @type {number[]} */ this.iv = [...IV]; this._init(); }
      _init() { /** @type {number[]} */ this.t = T0; }
      /** @param {number} v */
      poke(v) { this.iv[0] = v; return this.iv[0] + IV[1] + IV.length + this.t[2]; }
    }
    /** @param {number} v @returns {number} */
    export function f(v) { const k = new K(); const t = [1, 2]; t[0] = v; return k.poke(v) + t[0]; }
    """;

  private static string Emitted(string source = Source) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("tables.mjs", source).Module!));

  private static string[] Problems(string source) => [.. RustCrates.Check(JavaScriptFrontend.Import("tables.mjs", source).Module!).Select(problem => problem.Message)];

  [Test]
  public void ATableGivenToAFunctionThatOnlyReadsIt_IsACopyOfIt()
    => Assert.That(Emitted(), Does.Contain("self.iv = widen0(&ply_with(&IV, |iv| iv.to_vec()));"));

  [Test]
  public void ATableKeptInAFieldOnlyRead_IsACopyOfIt()
    => Assert.That(Emitted(), Does.Contain("self.t = ply_with(&T0, |t0| t0.to_vec());"));

  [Test]
  public void TheLengthOfATable_AsANumber_IsTheFloatLiteral()
    => Assert.That(Emitted(), Does.Contain("}) + 4.0"));

  [Test]
  public void ATableKeptInAFieldThatIsWrittenThrough_IsRefused()
    => Assert.That(Problems(Source.Replace("poke(v) { this.iv[0] = v;", "poke(v) { this.iv[0] = v; this.t[0] = v;", System.StringComparison.Ordinal)),
      Has.Some.Contain("'a global array used as a whole'"));

  /// <summary>A table a variable names and only reads (#2471): the variable holds a copy of it.</summary>
  [Test]
  public void ATableAVariableOnlyReads_IsACopyOfIt() {
    var text = Emitted("""
      const TABLE = [3, 1, 2, 0];
      const OTHER = [9, 9];
      /** @param {number[]} s @returns {number[]} */
      function permute(s) { const P = TABLE; /** @type {number[]} */ const out = [0, 0, 0, 0]; for (let i = 0; i < 4; ++i) out[P[i]] = s[i]; return out; }
      /** @param {number} x @returns {number} */
      export function f(x) { const o = permute([x, x + 1, x + 2, x + 3]); OTHER[0] = x; return o[0] * 1000 + o[3] * 10 + OTHER[0]; }
      """);
    Assert.That(text, Does.Contain("let p: Vec<i32> = ply_with(&TABLE, |table| table.to_vec());"));
  }

  /// <summary>A table a variable names and writes: the variable is the table, written under its lock (#3182).</summary>
  [Test]
  public void ATableAVariableWrites_IsTheTable() {
    var text = Emitted("""
      const TABLE = [3.5, 1, 2, 0];
      /** @param {number} x @returns {number} */
      export function f(x) { const P = TABLE; P[0] = x; return P[0] + TABLE[0]; }
      """);
    Assert.That(text, Does.Not.Contain("let p"));
    Assert.That(Problems("""
      const TABLE = [3.5, 1, 2, 0];
      /** @param {number} x @returns {number} */
      export function f(x) { const P = TABLE; P[0] = x; return P[0] + TABLE[0]; }
      """), Is.Empty);
  }

  /// <summary>Two variables of one name and type in two blocks (#2471): two arrays, each the one owner of its own.</summary>
  [Test]
  public void TwoVariablesOfOneNameInTwoBlocks_OwnTwoArrays() {
    var source = """
      /** @param {number} x @returns {number} */
      export function f(x) {
        let r = 0;
        if (x > 3) { const bytes = [0, 0, 0, 0]; for (let i = 0; i < 4; ++i) bytes[i] = x + i; r = bytes[0] + bytes[3]; }
        else { const bytes = [0, 0, 0, 0]; bytes[1] = x; r = bytes[1] * 2; }
        return r;
      }
      """;
    Assert.That(Problems(source), Is.Empty);
    Assert.That(Emitted(source), Does.Contain("        let mut bytes: Vec<f64> = vec![0.0, 0.0, 0.0, 0.0];\n        bytes[1] = x;"));
  }

  [Test]
  public void ATableGivenToAFunctionThatWritesIt_IsRefused()
    => Assert.That(Problems("""
      const IV = [1.5, 2];
      /** @param {number[]} a */
      function bump(a) { a[0] = 9; }
      /** @returns {number} */
      export function f() { bump(IV); return IV[0]; }
      """), Has.Some.Contain("'a global array used as a whole'"));

}
