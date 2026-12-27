using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// Shapes of the Cipher files that pass in C# and failed in Rust (#2625): a list a spread binds where it is first read
/// (block/tea.js), a rotation of two collections (compression/tunstall.js), a list reversed in place (compression/ans.js) and the bounds check of a read of a field's
/// array (block/xtea.js).
/// </summary>
[TestFixture]
public sealed class CipherGapEmitTests {

  private static string Emitted(string source) {
    var module = JavaScriptFrontend.Import("gap.mjs", source).Module!;
    Assert.That(RustCrates.Check(module).Select(problem => problem.Message), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  internal const string Spread = """
    const Ops = {
      /** @param {string} h @returns {uint8[]} */
      Hex(h) { /** @type {uint8[]} */ const r = []; for (let i = 0; i < h.length; i += 2) r.push(parseInt(h.substr(i, 2), 16)); return r; },
      /** @param {uint8} a @param {uint8} b @param {uint8} c @param {uint8} d @returns {uint32} */
      Pack(a, b, c, d) { return ((a << 24) | (b << 16) | (c << 8) | d) >>> 0; }
    };
    class T {
      constructor() {
        /** @type {uint32} */
        this.delta = Ops.Pack(...Ops.Hex("9E3779B9"));
      }
    }
    /** @param {int32} k @returns {number} */
    export function run(k) { const t = new T(); return (t.delta ^ k) >>> 0; }
    """;

  /// <summary>The list a spread binds is made once and read through its variable: the bind is no block whose value moves it.</summary>
  [Test]
  public void AListASpreadBinds_IsMadeOnce_AndReadThroughItsVariable() {
    var text = Emitted(Spread);
    Assert.That(Regex.Matches(text, @"hex\(&ply_utf16\(""9E3779B9""\)\)").Count, Is.EqualTo(1), text);
  }

  internal const string Rotation = """
    class E {
      /** @param {int32} v */
      constructor(v) { /** @type {int32} */ this.v = v; }
    }
    /** @param {E[]} entries */
    function reverseTwice(entries) {
      const n = entries.length;
      /** @type {E[]} */
      let src = entries.slice();
      /** @type {E[]} */
      let dst = new Array(n);
      for (let width = 1; width < n; width *= 2) {
        for (let k = 0; k < n; k++) dst[k] = src[n - 1 - k];
        /** @type {E[]} */
        const swap = src;
        src = dst;
        dst = swap;
      }
      for (let i = 0; i < n; i++) entries[i] = src[i];
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const e = [new E(k), new E(3), new E(9)];
      reverseTwice(e);
      return e[0].v * 100 + e[1].v * 10 + e[2].v;
    }
    """;

  /// <summary>Two collections rotated through a third, swap = src; src = dst; dst = swap, move: each read is the last before the variable is given another.</summary>
  [Test]
  public void ARotationOfTwoCollections_Moves() {
    var text = Emitted(Rotation);
    Assert.That(text, Does.Contain("= src;"), text);
    Assert.That(text, Does.Contain("src = dst;"), text);
  }

  /// <summary>A collection still read after it is given to another variable is refused as before.</summary>
  [Test]
  public void ACollectionReadAfterItIsGivenAway_IsRefused() {
    var module = JavaScriptFrontend.Import("gap.mjs", Rotation.Replace("const n = entries.length;", "const n = entries.length; let n2 = 0;")
      .Replace("const swap = src;", "const swap = src; n2 += src.length;").Replace("dst = swap;", "dst = swap; entries[0].v += n2;")).Module!;
    Assert.That(RustCrates.Check(module).Select(problem => problem.Message), Has.Some.Contain("held by two variables"));
  }

  internal const string Reversed = """
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      /** @type {int32[]} */
      const tail = [];
      tail.push(k);
      tail.push(2);
      tail.push(3);
      tail.reverse();
      let s = 0;
      for (let i = 0; i < tail.length; i++) s = s * 10 + tail[i];
      return s;
    }
    """;

  /// <summary>A list reversed in place and read after: the call that gives it back assigns it to its variable, which moves it in and out (compression/ans.js).</summary>
  [Test]
  public void AListReversedAndReadAfter_IsGivenBackToItsVariable()
    => Assert.That(Emitted(Reversed), Does.Match(@"tail = \w+\(tail\);"));

  /// <summary>A reverse in a block of its own is given back to its variable there too; one whose value is read stays a call.</summary>
  [Test]
  public void AListReversedInABlock_IsGivenBack_AndOneWhoseValueIsRead_StaysACall() {
    var text = Emitted("""
      /** @param {int32} k @returns {int32} */
      export function run(k) {
        /** @type {int32[]} */
        const tail = [];
        tail.push(k);
        tail.push(2);
        if (k > 0) tail.reverse();
        let s = 0;
        for (let i = 0; i < tail.length; i++) s = s * 10 + tail[i];
        return s + tail.reverse().length;
      }
      """);
    Assert.That(text, Does.Match(@"if k > 0 \{\n\s+tail = \w+\(tail\);"), text);
    Assert.That(text, Does.Match(@"s \+ \w+\(tail\)\.len\(\)"), text);
  }

  internal const string Stepped = """
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      /** @type {int32[]} */
      const a = [1, 2, 3, 4];
      let s = 0;
      for (let i = 0; i < 8; i++) {
        try {
          if (a[i] > k) break;
          if (a[i] === 2) continue;
          s += a[i];
        } catch (e) {
          break;
        }
      }
      return s;
    }
    """;

  /// <summary>A catch of every exception whose body breaks or continues the loop around it: the closure gives back how it ended, and the loop does that (compression/golomb-bitstream.js).</summary>
  [Test]
  public void ACatchWhoseBodyBreaksTheLoop_UnwindsAndThenBreaks() {
    var text = Emitted(Stepped);
    Assert.That(text, Does.Contain("Ok(1) => break,"), text);
    Assert.That(text, Does.Contain("Ok(2) => continue,"), text);
  }

  /// <summary>A body that breaks the loop and also returns keeps the refusal.</summary>
  [Test]
  public void ACatchWhoseBodyBreaksAndReturns_IsRefused() {
    var module = JavaScriptFrontend.Import("gap.mjs", Stepped.Replace("if (a[i] === 2) continue;", "if (a[i] === 2) return -1;")).Module!;
    Assert.That(RustCrates.Check(module).Select(problem => problem.Message), Has.Some.Contain("a catch of a class a trap belongs to"));
  }

  /// <summary>A labelled break out of the loop around the body's loop is a flag and a break of the inner loop: the closure gives back the break.</summary>
  [Test]
  public void ACatchWhoseBodyBreaksAnOuterLoop_BreaksThroughTheFlag() {
    var module = JavaScriptFrontend.Import("gap.mjs", """
      /** @param {int32} k @returns {int32} */
      export function run(k) {
        /** @type {int32[]} */
        const a = [1, 2, 3, 4];
        let s = 0;
        outer: for (let j = 0; j < 2; j++) {
          for (let i = 0; i < 8; i++) {
            try {
              if (a[i] > k) break outer;
              s += a[i];
            } catch (e) {
              s = -1;
            }
          }
        }
        return s;
      }
      """).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    var text = RustCrates.ModuleText(RustCrates.Emit(module));
    Assert.That(text, Does.Contain("jump = 1;\n                    return 1;"), text);
    Assert.That(text, Does.Contain("Ok(1) => break,"), text);
  }

  internal const string Words = """
    class X {
      constructor() {
        /** @type {uint32[]} */
        this.words = [1, 2, 3, 4];
        /** @type {uint32[]} */
        this.sums = [];
      }
      /** @param {int32} k */
      setup(k) {
        this.words = [k >>> 0, (k + 1) >>> 0, (k + 2) >>> 0, (k + 3) >>> 0];
        this.sums = new Array(8);
        /** @type {uint32} */
        let j = 0;
        for (let i = 0; i < 8; i++) {
          this.sums[i] = (j + this.words[j & 3]) >>> 0;
          j = (j + 7) >>> 0;
          this.sums[i] = (this.sums[i] + this.words[(j >>> 1) & 3]) >>> 0;
        }
      }
    }
    /** @param {int32} k @returns {number} */
    export function run(k) { const x = new X(); x.setup(k); return x.sums[7]; }
    """;

  /// <summary>The bounds check of a read of a field's array, whose variable lives in the one statement, reads the field itself.</summary>
  [Test]
  public void TheBoundsCheckOfAFieldsArray_ReadsTheField()
    => Assert.That(Emitted(Words), Does.Contain("self.words.borrow()").Or.Contain("this.words.borrow()"));

}
