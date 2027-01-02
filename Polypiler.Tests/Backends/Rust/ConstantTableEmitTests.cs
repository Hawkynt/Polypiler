using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A private table nothing writes is a plain static (#4935, #3038, #3117), and a choice whose value is dropped is an
/// <c>if</c> (#2964). A table something writes or keeps stays behind its lock or is refused, as before.
/// </summary>
[TestFixture]
public sealed class ConstantTableEmitTests {

  private static IrModule CSharp(string source) {
    var imported = CSharpFrontend.Import("tables.cs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join('\n', imported.Diagnostics));
    return imported.Module!;
  }

  private static IrModule JavaScript(string source) => JavaScriptFrontend.Import("tables.mjs", source).Module!;

  private static string Emitted(IrModule module, RustProfile? profile = null) => RustCrates.ModuleText(RustCrates.Emit(module, profile));

  private static readonly string _read = Emitted(CSharp(RustConstantTableCases.Read));

  [TestCase("static MAGIC: [u8; 4] = [83, 90, 68, 68];")]
  [TestCase("static STEPS: [i32; 3] = [7, 16, 23];")]
  [TestCase("static KEYS: [u32; 3] = [1, 2, 4000000000];")]
  [TestCase("static FLAGS: [bool; 2] = [true, false];")]
  [TestCase("static HALVES: [f64; 2] = [0.5, 1.5];")]
  [TestCase("static ONE: [i32; 1] = [41];")]
  [TestCase("static SQUARES: [i32; 2] = [1, 4];")]
  [TestCase("sum(&MAGIC)")]
  [TestCase("STEPS[i as usize]")]
  [TestCase("STEPS[k as usize].wrapping_mul(STEPS[k.wrapping_add(1) as usize])")]
  [TestCase("ply_copy(&KEYS, 0, &mut k, 1, 3);")]
  [TestCase("mix(if first { &A } else { &B }, n)")]
  [TestCase("A.to_vec()")]
  public void ATableOnlyRead_IsAPlainStatic(string text) => Assert.That(_read, Does.Contain(text));

  [Test]
  public void AModuleOfTablesOnlyRead_HasNoLock() => Assert.That(_read, Does.Not.Contain("Mutex").And.Not.Contains("let s:"));

  [Test]
  public void ATableOnlyRead_NeedsNoConstMutex()
    => Assert.That(RustCrates.Check(CSharp("public static class T { private static readonly int[] Steps = { 7, 16 }; public static int F(int i) => Steps[i]; }"), RustProfile.Rust2018), Is.Empty);

  [TestCase("static COUNTS: Mutex<[i32; 2]>")]
  [TestCase("static STORED: Mutex<[i32; 2]>")]
  [TestCase("static THROUGH: Mutex<[i32; 2]>")]
  [TestCase("static BLANK: Mutex<[i32; 4]>")]
  public void ATableSomethingWrites_OrOfZeros_KeepsItsLock(string text) => Assert.That(Emitted(CSharp(RustConstantTableCases.Written)), Does.Contain(text));

  [TestCase("private static void Put(int[] a) { a[0] = 3; } public static int F() { Put(Kept); return Kept[0]; }")]
  [TestCase("private static void Put(int[] a) { a[0] = 3; } public static int F(bool b) { var o = new int[1]; Put(b ? Kept : o); return Kept[0]; }")]
  public void ATableACalleeWrites_IsRefused(string members)
    => Assert.That(RustCrates.Check(CSharp("public static class T { private static readonly int[] Kept = { 5, 6 }; " + members + " }")).Select(problem => problem.Message), Is.Not.Empty);

  [TestCase("const K = [5, 6]; /** @param {int32} i @returns {number} */ export function f(i) { let t = K; if (i > 3) t = [1, 2]; return t[i & 1]; }", TestName = "a variable with other values")]
  [TestCase("const K = [5, 6]; /** @param {int32} i @returns {number} */ export function f(i) { const rows = [K, K]; return rows[i & 1][0]; }", TestName = "a list")]
  [TestCase("const K = [5, 6]; class C { constructor() { /** @type {number[]} */ this.k = K; } at(i) { return this.k[i & 1]; } } /** @param {int32} i @returns {number} */ export function f(i) { return new C().at(i); }", TestName = "a field")]
  [TestCase("export const K = [5, 6]; /** @param {int32} i @returns {number} */ export function f(i) { return K[i & 1]; }", TestName = "an export")]
  public void ATableKeptOrExported_KeepsItsLock(string source) => Assert.That(Emitted(JavaScript(source)), Does.Contain("static K: Mutex<["));

  /// <summary>A closure the backend makes a function of takes the table as an argument, which only reads it.</summary>
  [Test]
  public void ATableAClosureReadsThroughAVariable_IsAPlainStatic()
    => Assert.That(Emitted(CSharp(RustConstantTableCases.Captured)), Does.Contain("static STEPS: [i32; 3] = [7, 16, 23];"));

  [Test]
  public void AFunctionThatReadsOnlyConstantTables_DoesNotRunTheStart() {
    var text = Emitted(JavaScript(RustConstantTableCases.Started));
    Assert.That(text, Does.Contain("static MASK: [i32; 4] = [1, 3, 7, 15];"), text);
    Assert.That(text[text.IndexOf("pub fn mask(", System.StringComparison.Ordinal)..].Split('}')[0], Does.Not.Contain("ply_load"), text);
  }

  [TestCase("    if i > 2 {\n        next(8);\n    }\n")]
  [TestCase("    if i <= 2 {\n        next(3);\n    }\n")]
  [TestCase("    if i > 2 {\n        next(8);\n    } else {\n        next(3);\n    }\n")]
  [TestCase("    AT.store(1, Ordering::Relaxed);\n    AT.load(Ordering::Relaxed)\n")]
  public void AChoiceWhoseValueIsDropped_IsAnIf(string text) => Assert.That(Emitted(CSharp(RustConstantTableCases.Dropped)), Does.Contain(text));

}
