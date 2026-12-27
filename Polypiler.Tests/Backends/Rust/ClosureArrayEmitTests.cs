using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A new array a closure declares and writes is <c>let mut</c>: the analysis of the function's arrays sees its own statements,
/// not those of the closure the copy of <c>new Uint8Array(list)</c> is made in (compression/snappy.js, mac/skeinmac512.js).
/// </summary>
[TestFixture]
public sealed class ClosureArrayEmitTests {

  private static string Emitted(string source) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("copy.mjs", source).Module!));

  private const string Copied = """
    class Q {
      constructor() {
        /** @type {uint8[]} */
        this.buf = [];
      }
      /** @param {uint8} b */
      feed(b) { this.buf.push(b); }
      /** @param {uint8[]} input @returns {int32} */
      sum(input) { let s = 0; for (let i = 0; i < input.length; i++) s += input[i]; return s; }
      /** @returns {int32} */
      result() { return this.sum(new Uint8Array(this.buf)); }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) { const q = new Q(); q.feed(k & 255); q.feed(7); return q.result(); }
    """;

  [Test]
  public void ANewArrayAClosureWrites_IsMutable() {
    var text = Emitted(Copied);
    Assert.That(text, Does.Match(@"let mut t\d+: Vec<u8> = vec!\[0; t\d+\.len\(\)\];"), text);
  }

  /// <summary>A new array a closure only reads stays immutable (clippy's unused_mut).</summary>
  [Test]
  public void ANewArrayAClosureOnlyReads_IsNotMutable() {
    var text = Emitted("""
      /** @param {int32} k @returns {int32} */
      export function run(k) {
        const f = () => { const a = [k, 2, 3]; return a[0] + a[2]; };
        return f();
      }
      """);
    Assert.That(text, Does.Not.Contain("let mut a"), text);
  }

  /// <summary>A new array a closure steps an element of, or fills, is written too: <c>let mut</c>.</summary>
  [TestCase("a[1]++;", TestName = "ANewArrayAClosureStepsAnElementOf_IsMutable")]
  [TestCase("a.fill(k);", TestName = "ANewArrayAClosureFills_IsMutable")]
  public void ANewArrayAClosureWritesOtherwise_IsMutable(string write) {
    var text = Emitted($$"""
      /** @param {int32} k @returns {int32} */
      export function run(k) {
        const f = () => { const a = [k, 2, 3]; {{write}} return a[0] + a[1]; };
        return f();
      }
      """);
    Assert.That(text, Does.Contain("let mut a"), text);
  }

}
