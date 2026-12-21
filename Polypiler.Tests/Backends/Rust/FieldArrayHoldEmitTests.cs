using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// How Rust holds a field's array or a part of a value that a variable names (#2549), in the shapes of highway-hash,
/// quantum, berger-code, vmac, panama, knot and zling: a cell's guard dropped after its last use, a field's array taken
/// out of the field that is given another, a variable given two fields holding copies, a row read at the position its
/// declaration took, a copy of a part that is read no more written as a vector of its own, and a string bound for a
/// second read lent from its variable, and the same field of two plain structs named by two variables at once.
/// </summary>
[TestFixture]
public sealed class FieldArrayHoldEmitTests {

  private const string Shapes = """
    class Table {
      constructor() {
        /** @type {int32[]} */
        this.keys = new Int32Array(4).fill(-1);
        /** @type {int32[]} */
        this.items = [1, 2, 3];
        /** @type {int32} */
        this.mask = 3;
      }
      /** @param {Table} other */
      copyFrom(other) {
        this.items = other.items.slice();
      }
      grow() {
        /** @type {int32[]} */
        const old = this.keys;
        /** @type {int32} */
        const size = (this.mask + 1) * 2;
        this.keys = new Int32Array(size).fill(-1);
        this.mask = size - 1;
        for (let i = 0; i < old.length; i++) {
          if (old[i] !== -1) this.keys[old[i] & this.mask] = old[i];
        }
      }
      /** @param {int32} k */
      put(k) {
        this.keys[k & this.mask] = k;
      }
    }
    class Once {
      constructor() {
        /** @type {int32[]} */
        this.result = null;
        /** @type {int32[]} */
        this.first = new Int32Array([7]);
        /** @type {int32[]} */
        this.second = new Int32Array([9, 4]);
      }
      /** @param {int32} n */
      feed(n) { this.result = new Int32Array([n, n + 1]); }
      /** @returns {int32[]} */
      take() {
        if (!this.result) throw new Error("no result");
        /** @type {int32[]} */
        const output = this.result;
        this.result = null;
        return output;
      }
      /** @param {boolean} wide @returns {int32} */
      pick(wide) {
        /** @type {int32[]} */
        let chosen = this.first;
        if (wide) chosen = this.second;
        return sum(chosen);
      }
    }
    class State {
      constructor() {
        /** @type {int32[]} */
        this.v = new Int32Array([1, 2, 3]);
      }
      /** @param {State} other */
      copyFrom(other) {
        /** @type {int32[]} */
        const source = other.v;
        /** @type {int32[]} */
        const copy = new Int32Array(source.length);
        for (let i = 0; i < source.length; i++) copy[i] = source[i] * 2;
        this.v = copy;
      }
    }
    class Rows {
      constructor() {
        /** @type {int32[][]} */
        this.rows = [new Int32Array([1, 2]), new Int32Array([3, 4]), new Int32Array([5, 6]), new Int32Array([7, 8])];
        /** @type {int32} */
        this.at = 0;
      }
      step() {
        /** @type {int32[]} */
        const ahead = this.rows[(this.at + 1) & 3];
        this.at = (this.at + 1) & 3;
        /** @type {int32[]} */
        const here = this.rows[this.at];
        ahead[0] = ahead[0] + here[1];
      }
    }
    class Pair {
      /** @param {int32[]} a @param {int32[]} b */
      constructor(a, b) { this.a = a; this.b = b; }
    }
    /** @param {int32[]} x @returns {Pair} */
    function split(x) { return new Pair([x[0] + 1, x[1]], [x[1] * 2, x[0]]); }
    /** @param {int32[]} values @returns {int32} */
    function sum(values) { let s = 0; for (let i = 0; i < values.length; i++) s += values[i]; return s; }
    /** @param {int32} rounds @returns {int32} */
    function permute(rounds) {
      /** @type {int32[]} */
      let x = [1, 2];
      /** @type {int32[]} */
      let y = [3, 4];
      for (let r = 0; r < rounds; r++) {
        x[0] = x[0] ^ r;
        const out = split(x);
        x = out.a;
        const b = out.b;
        y[0] = y[0] + b[0];
        y[1] = y[1] + y[0];
      }
      return sum(x) * 7 + sum(y);
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const t = new Table();
      for (let i = 0; i < k; i++) { t.put(i * 3); if (i === 2) t.grow(); }
      const u = new Table();
      u.items = [k, k + 1];
      t.copyFrom(u);
      u.items[0] = 100;
      const o = new Once();
      o.feed(k);
      const got = o.take();
      const s1 = new State();
      const s2 = new State();
      const keep = [s1, s2];
      s2.v[1] = k;
      keep[0].copyFrom(keep[1]);
      s1.copyFrom(s1);
      const rows = new Rows();
      for (let i = 0; i < k; i++) rows.step();
      return sum(t.keys) + sum(t.items) * 3 + sum(got) * 5 + o.pick(k > 2) * 11 + rows.rows[1][0] * 13 + rows.rows[2][0] * 17 + permute(k) * 19 + sum(s1.v) * 23;
    }
    """;

