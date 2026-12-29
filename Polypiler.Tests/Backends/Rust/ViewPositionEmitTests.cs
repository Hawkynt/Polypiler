using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A writable view borrows its array for the whole helper call, so positions that read the array, as the clamp of
/// <c>subarray(begin, end)</c> asks for its length, are bound before the view (crypto/rfc3211wrap.js, #2845); a view only read,
/// and a view whose positions name no such array, keep their positions inline.
/// </summary>
[TestFixture]
public sealed class ViewPositionEmitTests {

  private static string Emitted(string declare, string use) {
    var module = JavaScriptFrontend.Import("view.mjs", $$"""
      /** @param {int32} n @returns {int32} */
      export function f(n) {
        {{declare}}
        const v = b.subarray(n, n + 4);
        {{use}}
        return b[n + 1] + b[0] * 10;
      }
      """).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  [TestCase("const b = new Uint8Array(8);", "&mut b,", TestName = "AWrittenViewOfAnArray_BindsItsPositionsFirst")]
  [TestCase("/** @type {uint8[]} */\n  let b = null;\n  b = new Uint8Array(8);", "ply_non_null_mut(&mut b),", TestName = "AWrittenViewOfAnArrayThatMayBeNull_BindsItsPositionsFirst")]
  public void AWrittenView_BindsThePositionsThatReadItsArray(string declare, string borrowed) {
    var text = Emitted(declare, "v.fill(7);");
    Assert.That(text, Does.Contain("let start = ").And.Contain("let length = "));
    Assert.That(text, Does.Contain("ply_view_mut(" + borrowed).Or.Contain("ply_view_mut(" + borrowed.TrimEnd(',') + ", start, length)"));
  }

  [Test]
  public void AViewOnlyRead_KeepsItsPositionsInline()
    => Assert.That(Emitted("const b = new Uint8Array(8);", "b[0] = v[1];"), Does.Not.Contain("let start = "));


  private const string Writers = """
    /** @param {uint8[]} b */
    function twice(b) { b[0] = (b[0] * 2) & 255; }
    /** @param {uint8[]} b */
    function again(b) { twice(b); }
    /** @param {uint8[]} b @returns {int32} */
    function peek(b) { return b[0]; }
    /** @param {uint8[]} b @returns {int32} */
    function look(b) { return peek(b); }
    """;

  private static string Viewed(string call)
    => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("views.mjs", Writers
      + "\n/** @returns {int32} */\nexport function run() { const s = new Uint8Array(32); s[16] = 3; const v = s.subarray(16, 32); " + call + " return s[16]; }\n").Module!));

  /// <summary>
  /// A view handed to a function that writes the view it takes, directly or through another call, is an exclusive borrow
  /// (#2861, aead/orange.js): of the variable and of the parameters on the way; one handed only to readers stays shared,
  /// though their parameters are records equal to the writers'.
  /// </summary>
  [TestCase("twice(v);", true)]
  [TestCase("again(v);", true)]
  [TestCase("look(v);", false)]
  public void ViewHandedToAWriter_IsAnExclusiveBorrow(string call, bool written) {
    var text = Viewed(call);
    Assert.That(text, written ? Does.Contain("fn twice(b: &mut [u8])") : Does.Contain("fn look(b: &[u8])").And.Contain("fn peek(b: &[u8])"), text);
    if (call.StartsWith("again", System.StringComparison.Ordinal))
      Assert.That(text, Does.Contain("fn again(b: &mut [u8])"), text);
    Assert.That(text, written ? Does.Contain("&mut ") : Does.Not.Contain("let v = &mut"), text);
  }

  /// <summary>
  /// A fill of a field's array from a position the field's length clamps, <c>this.buffer.fill(0, this.position)</c>
  /// (asymmetric/hawk.js's SHAKE256 flip, which returns its object, #3170): the position is evaluated before the statement
  /// borrows the field's cell, which it reads.
  /// </summary>
  private static string Flipped(string flip, string position = "int32", string prelude = "") {
    var module = JavaScriptFrontend.Import("view.mjs", $$"""
      {{prelude}}
      class Sponge {
        constructor() {
          /** @type {uint8[]} */
          this.buffer = new Uint8Array(8);
          /** @type {{{position}}} */
          this.position = 0;
        }
        /** @param {int32} n @returns {Sponge} */
        Flip(n) {
          this.position = n;
          {{flip}}
          this.buffer[0] = this.buffer[0] ^ 1;
          return this;
        }
      }
      /** @param {int32} n @returns {int32} */
      export function f(n) { const s = new Sponge(); s.buffer.fill(9); const t = s.Flip(n); return t.buffer[0] + s.buffer[7] * 10; }
      """).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  [Test]
  public void AFillOfASharedObjectsFieldFromAPositionItsLengthClamps_EvaluatesThePositionFirst() {
    var text = Flipped("this.buffer.fill(0, this.position);");
    var flip = text[text.IndexOf("fn flip", System.StringComparison.Ordinal)..];
    Assert.That(flip, Does.Contain("let position1"));
    Assert.That(flip.IndexOf("let position1", System.StringComparison.Ordinal), Is.LessThan(flip.IndexOf("self.buffer.borrow_mut()", System.StringComparison.Ordinal)));
  }

  [Test]
  public void AFillFromAPositionOfDoubles_ClampedByACall_EvaluatesThePositionFirst() {
    // asymmetric/hawk.js: a position of doubles is clamped by a helper function the module holds, which changes nothing.
    var text = Flipped("this.buffer.fill(0, this.position);", "number");
    var flip = text[text.IndexOf("fn flip", System.StringComparison.Ordinal)..];
    Assert.That(flip, Does.Contain("let position1"));
    Assert.That(flip.IndexOf("let position1", System.StringComparison.Ordinal), Is.LessThan(flip.IndexOf("self.buffer.borrow_mut()", System.StringComparison.Ordinal)));
  }

  [Test]
  public void AFillWhosePositionCallsAFunctionThatWrites_KeepsItsPositionInline() {
    // A function that moves the position, and one that calls it, beside the view: the position may not be read before them.
    var text = Flipped("const k = outer(this) + this.buffer.subarray(this.position).length; this.buffer[1] = k;", prelude: """
      /** @param {Sponge} s @returns {int32} */
      function bump(s) { s.position = s.position + 1; return s.position; }
      /** @param {Sponge} s @returns {int32} */
      function outer(s) { return bump(s); }
      """);
    Assert.That(text, Does.Not.Contain("let position1"));
  }

  [Test]
  public void AFillOfALocalArray_KeepsItsPositionInline()
    => Assert.That(Flipped("const b = new Uint8Array(8); b.fill(1, n); this.buffer[1] = b[2];"), Does.Not.Contain("let position1"));

  /// <summary>
  /// A position is only bound before the statement where the statement always evaluates it (#3170): under a condition it may trap
  /// where the program never reads it.
  /// </summary>
  [TestCase("const r = i < this.b.length ? this.b.slice(this.b[i], 4) : new Uint8Array(1); return r.length;", TestName = "APositionInAnArmOfAChoice_StaysThere")]
  [TestCase("const r = i < this.b.length && this.b.slice(this.b[i], 4).length > 2; return r ? 1 : 0;", TestName = "APositionBehindAnAnd_StaysThere")]
  [TestCase("const r = i >= this.b.length || this.b.slice(this.b[i], 4).length > 2; return r ? 1 : 0;", TestName = "APositionBehindAnOr_StaysThere")]
  public void APositionOnlySometimesEvaluated(string body) {
    var module = JavaScriptFrontend.Import("sometimes.mjs", $$"""
      class Box {
        constructor() { /** @type {uint8[]} */ this.b = new Uint8Array(4); }
        /** @param {int32} i @returns {int32} */
        part(i) { {{body}} }
      }
      /** @param {int32} n @returns {int32} */
      export function f(n) { return new Box().part(n); }
      """).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Not.Contain("let position"));
  }

}
