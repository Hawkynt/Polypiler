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
      counter = (counter * 3n + BigInt(n)) & MASK64;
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

  [Test]
  public void AGlobal_InAnOlderProfile_IsRefused()
    => Assert.That(RustCrates.Check(JavaScriptFrontend.Import("globals.mjs", Source).Module!, RustProfile.Rust2021).Select(diagnostic => diagnostic.Message),
      Has.Some.Contain("'a global of the type bigint ("));

}