  private const string Strings = """
    /** @param {int32} n @returns {string} */
    function seq(n) { let s = ""; for (let i = 0; i < n; i++) s += String.fromCharCode(97 + i); return s; }
    /** @param {string} hex @returns {int32[]} */
    function bytes(hex) { const out = []; for (let i = 0; i < hex.length; i++) out.push(hex.charCodeAt(i)); return out; }
    class Case {
      /** @param {string} name @param {int32[]} input */
      constructor(name, input) { this.name = name; this.input = input; }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const cases = [new Case("z", []), new Case("a", bytes(seq(3))), new Case("b", bytes(seq(k))), new Case("c", bytes(seq(3)))];
      let r = 0;
      for (const c of cases) r = r * 31 + c.input.length + (c.input.length > 0 ? c.input[0] : 0);
      return r;
    }
    """;

  private const string Plain = """
    class Out {
      /** @param {int32[]} a @param {int32[]} b */
      constructor(a, b) { this.a = a; this.b = b; }
    }
    /** @param {int32[]} x @returns {Out} */
    function sbox(x) { return new Out([x[0] ^ 5, x[1]], [x[1] + 1, x[0]]); }
    /** @param {int32[]} p @param {int32[]} q @returns {int32} */
    function mix(p, q) { return p[0] * 3 + q[1]; }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      /** @type {int32[]} */
      let x = [k, 1];
      /** @type {int32[]} */
      let y = [2, k];
      let r = 0;
      for (let i = 0; i < 3; i++) {
        const o1 = sbox(x);
        const b1 = o1.b;
        const o2 = sbox(y);
        const b2 = o2.b;
        r = r * 7 + mix(b1, b2);
        x = [b1[0], b2[0]];
        y = [b2[1], b1[1]];
      }
      return r;
    }
    """;

  /// <summary>A new array of a constant length lent for the statement: of values an array of Rust, of BigInts, which are not Copy, a vector.</summary>
  [TestCase("number", "fill0(&mut [0.0; 3], 0.0)")]
  [TestCase("BigInt", "fill0(&mut vec![ply_big(0); 3], ply_big(0))")]
  public void ANewArrayOfAConstantLength_IsAnArrayOnlyOfValues(string element, string expected)
    => Assert.That(Emitted($$"""
      /** @param {number} n @returns {number} */
      export function g(n) {
        /** @type {{{element}}[]} */
        const cells = new Array(3).fill({{(element == "BigInt" ? "0n" : "0")}});
        cells[1] = {{(element == "BigInt" ? "BigInt(n)" : "n")}};
        return {{(element == "BigInt" ? "Number(cells[1])" : "cells[1]")}};
      }
      """), Does.Contain(expected));

