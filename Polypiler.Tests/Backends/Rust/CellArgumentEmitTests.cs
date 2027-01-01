using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// Cells a call's arguments read while the call writes them (#2749). Rust keeps the borrow an argument takes to the end of
/// the statement and the cell's owner the borrow of a variable to the end of its scope, which the call, or a later read,
/// would find held: block/threefish.js, classical/solitaire.js, mac/pelican.js and stream/darkcrypt-dicing.js panicked so.
/// </summary>
[TestFixture]
public sealed class CellArgumentEmitTests {

  private static string Text(string source) {
    var module = JavaScriptFrontend.Import("cells.mjs", source).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  private const string Lists = """
    /** @param {uint32[]} w @param {int32} i @param {uint32} b */
    function addTo(w, i, b) { w[i] = (w[i] + b) >>> 0; }
    /** @param {uint32[]} w @param {uint32[]} v */
    function addAll(w, v) { w[0] = (w[0] + v[0]) >>> 0; }
    /** @returns {int32} */
    function next() { return 1; }
    /** @param {int32} k @returns {uint32} */
    export function f(k) {
      /** @type {uint32[]} */
      const x = [1, 2, 3, 4];
      /** @type {uint32[]} */
      const y = [5, 6, 7, 8];
      for (let n = 0; n < k; n++) x.push(n);
      for (let n = 0; n < k; n++) y.push(n);
      CALL;
      return x[0] + y[0];
    }
    """;

  [TestCase("addTo(x, k & 3, x[(k + 1) & 3])", "let argument1: u32 = ", Description = "the list the call is given as well")]
  [TestCase("addTo(x, next(), x[0])", "let argument1: i32 = next();", Description = "an argument before it with an effect, evaluated first")]
  public void AnArgumentReadingAListTheCallIsGiven_IsEvaluatedFirst(string call, string expected) {
    var text = Text(Lists.Replace("CALL", call, System.StringComparison.Ordinal));
    Assert.That(text, Does.Contain(expected));
    Assert.That(text, Does.Contain("argument1"));
  }

  [TestCase("addTo(y, k & 3, x[0])", Description = "another list")]
  [TestCase("addTo(x, k & 3, 7)", Description = "no read")]
  [TestCase("addAll(x, [x[1], 2])", Description = "an array made of the read, no scalar")]
  public void AnArgumentReadingNoListTheCallIsGiven_StaysInPlace(string call)
    => Assert.That(Text(Lists.Replace("CALL", call, System.StringComparison.Ordinal)), Does.Not.Contain("argument1"));

  private const string Fields = """
    class D {
      constructor() { /** @type {uint32[]} */ this.deck = [5, 6, 7]; /** @type {uint32} */ this.seen = 0; }
      /** @param {uint32} c @returns {uint32} */
      value(c) { return c + 1; }
      /** @param {uint32} n */
      cut(n) { /** @type {uint32[]} */ const r = []; for (let i = 0; i < this.deck.length; i++) r.push(this.deck[i] + n); this.deck = r; }
      /** @param {uint32} n */
      note(n) { this.seen = n; }
      step() { CALL; }
    }
    /** @param {int32} k @returns {uint32} */
    export function f(k) { const d = new D(); for (let i = 0; i < k; i++) d.step(); return d.deck[0] + d.seen; }
    """;

  [Test]
  public void AnArgumentReadingAFieldTheCallReplaces_IsEvaluatedFirst()
    => Assert.That(Text(Fields.Replace("CALL", "this.cut(this.value(this.deck[this.deck.length - 1]))", System.StringComparison.Ordinal)), Does.Contain("let argument1: f64 = self.value("));

  [Test]
  public void AnArgumentReadingAFieldTheCallLeaves_StaysInPlace()
    => Assert.That(Text(Fields.Replace("CALL", "this.note(this.value(this.deck[this.deck.length - 1]))", System.StringComparison.Ordinal)), Does.Not.Contain("argument1"));

  private const string InPlace = """
    class P {
      constructor() { /** @type {uint8[]} */ this.state = [1, 2, 3, 4]; /** @type {uint8[]} */ this.other = [0, 0, 0, 0]; }
      /** @param {uint8[]} input @param {uint8[]} output */
      enc(input, output) { for (let i = 0; i < 4; i++) output[i] = (input[3 - i] + BODY) & 0xFF; }
      init() { CALL; }
    }
    /** @returns {int32} */
    export function f() { const p = new P(); p.init(); return p.state[0] * 1000 + p.state[3]; }
    """;

  [Test]
  public void OneFieldGivenAsTheArrayACallReadsAndTheOneItWrites_GoesToAMergedCopy()
    => Assert.That(Text(InPlace.Replace("BODY", "1", System.StringComparison.Ordinal).Replace("CALL", "this.enc(this.state, this.state)", System.StringComparison.Ordinal)), Does.Contain("_aliased12_without0(&mut "));

  [TestCase("this.state[0]", "this.enc(this.state, this.state)", Description = "the callee names the field itself")]
  [TestCase("1", "this.enc(this.state, this.other)", Description = "two fields")]
  public void AFieldGivenOnceOrReachedOtherwise_IsNotMerged(string body, string call)
    => Assert.That(RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("cells.mjs", InPlace.Replace("BODY", body, System.StringComparison.Ordinal).Replace("CALL", call, System.StringComparison.Ordinal)).Module!)), Does.Not.Contain("_aliased"));

  private const string Scoped = """
    class K {
      constructor() { /** @type {uint32[]} */ this.a = [1, 2]; /** @type {uint32[]} */ this.b = [3, 4]; }
      turn() {
        {
          /** @type {uint32[]} */
          const c = this.a;
          const t = c[0];
          c[0] = c[1]; c[1] = t;
        }
        for (let i = 0; i < 2; i++) this.b[i] = (this.b[i] + this.a[i]) >>> 0;
      }
    }
    /** @returns {uint32} */
    export function f() { const k = new K(); HOLD k.turn(); return k.b[0] * 100 + k.b[1]; }
    """;

  /// <summary>The variable borrows the field for the block alone, of a plain struct and of an object two variables hold, whose field is a cell.</summary>
  [TestCase("", TestName = "ABlockWithAVariableOfAPlainStructsField_IsARustBlock")]
  [TestCase("const w = k; w.turn();", TestName = "ABlockWithAVariableOfASharedObjectsField_IsARustBlock")]
  public void ABlockWithAVariableOfAFieldsArray_IsARustBlock(string hold)
    => Assert.That(Text(Scoped.Replace("HOLD", hold, System.StringComparison.Ordinal)), Does.Match(@"\{\n\s+let (mut )?c = "));

  private const string Links = """
    class N {
      constructor() { /** @type {N} */ this.prev = null; /** @type {string} */ this.tag = "n"; /** @type {int32} */ this.v = 1; }
    }
    class G {
      constructor() { /** @type {N} */ this.last = null; /** @type {int32} */ this.count = 0; }
      /** @param {N} p @returns {void} */
      unlink(p) { if (p !== null && this.last !== null) this.last.prev = null; }
      /** @param {string} t @returns {void} */
      retag(t) { if (this.last !== null) this.last.tag = t + "!"; }
      /** @param {N} p @returns {void} */
      count1(p) { if (p !== null) this.count++; }
      /** @param {int32} k @returns {void} */
      add(k) { const n = new N(); n.v = k; n.prev = this.last; this.last = n; CALL; }
    }
    /** @param {int32} k @returns {int32} */
    export function f(k) { const g = new G(); g.add(k); g.add(k + 1); return g.count + (g.last.prev === null ? 10 : 0) + g.last.tag.length; }
    """;

  /// <summary>
  /// A field holding an object or a string read as the argument of a call that may write it, check(sym.prev) of
  /// compression/sequitur.js (#2826): the field read into a variable first, so that the borrow of its cell ends before the call.
  /// </summary>
  [TestCase("this.unlink(n.prev)", true, Description = "an object the callee unlinks")]
  [TestCase("this.retag(n.tag)", true, Description = "a string the callee writes")]
  [TestCase("this.count1(n.prev)", false, Description = "a callee that reaches no such field")]
  public void AFieldOfAnObjectOrAStringTheCallReaches_IsReadFirst(string call, bool first)
    => Assert.That(Text(Links.Replace("CALL", call, System.StringComparison.Ordinal)), first ? Does.Contain("let argument1") : Does.Not.Contain("argument1"));

}
