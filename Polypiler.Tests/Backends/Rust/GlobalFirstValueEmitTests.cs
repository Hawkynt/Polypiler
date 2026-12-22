using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A global whose first value the module computes (#2454): a static of Rust runs no code of the module,
/// so the first value the interpreter computes is written as its constant - a number, a truth value, an
/// array of them - where the initializer writes nothing and does not trap.
/// </summary>
[TestFixture]
public sealed class GlobalFirstValueEmitTests {

  private const string Tables = """
    /** @param {number} a @param {number} b @returns {number} */
    function shl(a, b) { return a << b; }
    /** @returns {Uint8Array} */
    function table() { const t = new Uint8Array(4); for (let i = 0; i < 4; ++i) t[i] = i * 3 + 1; return t; }
    const SIZE = shl(1, 12);
    const HALF = SIZE / 2.5;
    const TABLE = table();
    /** @param {number} i @returns {number} */
    export function f(i) { TABLE[0] = 9; return SIZE + TABLE[i] + HALF; }
    """;

  private static string Emitted(string source) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("tables.mjs", source).Module!));

  [Test]
  public void AComputedNumber_AndAComputedTable_AreTheirConstants() {
    var text = Emitted(Tables);
    Assert.That(text, Does.Contain("AtomicI32::new(4096)").Or.Contain("Mutex::new(4096"), text);
    Assert.That(text, Does.Contain("1638.4"), text);
    Assert.That(text, Does.Contain("[1, 4, 7, 10]"), text);
  }

  /// <summary>A first value whose initializer writes to the console, or traps, is not computed ahead: the global is refused as before.</summary>
  [TestCase("/** @returns {number} */\nfunction loud() { console.log(\"x\"); return 1; }\nconst FIRST = loud();\n")]
  [TestCase("/** @param {number} n @returns {number} */\nfunction make(n) { return new Uint8Array(n).length; }\nconst FIRST = make(-1);\n")]
  public void AFirstValueThatWritesOrTraps_IsRefused(string globals) {
    var module = JavaScriptFrontend.Import("tables.mjs", globals + "/** @returns {number} */\nexport function f() { return FIRST; }\n").Module!;
    Assert.That(RustEmitter.Check(module, RustProfile.Rust2024), Has.Some.Property("Message").Contains("a global with a computed first value"));
  }

  /// <summary>
  /// An initializer the effect summary takes for the worst case - it fills an array, builds a list, or
  /// reads an earlier global's array - is folded where it only computes (#2534); a function that names a
  /// later global keeps the module the interpreter runs well-typed.
  /// </summary>
  private const string Computed = """
    /** @returns {uint8[]} */
    function filled() { /** @type {uint8[]} */ const t = new Array(4); t.fill(0); for (let i = 0; i < 3; ++i) t[i] = (i + 5) & 0xff; return t; }
    /** @returns {uint32[]} */
    function listed() { const l = []; for (let i = 0; i < 3; ++i) l.push(i * 7); /** @type {uint32[]} */ const t = new Array(3); for (let i = 0; i < 3; ++i) t[i] = (l[i] + 1) >>> 0; return t; }
    /** @param {Uint32Array} source @returns {uint8[]} */
    function low(source) { /** @type {uint8[]} */ const t = new Array(3); for (let i = 0; i < 3; ++i) t[i] = source[i] & 0xff; return t; }
    const FILLED = filled();
    const LISTED = listed();
    const NESTED = [new Uint32Array([257, 258, 259])];
    const LOW = low(NESTED[0]);
    /** @param {number} i @returns {number} */
    export function f(i) { return FILLED[i] + LISTED[i] + LOW[i] + LATER; }
    const LATER = 2;
    """;

  [Test]
  public void TablesFilled_Listed_OrMadeFromAnEarlierGlobal_AreTheirConstants() {
    var text = Emitted(Computed);
    Assert.That(text, Does.Contain("[5, 6, 7, 0]"), text);
    Assert.That(text, Does.Contain("[1, 8, 15]"), text);
    Assert.That(text, Does.Contain("[1, 2, 3]"), text);
  }

  /// <summary>An initializer that stores an element of a type the array of a global it reads holds may write that array: it is not folded.</summary>
  [Test]
  public void AnInitializerThatMayWriteAGlobalsArray_IsNotFolded() {
    const string source = """
      /** @param {Uint32Array} source @returns {uint32[]} */
      function touch(source) { /** @type {uint32[]} */ const t = new Array(2); t.fill(0); source[0] = 1; t[0] = source[0]; return t; }
      const NESTED = [new Uint32Array([5, 6])];
      const TOUCHED = touch(NESTED[0]);
      /** @param {number} i @returns {number} */
      export function f(i) { return TOUCHED[i]; }
      """;
    var module = JavaScriptFrontend.Import("tables.mjs", source).Module!;
    Assert.That(RustEmitter.Check(module, RustProfile.Rust2024), Has.Some.Property("Message").Contains("without a first value of a known length"));
  }

}
