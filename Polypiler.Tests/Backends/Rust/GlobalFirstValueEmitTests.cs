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

}
