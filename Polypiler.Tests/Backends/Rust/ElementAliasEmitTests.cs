using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A variable that names an element of a list of arrays (#2484): read as the element where each use stands, the list
/// borrowed for that use, wherever the element stays the one the variable names; a store into it binds the list's slot
/// first. Where something may change the list or the position while the variable lives, it stays refused.
/// </summary>
[TestFixture]
public sealed class ElementAliasEmitTests {

  private static string Emitted(string source) {
    var module = JavaScriptFrontend.Import("rows.mjs", source).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  private static string[] Problems(string source)
    => [.. RustCrates.Check(JavaScriptFrontend.Import("rows.mjs", source).Module!).Select(problem => problem.Message)];

  [Test]
  public void ARowOfALocalList_IsWrittenInPlace() {
    var text = Emitted("""
      /** @param {number} n @returns {number} */
      export function f(n) { /** @type {uint8[][]} */ const t = [new Uint8Array(4), new Uint8Array(4)]; t[1][2] = n; return t[1][2]; }
      """);
    Assert.That(text, Does.Contain("let mut t: Vec<Vec<u8>> = vec![vec![0; 4], vec![0; 4]];"));
    Assert.That(text, Does.Contain("let at = ply_list_index(1, t.len());\n        t[at][2] = "));
  }

  /// <summary>A row of a local list lent to a function that writes it: the position, which reads the list's length, is bound before the list is borrowed (#2520).</summary>
  [Test]
  public void ARowOfALocalList_LentToAWriter_HasItsPositionBoundFirst() {
    var text = Emitted("""
      /** @param {uint8[]} r */
      function bump(r) { r[0] = r[0] + 1; }
      /** @param {number} n @returns {number} */
      export function f(n) { /** @type {uint8[][]} */ const t = [new Uint8Array(4), new Uint8Array(4)]; for (let j = 0; j < 2; ++j) bump(t[j]); bump(t[1]); return t[1][0] + n; }
      """);
    Assert.That(text, Does.Contain("let at = ply_list_index(j, t.len());"));
    Assert.That(text, Does.Contain("&mut t[at]"));
    Assert.That(text, Does.Not.Contain("&mut t[ply_list_index("));
  }

  [Test]
  public void ARowOfAFieldAndOfAModulesList_IsWrittenInPlace() {
    var text = Emitted("""
      const SB = [new Uint8Array(4), new Uint8Array(4)];
      class P {
        constructor() { /** @type {uint8[][]} */ this.b = [new Uint8Array(4), new Uint8Array(4)]; /** @type {number} */ this.k = 1; }
        /** @param {number} v @returns {number} */
        g(v) { this.b[this.k][2] = v; SB[1][3] = v; return this.b[1][2] + SB[1][3]; }
      }
      /** @param {number} n @returns {number} */
      export function f(n) { const p = new P(); const q = p; q.g(n); return p.g(n + 1); }
      """);
    Assert.That(text, Does.Contain("self.b.borrow().clone().borrow_mut()[at][2] = "));
    Assert.That(text, Does.Contain("SB.with(|sb| sb.borrow().clone()).borrow_mut()[at1][3] = "));
  }

  [Test]
  public void ARowNamedByAnElementOfTheData_IsSteppedInPlace() {
    var text = Emitted("""
      /** @param {number} n @returns {number} */
      export function h(n) {
        /** @type {int32[][]} */ const counts = [];
        for (let i = 0; i < 4; ++i) counts.push(new Int32Array(4));
        /** @type {uint8[]} */ const d = [1, 2, 1, 3, 1, n & 3];
        for (let i = 1; i < d.length; ++i) { /** @type {int32[]} */ const row = counts[d[i - 1]]; ++row[d[i]]; }
        return counts[1][2] * 10 + counts[2][1];
      }
      """);
    Assert.That(text, Does.Contain("let old = counts["));
    Assert.That(text, Does.Not.Contain("let row"));
  }

  [Test]
  public void ARowNamedByAnElementOfAnArrayNothingWrites_IsTheRow() {
    var text = Emitted("""
      /** @param {number} n @returns {number} */
      export function k(n) {
        /** @type {uint8[][]} */ const t = [new Uint8Array(4), new Uint8Array(4)];
        const d = new Int32Array([1, 0, 1]);
        for (let i = 0; i < d.length; ++i) { const row = t[d[i]]; row[i] = n + i; }
        return t[1][0] + t[1][2] + t[0][1];
      }
      """);
    Assert.That(text, Does.Contain("let at = ply_list_index(d[i as usize], t.len());"));
  }

  /// <summary>
  /// Boundaries (#2549): a row whose position something there may change - an element of an array of the row's type,
  /// a variable assigned after the row is named - is read at the position its declaration took, as JavaScript reads it.
  /// </summary>
  [Test]
  public void ARowNamedByAnElementOfAnArrayOfItsType_IsReadAtThePositionItWasNamedAt() {
    const string source = """
      /** @param {number} n @returns {number} */
      export function k(n) {
        /** @type {uint8[][]} */ const t = [new Uint8Array(4), new Uint8Array(4)];
        const d = new Uint8Array([1, 0, 1]);
        for (let i = 0; i < d.length; ++i) { const row = t[d[i]]; row[i] = n + i; }
        return t[1][0];
      }
      """;
    Assert.That(Problems(source), Is.Empty);
    Assert.That(Emitted(source), Does.Contain("let row_at: i32 = i32::from(d[i as usize]);"));
  }

  [Test]
  public void ARowWhosePositionChangesWhileItLives_IsReadAtThePositionItWasNamedAt() {
    const string source = """
      /** @param {number} n @returns {number} */
      export function f(n) { /** @type {uint8[][]} */ const t = [new Uint8Array(4), new Uint8Array(4)]; let k = 0; const row = t[k]; k = 1; row[2] = n; return t[0][2] + k; }
      """;
    Assert.That(Problems(source), Is.Empty);
    Assert.That(Emitted(source), Does.Contain("let row_at: i32 = k;"));
  }

  /// <summary>A row whose list is given while it lives to a function that only reads it (#2563); before, it was refused.</summary>
  [Test]
  public void ARowWhoseListIsPassedToAReaderWhileItLives_IsWrittenInPlace()
    => Assert.That(Emitted("""
      /** @param {uint8[][]} rows @returns {number} */
      function first(rows) { return rows[0][0]; }
      /** @param {number} n @returns {number} */
      export function f(n) { /** @type {uint8[][]} */ const t = [new Uint8Array(4), new Uint8Array(4)]; const row = t[1]; row[2] = first(t); row[3] = n; return t[1][3]; }
      """), Does.Contain("first(&t)"));

  /// <summary>A row of a local list named while the list is given to methods that only read it, also through another call (#2563).</summary>
  private const string Reader = """
    class C {
      /** @param {uint32[][]} t @param {number} i @returns {number} */
      deep(t, i) { DEEP }
      /** @param {uint32[][]} t @param {uint32[]} lr */
      mix(t, lr) { lr[0] = (lr[0] + t[0][0] + this.deep(t, 1)) >>> 0; }
      /** @param {number} n @returns {number} */
      run(n) {
        /** @type {uint32[][]} */
        const t = [new Uint32Array([n, 2]), new Uint32Array([3, 4])];
        /** @type {uint32[]} */
        const lr = new Uint32Array(2);
        for (let s = 0; s < 2; s++) {
          const row = t[s];
          for (let j = 0; j < 2; j++) {
            this.mix(t, lr);
            row[j] = lr[0];
          }
        }
        return t[0][0] + t[1][1];
      }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { return new C().run(n); }
    """;

  [TestCase("return t.length + t[i][1];", TestName = "ARowOfAListGivenToAReader_IsWrittenInPlace")]
  [TestCase("return i > 0 ? this.deep(t, i - 1) : t[0][1];", TestName = "ARowOfAListGivenToARecursiveReader_IsWrittenInPlace")]
  [TestCase("const r = t[i]; return r.length + r[0];", TestName = "ARowOfAListGivenToAReaderThatNamesTheRowOnce_IsWrittenInPlace")]
  public void ARowOfAListGivenToAReader_IsWrittenInPlace(string deep) {
    var text = Emitted(Reader.Replace("DEEP", deep, System.StringComparison.Ordinal));
    Assert.That(text, Does.Contain("self.mix(&t, &mut lr);"));
    Assert.That(text, Does.Contain("let at = ply_list_index(s, t.len());\n                    t[at][j as usize] = t5;"));
  }

  [TestCase("t[i][1] = 0; return t[i][0];", TestName = "ARowOfAListGivenToAWriter_IsRefused")]
  [TestCase("t[i][1]++; return t[i][0];", TestName = "ARowOfAListGivenToAStepper_IsRefused")]
  [TestCase("const r = t[i]; r[0] = 1; return 0;", TestName = "ARowOfAListGivenToAFunctionWritingARowItNames_IsRefused")]
  [TestCase("const r = t[i]; r[0]++; return 0;", TestName = "ARowOfAListGivenToAFunctionSteppingARowItNames_IsRefused")]
  [TestCase("const r = t[i]; const q = r; return q[0];", TestName = "ARowOfAListGivenToAFunctionHandingOnARowItNames_IsRefused")]
  [TestCase("let r = t[i]; r = t[0]; r[1] = 2; return 0;", TestName = "ARowOfAListGivenToAFunctionNamingTwoRows_IsRefused")]
  public void ARowOfAListGivenToAFunctionThatMayWriteIt_IsRefused(string deep)
    => Assert.That(Problems(Reader.Replace("DEEP", deep, System.StringComparison.Ordinal)), Is.Not.Empty);

  /// <summary>
  /// A row of a field's list named while a method that only reads rows of the list is called (#2563, stream/tsc-4.js): each use
  /// reads the row from the list again, so the method sees what the variable names; a method that may change the list or a row is refused.
  /// </summary>
  private const string Clocked = """
    class L {
      constructor() { /** @type {uint8[][]} */ this.regs = [new Uint8Array([1, 0, 1, 1]), new Uint8Array([0, 1, 1, 0])]; }
      /** @param {number} k @returns {number} */
      feedback(k) { FEEDBACK }
      /** @param {number} k @returns {number} */
      clock(k) {
        const reg = this.regs[k];
        const fb = this.feedback(k);
        const out = reg[3];
        for (let i = 3; i > 0; i--) reg[i] = reg[i - 1];
        reg[0] = fb;
        return out;
      }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { const l = new L(); let s = 0; for (let i = 0; i < n; ++i) s = s * 2 + l.clock(i & 1); return s; }
    """;

  [TestCase("const reg = this.regs[k]; return reg[3] ^ reg[2];", TestName = "ARowOfAFieldsListNamedWhileAMethodReadsARowThroughAVariable_IsWrittenInPlace")]
  [TestCase("return this.regs[k][3] ^ this.regs[k].length;", TestName = "ARowOfAFieldsListNamedWhileAMethodReadsARow_IsWrittenInPlace")]
  [TestCase("return this.helper(k);", TestName = "ARowOfAFieldsListNamedWhileAMethodCallsAReader_IsWrittenInPlace")]
  public void ARowOfAFieldsListNamedWhileAMethodReadsRows_IsWrittenInPlace(string feedback) {
    var source = Clocked.ReplaceLineEndings("\n").Replace("FEEDBACK", feedback, System.StringComparison.Ordinal)
      .Replace("  /** @param {number} k @returns {number} */\n  feedback(k)", "  /** @param {number} k @returns {number} */\n  helper(k) { return this.regs[k][0]; }\n  /** @param {number} k @returns {number} */\n  feedback(k)", System.StringComparison.Ordinal);
    var text = Emitted(source);
    Assert.That(text, Does.Not.Contain("let reg"), "the row is read from the list where it is used");
    Assert.That(text, Does.Contain("self.regs.borrow()"));
  }

  [TestCase("this.regs[k][0] = 1; return 0;", TestName = "ARowOfAFieldsListNamedWhileAMethodWritesARow_IsRefused")]
  [TestCase("this.regs[k][0]++; return 0;", TestName = "ARowOfAFieldsListNamedWhileAMethodStepsARow_IsRefused")]
  [TestCase("this.regs = []; return 0;", TestName = "ARowOfAFieldsListNamedWhileAMethodReplacesTheList_IsRefused")]
  [TestCase("const reg = this.regs[k]; reg[1] = 0; return 0;", TestName = "ARowOfAFieldsListNamedWhileAMethodWritesARowThroughAVariable_IsRefused")]
  public void ARowOfAFieldsListNamedWhileAMethodMayChangeIt_IsRefused(string feedback)
    => Assert.That(Problems(Clocked.Replace("FEEDBACK", feedback, System.StringComparison.Ordinal)), Is.Not.Empty);

  /// <summary>A method that names a row or the list otherwise than to read an element or count it is no reader: the row is not read from the list again where it is used.</summary>
  [TestCase("let reg = this.regs[k]; reg = this.regs[0]; return reg[0];", TestName = "ARowOfAFieldsListNamedWhileAMethodGivesItsRowVariableAnother_IsNotReadAgain")]
  [TestCase("const g = () => this.regs[k][0]; return g();", TestName = "ARowOfAFieldsListNamedWhileAMethodMakesAClosure_IsNotReadAgain")]
  [TestCase("const all = this.regs; return all.length;", TestName = "ARowOfAFieldsListNamedWhileAMethodNamesTheWholeList_IsNotReadAgain")]
  [TestCase("const reg = this.regs[k]; const other = reg; return other[0];", TestName = "ARowOfAFieldsListNamedWhileAMethodHandsTheRowOn_IsNotReadAgain")]
  public void ARowOfAFieldsListNamedWhileAMethodNamesItOtherwise_IsNotReadAgain(string feedback) {
    var source = Clocked.Replace("FEEDBACK", feedback, System.StringComparison.Ordinal);
    Assert.That(Problems(source).Length > 0 || Emitted(source).Contains("let reg", System.StringComparison.Ordinal), Is.True);
  }

  /// <summary>Two rows of a list swapped through a variable: the list is written while the variable lives, so it holds a copy of the row (#2563).</summary>
  private const string Swap = """
    /** @param {number} n @returns {number} */
    export function f(n) {
      /** @type {uint8[][]} */
      const rows = [];
      for (let i = 0; i < 3; ++i) rows[i] = [i, n];
      for (let col = 0; col < 2; ++col) {
        const pivot = col + 1;
        if (pivot !== col) {
          const temp = rows[col];
          rows[col] = rows[pivot];
          rows[pivot] = temp;
        }
      }
      return rows[0][0] * 100 + rows[1][0] * 10 + rows[2][0];
    }
    """;

  [Test]
  public void ARowSwappedThroughAVariable_IsCopiedBeforeTheListIsWritten() {
    var text = Emitted(Swap);
    Assert.That(text, Does.Contain("let temp: Vec<f64> = rows[ply_list_index(col, rows.len())].clone();"));
    Assert.That(text, Does.Contain("rows[index2] = temp;"));
  }

  /// <summary>
  /// A row of a list a list of a variable holds, <c>roundKeys[round][0][i] = v</c> of block/unicorn-a.js (#2852): the frontend
  /// binds <c>roundKeys[round][0]</c> before each store, which is read as the row where each use stands; the inner list, an element
  /// of a list, is shared, its slot bound first and borrowed for the store alone. <c>CHANGE</c> may change the outer list while the
  /// row lives.
  /// </summary>
  private const string Nested = """
    const OpCodes = {
      /** @param {int32} a @param {int32} b @returns {int32} */
      Xor32(a, b) { return (a ^ b) >>> 0; },
      /** @param {uint8} v @param {int32} n @returns {uint8} */
      RotL8(v, n) { return ((v << n) | (v >>> (8 - n))) & 0xFF; },
      /** @param {int32} a @param {int32} b @returns {int32} */
      And32(a, b) { return (a & b) >>> 0; }
    };
    /** @param {uint8[]} key @returns {uint8[][][]} */
    function expand(key) {
      /** @type {uint8[][][]} */
      const roundKeys = new Array(4);
      for (let round = 0; round < 4; round++) {
        /** @type {uint8[][]} */
        const pair = [new Uint8Array(2), new Uint8Array(2)];
        roundKeys[round] = pair;
        for (let i = 0; i < 2; i++) {
          roundKeys[round][0][i] = key[(round * 2 + i) % key.length];
          roundKeys[round][0][i] = OpCodes.Xor32(roundKeys[round][0][i], OpCodes.RotL8(key[(round + i) % key.length], OpCodes.And32(round, 7)));
          CHANGE
      roundKeys[round][1][i] = OpCodes.Xor32(roundKeys[round][1][i], OpCodes.And32(round * 17 + i * 11, 0xFF));
        }
      }
      return roundKeys;
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const r = expand([k, 2, 3, 4, 5]);
      let s = 0;
      for (let a = 0; a < 4; a++) s = s * 3 + r[a][0][1] + r[a][1][0];
      return s;
    }
    """;

  [TestCase("const roundKeys = new Array(4);", "roundKeys[round] = pair;", TestName = "ARowOfAListAListOfHolesHolds_IsWrittenInPlace")]
  [TestCase("const roundKeys = [];", "roundKeys.push(pair);", TestName = "ARowOfAListAListMadeByPushesHolds_IsWrittenInPlace")]
  public void ARowOfAListAListHolds_IsWrittenInPlace(string made, string given) {
    var text = Emitted(Nested.Replace("const roundKeys = new Array(4);", made, System.StringComparison.Ordinal)
      .Replace("roundKeys[round] = pair;", given, System.StringComparison.Ordinal).Replace("CHANGE", "", System.StringComparison.Ordinal));
    Assert.That(text, Does.Match(@"let at\d* = ply_list_index\(\s*0,\s*[^;]*round_keys\[ply_list_index\(round, round_keys\.len\(\)\)\]"));
    Assert.That(text, Does.Not.Contain("$t"));
  }

  /// <summary>
  /// The outer list given another row while a variable that names the old one lives: read as the element, the variable would
  /// write the new row. A change between two stores, each with a bind of its own, reads the new row in both.
  /// </summary>
  [TestCase("const row = keys[r][0]; keys[r] = [new Uint8Array(2), new Uint8Array(2)]; row[1] = 5;", true, TestName = "ARowOfAListAListHolds_ReplacedWhileItsVariableLives_IsRefused")]
  [TestCase("keys[r][0][1] = 5; keys[r] = [new Uint8Array(2), new Uint8Array(2)]; keys[r][0][0] = 6;", false, TestName = "ARowOfAListAListHolds_ReplacedBetweenTwoStores_IsWrittenInPlace")]
  public void ARowOfAListAListHolds_WhoseListChanges(string change, bool refused) {
    var source = """
      /** @param {int32} r @returns {int32} */
      export function f(r) {
        /** @type {uint8[][][]} */
        const keys = new Array(2);
        for (let i = 0; i < 2; i++) keys[i] = [new Uint8Array(2), new Uint8Array(2)];
        CHANGE
        return keys[r][0][1] + keys[r][0][0];
      }
      """.Replace("CHANGE", change, System.StringComparison.Ordinal);
    Assert.That(Problems(source), refused ? Has.Some.Contain("given a field's array or another one, and written") : Is.Empty);
  }

  /// <summary>Two lists of two rows each, <c>k</c>, one more, <c>l</c>, a statement or more that change <c>t</c>, and the functions these call: another in the module would hold rows itself.</summary>
  private static string Held(string body) {
    (string Name, string Text)[] helpers = [
      ("same(", "/** @param {uint8[]} a @returns {uint8[]} */ function same(a) { return a; }"),
      ("place(", "/** @param {uint8[][][]} k @param {uint8[]} a */ function place(k, a) { k[1][0] = a; }"),
      ("poke(", "/** @param {uint8[][]} p */ function poke(p) { p[0][0] = 9; }"),
      ("write(", "/** @param {uint8[][][]} k @param {uint8[]} a @returns {int32} */ function write(k, a) { k[0][0][0] = 7; return a[0]; }"),
      ("sum(", "/** @param {uint8[]} a @returns {int32} */ function sum(a) { let s = 0; for (let i = 0; i < a.length; i++) s += a[i]; return s; }"),
      ("made(", "/** @param {int32} m @returns {uint8[]} */ function made(m) { const a = new Uint8Array(2); a[0] = m; return a; }"),
      ("kept(", """
        class Box { constructor() { /** @type {uint8[]} */ this.a = new Uint8Array(2); } }
        const G = new Box();
        /** @returns {uint8[]} */ function kept() { const a = new Uint8Array(2); G.a = a; return a; }
        """)
    ];
    return string.Join("\n", helpers.Where(helper => body.Contains(helper.Name, System.StringComparison.Ordinal)).Select(helper => helper.Text)) + $$"""

      /** @param {int32} m @returns {int32} */
      export function f(m) {
        /** @type {uint8[][]} */
        const l = [new Uint8Array(2), new Uint8Array(2)];
        /** @type {uint8[][][]} */
        const k = [[new Uint8Array(2), new Uint8Array(2)], [new Uint8Array(2), new Uint8Array(2)]];
        let t = 0;
        {{body}}
        return t + l[0][0] + k[0][0][0] + k[1][0][0];
      }
      """;
  }

  private const string HeldTwice = "'a row of a list in a list, written while another place may hold it'";
  private const string Copied = "given a field's array or another one, and written";

  /// <summary>
  /// A row of a list in a list is a vector of its list in Rust, a copy wherever another place takes it: where one does, a write
  /// of the row in place would miss the other, which .NET lets see it.
  /// </summary>
  [TestCase("k[1][0] = k[0][0]; k[0][0][0] = 7;", TestName = "ARowOfAListInAList_PutIntoAnotherList_IsRefused")]
  [TestCase("k[0][0] = l[0]; k[0][0][0] = 7;", TestName = "ARowOfAListInAList_TakenFromAnotherList_IsRefused")]
  [TestCase("const a = new Uint8Array(2); k[0][0] = a; k[0][0][0] = 7; t = a[0];", TestName = "ARowOfAListInAList_ReadThroughItsVariable_IsRefused")]
  [TestCase("const a = new Uint8Array(2); k[0].push(a); k[0][2][0] = 7; t = a[0];", TestName = "ARowPushedOntoAListInAList_ReadThroughItsVariable_IsRefused")]
  [TestCase("const a = new Uint8Array(2); for (let i = 0; i < 2; i++) k[i][0] = a; k[0][0][0] = 7;", TestName = "ARowOfAListInAList_PutThereInALoop_IsRefused")]
  [TestCase("const a = new Uint8Array(2); place(k, a); k[1][0][0] = 7; t = a[0];", TestName = "ARowOfAListInAList_PutThereByAFunction_IsRefused")]
  [TestCase("k[0][0] = kept(); k[0][0][0] = 7; t = G.a[0];", TestName = "ARowOfAListInAList_ThatItsMakerKeeps_IsRefused")]
  [TestCase("k[1][0] = same(k[0][0]); k[0][0][0] = 7;", TestName = "ARowOfAListInAList_GivenBackByAFunction_IsRefused")]
  [TestCase("const c = k[0].concat(k[1]); k[0][0][0] = 7; t = c[0][0];", TestName = "ARowOfAListInAList_OfAListCopied_IsRefused")]
  [TestCase("const a = k[0][0]; k[0][0][0] = 7; k[0][0] = new Uint8Array(2); t = a[0];", TestName = "ARowOfAListInAList_ReadAfterItIsReplaced_IsRefused")]
  [TestCase("const a = m > 1 ? k[0][0] : l[0]; k[0][0][0] = 7; t = a[0];", TestName = "ARowOfAListInAList_OfAChoice_IsRefused")]
  [TestCase("const a = k[0][0]; k[0][0][0] = 7; poke(k[0]); t = a[0];", TestName = "ARowOfAListInAList_WrittenByAFunctionWhileItsVariableLives_IsRefused")]
  [TestCase("t = write(k, k[0][0]);", TestName = "ARowOfAListInAList_GivenToAFunctionThatWritesIt_IsRefused")]
  [TestCase("const v = k[0][0].subarray(0, 1); k[0][0][0] = 7; t = v[0];", TestName = "ARowOfAListInAList_SeenThroughAView_IsRefused")]
  [TestCase("for (const r of k[0]) { k[0][0][0] = 7; t += r[0]; }", TestName = "ARowOfAListInAList_WrittenWhileTheListIsWalked_IsRefused")]
  public void ARowOfAListInAList_ThatAnotherPlaceHolds_IsRefused(string body)
    => Assert.That(Problems(Held(body)), Has.Some.Contain(HeldTwice));

  /// <summary>The list in the list changed through another name of it while a variable names its row: read as the element, the variable would write the new row.</summary>
  [TestCase("const a = k[0][0]; k[0][0] = new Uint8Array(2); a[1] = 5; t = a[1];", TestName = "ARowOfAListInAList_ReplacedWhileItsVariableIsWritten_IsRefused")]
  [TestCase("const p = k[0]; const a = k[0][0]; p[0] = new Uint8Array(2); a[1] = 5; t = a[1];", TestName = "ARowOfAListInAList_ReplacedThroughAVariableOfItsList_IsRefused")]
  [TestCase("const p = k[0]; const a = p[0]; k[0][0] = new Uint8Array(2); a[1] = 5; t = a[1];", TestName = "ARowOfASharedList_ReplacedThroughTheListThatHoldsIt_IsRefused")]
  [TestCase("const p = k[0]; const a = p[0]; k[1][0] = new Uint8Array(2); a[1] = 5; t = k[0][0][1];", TestName = "ARowOfASharedList_WrittenAfterAnotherIsReplaced_IsRefused")]
  [TestCase("const a = k[0][0]; k[0].shift(); a[1] = 5; t = a[1];", TestName = "ARowOfAListInAList_TakenOutWhileItsVariableIsWritten_IsRefused")]
  public void ARowWhoseListChangesUnderAnotherName_IsRefused(string body)
    => Assert.That(Problems(Held(body)), Has.Some.Contain(Copied));

  /// <summary>A row put into another list is read before that list changes: it is copied once, from where it stands (hash/sha3.js).</summary>
  [TestCase("const a = l[m]; if (m > 0) p[0] = a; else p[1] = a;", 0, TestName = "ARowOfASharedList_PutIntoAnotherOnEitherBranch_IsCopiedOnce")]
  [TestCase("const a = l[m]; p[0] = a; t = a[0];", 1, TestName = "ARowOfASharedList_ReadAfterItIsPutIntoAnother_IsAVariable")]
  [TestCase("const a = l[m]; for (let i = 0; i < 2; i++) p[i] = a;", 1, TestName = "ARowOfASharedList_PutIntoAnotherInALoop_IsAVariable")]
  public void ARowOfASharedList_PutIntoAnother(string body, int variables) {
    var text = Emitted(Held("const p = k[0]; " + body));
    Assert.That(System.Text.RegularExpressions.Regex.Count(text, @"let a\b[^=]*="), Is.EqualTo(variables), text);
  }

  /// <summary>What only reads a row where it stands, copies its elements or puts a new array in its place leaves it to its list.</summary>
  [TestCase("const a = new Uint8Array(2); a[0] = m; k[0][0] = a; k[0][0][1] = 3;", TestName = "ARowOfAListInAList_FilledBeforeItIsPutThere_IsWrittenInPlace")]
  [TestCase("for (let i = 0; i < 2; i++) { const a = new Uint8Array(2); k[i][0] = a; } k[0][0][0] = 7;", TestName = "ARowOfAListInAList_MadeInEachRound_IsWrittenInPlace")]
  [TestCase("k[0][0] = made(m); k[0][0][0] ^= 7;", TestName = "ARowOfAListInAList_MadeByAFunction_IsWrittenInPlace")]
  [TestCase("k[0][0] = m > 1 ? new Uint8Array(2) : new Uint8Array(3); k[0][0][0] = 7;", TestName = "ARowOfAListInAList_OfAChoiceOfNewArrays_IsWrittenInPlace")]
  [TestCase("k[1][0] = k[0][0].slice(); k[0][0][0] = 7;", TestName = "ARowOfAListInAList_WhoseElementsAreCopied_IsWrittenInPlace")]
  [TestCase("k[0][0][0] = 7; t = sum(k[0][0]) + sum(k[0][1]);", TestName = "ARowOfAListInAList_ReadByAFunction_IsWrittenInPlace")]
  [TestCase("k[0][0][0] = 7; const a = k[0][0]; t = a[0] + a.length;", TestName = "ARowOfAListInAList_ReadThroughAVariableAfterTheWrites_IsWrittenInPlace")]
  [TestCase("k[0][0][0] = 7; for (const r of k[0]) t += r[0];", TestName = "ARowOfAListInAList_WalkedAfterTheWrites_IsWrittenInPlace")]
  [TestCase("k[0].push(new Uint8Array(2)); k[0][2][1] = 7;", TestName = "ARowOfAListInAList_PushedAsItIsMade_IsWrittenInPlace")]
  public void ARowOfAListInAList_ThatItsListAloneHolds_IsWrittenInPlace(string body)
    => Assert.That(Emitted(Held(body)), Does.Match(@"\.borrow_mut\(\)\[at\d*\]\["));

  /// <summary>
  /// Rows read twice in one expression where a read past the end is <c>undefined</c> (#3159, aead/photon-beetle.js): the second row
  /// is bound where it is read, after the first row's element, its variable lent for the length and the element. The counter is a double: the
  /// counter of a <c>for</c> loop is an int32, whose index needs no variable (#3196).
  /// </summary>
  private static string Rows(string read) => """
    /** @param {uint8[]} state @param {uint8[][]} rows */
    function pack(state, rows) {
      let i = 0;
      while (i < 4) { state[i >>> 1] = READ; i += 2; }
    }
    /** @param {int32} n @returns {int32} */
    export function f(n) {
      const s = new Uint8Array(2);
      /** @type {uint8[][]} */
      const rows = [];
      for (let r = 0; r < 2; ++r) rows.push(new Uint8Array(2));
      rows[1][0] = n;
      pack(s, rows);
      return s[0] + s[1];
    }
    """.Replace("READ", read, System.StringComparison.Ordinal);

  [TestCase("(rows[i >>> 1][i & 1] & 0xf) | ((rows[i >>> 1][(i + 1) & 1] & 0xf) << 4)", TestName = "TwoReadsOfOneRowInAnExpression_BindTheSecondWhereItIsRead")]
  [TestCase("rows[i >>> 1][i & 1] | rows[(i + 1) >>> 1][(i + 1) & 1]", TestName = "ReadsOfTwoRowsInAnExpression_BindTheSecondWhereItIsRead")]
  [TestCase("rows[0][i & 1] | rows[1][i & 1] | rows[0][(i + 1) & 1]", TestName = "ThreeRowReadsInAnExpression_BindEachAfterTheFirstWhereItIsRead")]
  public void RowsReadInOneExpression(string read) {
    var text = Emitted(Rows(read));
    Assert.That(text, Does.Match(@"\(\{\s+t\d+ = rows\[ply_list_index\("));
  }

  [Test]
  public void OneRowReadInAnExpression_IsBoundBeforeTheStatement()
    => Assert.That(Emitted(Rows("rows[i >>> 1][i & 1] & 0xf")), Does.Not.Match(@"\(\{\s+t\d+ = rows\["));

}
