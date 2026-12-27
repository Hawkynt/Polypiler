using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A collection two variables hold in turn (#2669): a read that the variable's next value follows on every path moves the
/// collection, in a loop too; one the variable is read again after, before any new value, stays refused by name.
/// </summary>
[TestFixture]
public sealed class CollectionSwapEmitTests {

  private const string Refused = "a collection held by two variables";

  private static string[] Problems(string source)
    => [.. RustCrates.Check(JavaScriptFrontend.Import("swap.mjs", source).Module!).Select(problem => problem.Message)];

  private static string Emitted(string source) {
    var module = JavaScriptFrontend.Import("swap.mjs", source).Module!;
    Assert.That(RustCrates.Check(module).Select(problem => problem.Message), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  [TestCase("number[]", "f64")]
  [TestCase("int32[]", "i32")]
  [TestCase("uint8[]", "u8")]
  public void Halves_SwappedInALoop_AreMoved(string type, string element) {
    var text = Emitted($$"""
      /** @param {{{type}}} a @param {{{type}}} b @returns {{{type}}} */
      function mix(a, b) { const r = []; for (let i = 0; i < a.length; i++) r.push(a[i] ^ b[i]); return r; }
      /** @param {{{type}}} data */
      export function f(data) {
        /** @type {{{type}}} */ let left = data.slice(0, 2);
        /** @type {{{type}}} */ let right = data.slice(2, 4);
        for (let round = 0; round < 3; round++) { const next = mix(left, right); left = right; right = next; }
        return left.length + right.length;
      }
      """);
    Assert.That(text, Does.Contain("left = right;").And.Contain("right = next;"));
    Assert.That(text, Does.Contain($"Vec<{element}>"));
  }

  [Test]
  public void Buffers_SwappedThroughAThirdVariable_AreMoved() {
    var text = Emitted("""
      export function f(n) {
        /** @type {number[]} */ let keys = [];
        /** @type {number[]} */ let other = [];
        for (let i = 0; i < n; i++) { keys.push(i); other.push(0); }
        for (let w = 1; w < n; w *= 2) { const swap = keys; keys = other; other = swap; }
        return keys.length + other.length;
      }
      """);
    Assert.That(text, Does.Contain("= keys;").And.Contain("keys = other;").And.Contain("other = swap;"));
  }

  [TestCase("[]")]
  [TestCase("[7]")]
  public void ASwapOfAnEmptyList_OrOfOneElement_IsMoved(string initial)
    => Assert.That(Emitted($$"""
      export function f(n) { /** @type {number[]} */ let a = {{initial}}; /** @type {number[]} */ let b = [1, 2]; for (let i = 0; i < n; i++) { const t = a; a = b; b = t; } return a.length * 10 + b.length; }
      """), Does.Contain("a = b").And.Contain("b = t"), "a list nothing writes is copied, never refused");

  [Test]
  public void AVariableReadAgain_BeforeANewValue_StaysRefused()
    => Assert.That(Problems("""
      export function f() { /** @type {number[]} */ let a = [1, 2]; /** @type {number[]} */ let b = a; b.push(3); return a.length + b.length; }
      """), Has.Some.Contains(Refused));

  /// <summary>A read in a try that the variable's next value follows moves as well: b takes a's list, a a new one (#2763).</summary>
  [Test]
  public void AReadInATry_IsMoved()
    => Assert.That(Problems("""
      export function f() { /** @type {number[]} */ let a = [1, 2]; /** @type {number[]} */ let b = []; try { b = a; a = [3]; } finally { b.push(0); } return a.length + b.length + a[0]; }
      """), Has.None.Contains(Refused));

}