  private static string Emitted(string source) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("holds.mjs", source).Module!));

  private static string[] Problems(string source) => [.. RustCrates.Check(JavaScriptFrontend.Import("holds.mjs", source).Module!).Select(problem => problem.Message)];

  [Test]
  public void TheShapes_Build() {
    Assert.That(Problems(Shapes), Is.Empty);
    Assert.That(Problems(Strings), Is.Empty);
    Assert.That(Problems(Plain), Is.Empty);
  }

  [Test]
  public void TheSameFieldOfTwoPlainStructs_IsNamedByTwoVariablesAtOnce() {
    var text = Emitted(Plain);
    Assert.That(text, Does.Contain("let b1 = &o1.b;"));
    Assert.That(text, Does.Contain("let b2 = &o2.b;"));
  }

  [Test]
  public void AGuardTheFieldIsTouchedAfter_IsDroppedAfterItsLastUse()
    => Assert.That(Emitted(Shapes), Does.Contain("        }\n        drop(source);\n        *self.v.borrow_mut() = copy"));

  [Test]
  public void AFieldGivenAnotherArray_HasItsArrayTakenOut()
    => Assert.That(Emitted(Shapes), Does.Contain("let old = std::mem::take(&mut self.keys);"));

  [Test]
  public void AFieldThatMayBeNull_HasItsOptionTakenOut()
    => Assert.That(Emitted(Shapes), Does.Contain("let output = self.result.borrow_mut().take();\n        *self.result.borrow_mut() = None;\n        output"));

  [Test]
  public void AVariableGivenAnotherField_HoldsCopies() {
    var text = Emitted(Shapes);
    Assert.That(text, Does.Contain("let mut chosen: Vec<i32> = self.first.borrow().clone();"));
    Assert.That(text, Does.Contain("chosen = self.second.borrow().clone();"));
  }

  [Test]
  public void ARowWhosePositionChanges_IsReadAtThePositionOfItsDeclaration()
    => Assert.That(Emitted(Shapes), Does.Contain("let ahead_at: i32 = self.at.get().wrapping_add(1) & 3;"));

  [Test]
  public void APartReadNoMore_IsCopiedAndWritten() {
    var text = Emitted(Shapes);
    Assert.That(text, Does.Contain("x = out.a.clone();"));
  }

  /// <summary>An element of a list at a constant position, copied and written where the list is read no more; read again it is refused (C#, whose lists of arrays JavaScript now writes as lists of lists).</summary>
  [TestCase("", true)]
  [TestCase(" + parts[0][1]", false)]
  public void AListsElementReadNoMore_IsCopiedAndWritten(string again, bool copied) {
    var module = RustCrates.Import($$"""
      static System.Collections.Generic.List<int[]> Halves(int[] x) => new System.Collections.Generic.List<int[]> { new[] { x[0] ^ 3, x[1] }, new[] { x[1], x[0] } };
      public static int F(int rounds) {
        int[] y = { 3, 4 };
        for (var r = 0; r < rounds; r++) {
          var parts = Halves(y);
          y = parts[0];
          var other = parts[1];
          y[1] = y[1] + other[0];
          y[0] = y[0]{{again}};
        }
        return y[0] * 7 + y[1];
      }
      """);
    var problems = RustCrates.Check(module).Select(problem => problem.Message).ToList();
    if (copied) {
      Assert.That(problems, Is.Empty);
      Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Contain("y = parts[ply_list_index(0, parts.len())].clone();"));
    } else {
      Assert.That(problems, Has.Some.Contains("given a field's array or another one, and written"));
    }
  }

  [Test]
  public void AStringBoundForASecondRead_IsLentFromItsVariable()
    => Assert.That(Emitted(Strings), Does.Contain("bytes({\n                seq_2 = seq(3);\n                &seq_2\n            }),"));

  [Test]
  public void AFieldTouchedBeforeTheLastUseOfItsGuard_IsRefused()
    => Assert.That(Problems("""
      class B {
        constructor() { /** @type {int32[]} */ this.v = [1, 2]; }
        /** @param {B} other @returns {int32} */
        mix(other) {
          /** @type {int32[]} */
          const s = other.v;
          this.v = [s[0] + 1];
          return s[1];
        }
      }
      /** @param {int32} k @returns {int32} */
      export function run(k) { const a = new B(); const b = new B(); const all = [a, b]; return all[0].mix(all[1]) + a.mix(a) + k; }
      """), Has.Some.Contains("a variable that names a field's array where the function touches the field otherwise while it lives"));

  [Test]
  public void AFieldReadBetweenItsVariableAndItsStore_IsNotTaken()
    => Assert.That(Problems("""
      class G {
        constructor() { /** @type {int32[]} */ this.keys = [1, 2]; }
        /** @returns {int32} */
        grow() {
          /** @type {int32[]} */
          const old = this.keys;
          const first = this.keys[0];
          this.keys = [first, first];
          return old[1];
        }
      }
      /** @param {int32} k @returns {int32} */
      export function run(k) { const g = new G(); const all = [g, g]; return all[0].grow() + all[1].grow() + k; }
      """), Has.Some.Contains("a variable that names a field's array where the function touches the field otherwise while it lives"));

  [Test]
  public void APartReadAgainAfterItsCopyIsWritten_IsRefused()
    => Assert.That(Problems("""
      class Pair {
        /** @param {int32[]} a @param {int32[]} b */
        constructor(a, b) { this.a = a; this.b = b; }
      }
      /** @param {int32[]} x @returns {Pair} */
      function split(x) { return new Pair([x[0] + 1, x[1]], [x[1], x[0]]); }
      /** @param {int32} k @returns {int32} */
      export function run(k) {
        /** @type {int32[]} */
        let x = [k, 2];
        const out = split(x);
        x = out.a;
        x[1] = 9;
        return x[0] + out.a[1];
      }
      """), Has.Some.Contains("given a field's array or another one, and written"));

}
