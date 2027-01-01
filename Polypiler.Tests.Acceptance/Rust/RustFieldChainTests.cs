using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Rust;

/// <summary>
/// The typed array of an object a field holds, <c>this.perm.words</c>, written through the variable each store binds
/// while a method of that object runs, as aead/gimli24.js keeps its state (#2900), built by <c>rustc</c>. It gives what
/// the interpreter gives, which is what node gives.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("rust")]
public sealed class RustFieldChainTests {

  private const string Source = """
    class Perm {
      constructor() { this.words = new Uint32Array(4); for (let i = 0; i < 4; i++) this.words[i] = i + 1; }
      permute() { for (let i = 0; i < 4; i++) this.words[i] = (this.words[i] * 3 + i) >>> 0; }
    }
    class Inst {
      constructor() { this.perm = new Perm(); }
      /** @param {int32} n */
      absorb(n) {
        const w = n & 3;
        this.perm.words[w] = (this.perm.words[w] ^ 0x01) >>> 0;
        this.perm.words[3] = (this.perm.words[3] ^ 0x01000000) >>> 0;
        this.perm.permute();
      }
    }
    /** @param {int32} k @returns {number} */
    export function run(k) { const a = new Inst(); for (let i = 0; i < k; i++) a.absorb(i * 5); return a.perm.words[0] + a.perm.words[3]; }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AnArrayOfAHeldObject_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("chain.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new PrototypeCall("run", [0]), new PrototypeCall("run", [1]), new PrototypeCall("run", [7])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "5", "50331663", "1761619653" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

  /// <summary>
  /// Key parts a constructor keeps as slices of the key, and the arrays of the object a field holds named by variables while a
  /// setter of another object that replaces it runs, as modes/ede.js splits and uses its keys (#3286).
  /// </summary>
  private const string Keyed = """
    class Parts {
      /** @param {uint8[]} a @param {uint8[]} b */
      constructor(a, b) { /** @type {uint8[]} */ this.a = a; /** @type {uint8[]} */ this.b = b; }
    }
    class Box {
      constructor() { /** @type {Parts} */ this.parts = new Parts([1, 2], [3, 4]); /** @type {Box} */ this.inner = null; }
      /** @param {uint8[]} key */
      set key(key) {
        if (key.length === 4) this.parts = new Parts(key.slice(0, 2), key.slice(2, 4));
        else this.parts = new Parts(key, key);
      }
      /** @returns {int32} */
      sum() {
        /** @type {uint8[]} */
        const a = this.parts.a;
        /** @type {uint8[]} */
        const b = this.parts.b;
        if (this.inner !== null) this.inner.key = a;
        return a[0] * 1000 + b[1] * 10 + (this.inner === null ? 0 : this.inner.parts.b[1]);
      }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) { const x = new Box(); if (k > 1) x.inner = new Box(); x.key = [k, 2, 3, k + 4]; return x.sum(); }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task KeyPartsOfAHeldObject_RunAsTheInterpreterDoes(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("keyed.mjs", Keyed);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new PrototypeCall("run", [0]), new PrototypeCall("run", [1]), new PrototypeCall("run", [5])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "40", "1050", "5092" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

  /// <summary>
  /// An array of a held object that may be null, named by a variable while a setter of another object that replaces it runs, and
  /// kept by a field nobody writes: null stays null (#3286).
  /// </summary>
  private const string Maybe = """
    class Parts {
      /** @param {uint8[]|null} a */
      constructor(a) { /** @type {uint8[]|null} */ this.a = a; }
    }
    class Box {
      constructor() { /** @type {Parts} */ this.parts = new Parts([1, 2]); /** @type {Box} */ this.inner = null; /** @type {uint8[]|null} */ this.kept = null; }
      /** @param {uint8[]} key */
      set key(key) { this.parts = new Parts(key.length > 2 ? key.slice(1) : null); }
      /** @returns {int32} */
      sum() {
        /** @type {uint8[]|null} */
        const a = this.parts.a;
        this.inner.key = [9, 8, 7, 6];
        this.kept = a;
        if (a === null) return 5;
        return a[0] * 100 + this.kept[1] * 10 + this.inner.parts.a[0];
      }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) { const x = new Box(); x.inner = new Box(); x.key = k > 0 ? [k, 2, k + 3] : [k, 2]; return x.sum(); }
    """;

  [TestCase(OverflowChecks.Panic)]
  [TestCase(OverflowChecks.Wrap)]
  public async Task AnArrayOfAHeldObjectThatMayBeNull_RunsAsTheInterpreterDoes(OverflowChecks checks) {
    var imported = JavaScriptFrontend.Import("maybe.mjs", Maybe);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    PrototypeCall[] calls = [new PrototypeCall("run", [0]), new PrototypeCall("run", [1]), new PrototypeCall("run", [5])];
    var expected = System.Array.ConvertAll(calls, call => PrototypeFixture.InterpretedOutcome(module, call));
    Assert.That(expected, Is.EqualTo(new[] { "5", "248", "288" }));
    Assert.That(await RustRun.OutcomesAsync(module, calls, checks), Is.EqualTo(expected));
  }

}
