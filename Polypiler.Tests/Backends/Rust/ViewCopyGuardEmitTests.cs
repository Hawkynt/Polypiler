using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A copy from an array a field of a shared object holds that may be null (aead/orange.js, <c>state.set(this._nonce, 0)</c>):
/// the source is bound before the target, and the borrow of the field's cell it reads through is bound first, so that it
/// lives as long as the source does - <c>ply_non_null(&amp;this.nonce.borrow())</c> would drop its guard at the end of the
/// binding (E0716).
/// </summary>
[TestFixture]
public sealed class ViewCopyGuardEmitTests {

  private const string Source = """
    class Holder {
      constructor() { /** @type {uint8[]} */ this._nonce = null; }
      /** @param {uint8[]} bytes */
      set nonce(bytes) { this._nonce = bytes === null ? null : new Uint8Array(bytes); }
      /** @returns {uint8[]} */
      start() {
        const state = new Uint8Array(4);
        if (!this._nonce) throw new Error("no nonce");
        state.set(this._nonce, 1);
        return state;
      }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const h = new Holder();
      h.nonce = [k & 255, 2];
      const s = h.start();
      const g = new Holder();
      return s[1] + s[2] + s[3] + g.start().length;
    }
    """;

  private static string Emitted() => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("guard.mjs", Source).Module!));

  [Test]
  public void TheBorrowOfAFieldsCell_IsBoundBeforeTheSource() {
    var text = Emitted();
    Assert.That(text, Does.Not.Match(@"ply_non_null\(&(self|this)\.nonce\.borrow\(\)\);"));
    Assert.That(text, Does.Match(@"let (\w+) = (?:self|this)\.nonce\.borrow\(\);\s+let source = ply_non_null\(&\1\);"));
  }

}
