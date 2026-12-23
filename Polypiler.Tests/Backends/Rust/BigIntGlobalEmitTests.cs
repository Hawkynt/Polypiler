using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// <c>BigInt</c>s at module level and in lists in Rust (#2502), the shape of Skein's <c>T1_FINAL</c>: a global is a
/// <c>LazyLock&lt;Mutex&lt;PlyBigInt&gt;&gt;</c> whose first value is made on first use where it reads and writes nothing,
/// read as a clone under the lock; a list is a <c>Vec&lt;PlyBigInt&gt;</c>; a store of an operation on the element it
/// replaces is written through the helper, never as a compound assignment the struct has no operator for.
/// </summary>
[TestFixture]
public sealed class BigIntGlobalEmitTests {

  private const string Source = """
    const MASK64 = 0xFFFFFFFFFFFFFFFFn;
    const T1_FINAL = 1n << 63n;
    const BIG = (1n << 70n) - 3n;
    /** @type {BigInt} */
    let counter = 5n;
    /** @type {BigInt} */
    let later;
    /** @param {number} n @returns {number} */
    export function f(n) {
      counter = (counter * 3n + BigInt(n)) % MASK64;
      later = counter + 1n;
      /** @type {BigInt[]} */
      const t = [T1_FINAL, 7n];
      t[1] &= ~T1_FINAL;
      t[0] ^= later;
      /** @type {BigInt[]} */
      const l = [];
      l.push(counter);
      l.push(BIG);
      return Number((counter ^ T1_FINAL) & 0xFFFFn) + Number(BIG % 1000n) + Number(t[1]) + Number(l[1] % 7n) + Number(t[0] & 0xFFn);
    }
    """;

  private static string Emitted() {
    var module = JavaScriptFrontend.Import("globals.mjs", Source).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  [Test]
  public void AComputedConstant_IsMadeOnFirstUse() {
    var text = Emitted();
    Assert.That(text, Does.Contain("static T1_FINAL: LazyLock<Mutex<PlyBigInt>>"));
    Assert.That(text, Does.Contain("Mutex::new(ply_big_shift(&ply_big(1), 63))"));
  }

  [Test]
  public void AGlobalWithoutAFirstValue_IsZero()
    => Assert.That(Emitted(), Does.Contain("static LATER: LazyLock<Mutex<PlyBigInt>> = LazyLock::new(|| Mutex::new(ply_big(0)));"));

  [Test]
  public void AGlobal_IsReadAsACloneAndWrittenUnderTheLock() {
    var text = Emitted();
    Assert.That(text, Does.Contain("ply_with(&COUNTER, |counter| counter.clone())"));
    Assert.That(text, Does.Contain("ply_with(&COUNTER, |counter| *counter = value);"));
  }

  [Test]
  public void AStoreOfAnOperationOnTheElement_IsNoCompoundAssignment() {
    var text = Emitted();
    Assert.That(text, Does.Contain("t[0] = ply_big_xor(&t[0], &ply_with(&LATER, |later| later.clone()));"));
    Assert.That(text, Does.Not.Contain("&="));
  }

  [Test]
  public void AListOfBigInt_IsAVectorOfTheStruct()
    => Assert.That(Emitted(), Does.Contain("let l: Vec<PlyBigInt> = vec!["));

  [Test]
  public void AFirstValueThatReadsAnotherGlobal_IsRefused() {
    var module = JavaScriptFrontend.Import("reads.mjs", """
      /** @type {BigInt} */
      let seed = 3n;
      const DOUBLE = seed * 2n;
      /** @param {number} n @returns {number} */
      export function f(n) { seed = BigInt(n); return Number(DOUBLE + seed); }
      """).Module!;
    Assert.That(RustCrates.Check(module).Select(diagnostic => diagnostic.Message), Has.Some.Contain("'a global with a computed first value'"));
  }

  /// <summary>
  /// A first value that reads only globals nothing assigns, whose own first values read nothing, is made on first use too
  /// (#2625, x25519's <c>P_MINUS_2 = P - 2n</c>; the variables are <c>let</c> here, where the file's own scope holds them); one that reads a global whose first value reads another is refused.
  /// </summary>
  [Test]
  public void AFirstValueThatReadsAGlobalNothingAssigns_IsMadeOnFirstUse() {
    var module = JavaScriptFrontend.Import("fixed.mjs", """
      /** @type {BigInt} */
      let P = (1n << 255n) - 19n;
      const P_MINUS_2 = P - 2n;
      /** @param {number} n @returns {number} */
      export function f(n) { return Number((P_MINUS_2 + BigInt(n)) % 1000n); }
      """).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Contain("static P_MINUS_2: LazyLock<Mutex<PlyBigInt>> =\n    LazyLock::new(|| Mutex::new(ply_big_sub(&ply_with(&P, |p| p.clone()), &ply_big(2))));"));
  }

  [Test]
  public void AFirstValueThatReadsAGlobalMadeFromAnother_IsRefused() {
    var module = JavaScriptFrontend.Import("chain.mjs", """
      /** @type {BigInt} */
      let A = 1n << 70n;
      /** @type {BigInt} */
      let B = A - 1n;
      const C = B - 1n;
      /** @param {number} n @returns {number} */
      export function f(n) { return Number((C + BigInt(n)) % 1000n); }
      """).Module!;
    Assert.That(RustCrates.Check(module).Select(diagnostic => diagnostic.Message), Has.Some.Contain("'a global with a computed first value'"));
  }

  /// <summary>A first value that reads a global a function assigns may differ at its first use: refused.</summary>
  [TestCase("/** @type {BigInt} */\n      let P = 1n << 70n;\n      const C = P - 1n;\n      export function reset() { P = 3n; }", TestName = "AFirstValueThatReadsAGlobalAFunctionAssigns_IsRefused")]
  public void AFirstValueThatMayDifferAtItsFirstUse_IsRefused(string globals) {
    var module = JavaScriptFrontend.Import("moving.mjs", globals + """

      /** @param {number} n @returns {number} */
      export function f(n) { return Number((C + BigInt(n)) % 1000n); }
      """).Module!;
    Assert.That(RustCrates.Check(module).Select(diagnostic => diagnostic.Message), Has.Some.Contain("'a global with a computed first value'"));
  }

  [Test]
  public void AGlobal_InAnOlderProfile_IsRefused()
    => Assert.That(RustCrates.Check(JavaScriptFrontend.Import("globals.mjs", Source).Module!, RustProfile.Rust2021).Select(diagnostic => diagnostic.Message),
      Has.Some.Contain("'a global of the type bigint ("));

}
