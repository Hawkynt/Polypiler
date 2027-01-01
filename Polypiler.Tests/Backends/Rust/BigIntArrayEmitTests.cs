using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// Arrays of the arbitrary-precision integer in Rust (#2496), the <c>BigInt[]</c> of the Cipher corpus's 64-bit
/// algorithms: a <c>Vec&lt;PlyBigInt&gt;</c> filled with <c>ply_big(0)</c>, an element borrowed in place where an
/// operation borrows it and cloned where a variable takes it, in a variable, a field and a list of arrays.
/// </summary>
[TestFixture]
public sealed class BigIntArrayEmitTests {

  private const string Source = """
    class H {
      constructor() { /** @type {BigInt[]} */ this.h = [1n, 2n, 1180591620717411303424n]; }
      /** @param {number} n @returns {number} */
      step(n) {
        /** @type {BigInt[]} */
        const w = new Array(4);
        for (let t = 0; t < 4; ++t) w[t] = BigInt(n + t) << 40n;
        /** @type {BigInt} */
        const first = w[1];
        this.h[0] = BigInt.asUintN(64, this.h[0] + w[3] * first);
        return Number(this.h[0] & 0xFFFFn) + Number(w[0] >> 40n);
      }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { const h = new H(); return h.step(n) + h.step(n + 1); }
    /** @param {number} n @returns {number} */
    export function g(n) {
      /** @type {BigInt[][]} */
      const rows = [];
      for (let r = 0; r < 3; ++r) {
        /** @type {BigInt[]} */
        const cells = new Array(3).fill(0n);
        rows.push(cells);
        for (let c = 0; c < 3; ++c) cells[c] = BigInt(r * 3 + c + n);
      }
      return Number(rows[2][1] * rows[1][2]);
    }
    """;

  private static string Emitted() {
    var module = JavaScriptFrontend.Import("big.mjs", Source).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  [Test]
  public void ANewArrayOfBigInt_IsFilledWithZero()
    => Assert.That(Emitted(), Does.Contain("let mut w: Vec<PlyBigInt> = vec![ply_big(0); 4];"));

  [Test]
  public void AnElementAVariableTakes_IsCloned()
    => Assert.That(Emitted(), Does.Contain("let first: PlyBigInt = w[1].clone();"));

  [Test]
  public void AnElementAnOperationBorrows_IsBorrowedInPlace() {
    var text = Emitted();
    Assert.That(text, Does.Contain("ply_big_low(&w[3])"));
    Assert.That(text, Does.Contain("ply_big_shift(&w[0], -40)"));
  }

  [Test]
  public void AFieldOfBigInts_IsAVectorInItsCell()
    => Assert.That(Emitted(), Does.Contain("h: RefCell<Vec<PlyBigInt>>,"));

  [Test]
  public void AListOfArraysOfBigInt_IsAVectorOfVectors() {
    var text = Emitted();
    Assert.That(text, Does.Contain("let mut rows: Vec<Vec<PlyBigInt>> = Vec::new();"));
    Assert.That(text, Does.Contain("&rows[ply_list_index(2, rows.len())][1],"));
  }

}
