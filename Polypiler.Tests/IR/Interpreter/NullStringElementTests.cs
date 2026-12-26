using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.IR.Interpreter;

/// <summary>
/// Arrays of strings that hold null (#3572): the interpreter stores null into an array of strings and reads it back
/// as null, tests and copies such an element, and traps with a null reference where the element is used as a string -
/// as node runs the same source.
/// </summary>
[TestFixture]
public sealed class NullStringElementTests {

  private const string Source = """
    class Table {
      constructor() {
        /** @type {string[]} */
        this.keys = new Array(8);
        for (let i = 0; i < 8; ++i) this.keys[i] = null;
        /** @type {string[]} */
        this.marks = new Array(2);
        this.marks[1] = null;
      }
      /** @param {number} k @returns {number} */
      marked(k) { return this.marks[k & 1] === null ? 1 : 0; }
      /** @param {string} key @returns {number} */
      put(key) {
        let slot = key.length & 7;
        while (this.keys[slot] !== null && this.keys[slot] !== key) slot = (slot + 1) & 7;
        this.keys[slot] = key;
        return slot;
      }
      /** @returns {number} */
      grow() {
        const old = this.keys;
        this.keys = new Array(16);
        for (let i = 0; i < 16; ++i) this.keys[i] = null;
        let n = 0;
        for (let i = 0; i < old.length; ++i) if (old[i] !== null) { this.keys[i * 2] = old[i]; ++n; }
        return n;
      }
    }
    /** @param {number} k @returns {number} */
    function local(k) {
      const names = ["a", null, "ccc"];
      let s = 0;
      for (let i = 0; i < names.length; ++i) if (names[i] != null) s += names[i].length;
      return s;
    }
    /** @param {number} k @returns {number} */
    function broken(k) { const names = [null, "b"]; return names[k & 1].length; }
    /** @param {number} k @returns {number} */
    export function run(k) {
      const t = new Table();
      let r = t.put("ab") * 100 + t.put("cd") * 10 + t.put(k > 1 ? "ab" : "xyz");
      r = r * 10 + t.grow();
      r = r * 10 + t.put("ab");
      r = r * 10 + t.marked(k);
      return r * 10 + local(k) + (k > 5 ? broken(k) : 0);
    }
    """;

  private static IrModule Module() => JavaScriptFrontend.Import("table.mjs", Source).Module!;

  /// <summary>Happy path and equivalence classes: a field's array given null and tested, an element copied between two, a literal with null; node's values.</summary>
  [TestCase(1.0, 2343214.0), TestCase(3.0, 2322214.0), TestCase(7.0, 2322215.0)]
  public void AnArrayOfStringsGivenNull_RunsAsNodeDoes(double k, double expected)
    => Assert.That(IrInterpreter.Call(Module(), "run", [k]), Is.EqualTo(expected));

  /// <summary>Error path: a null element used as a string is the null reference of the source.</summary>
  [Test]
  public void ANullElementUsedAsAString_TrapsWithANullReference()
    => Assert.That(Assert.Throws<IrTrapException>(() => IrInterpreter.Call(Module(), "run", [6.0]))!.Trap, Is.EqualTo(IrTrap.NullReference));

}
