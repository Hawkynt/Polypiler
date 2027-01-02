using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// Global arrays used as a whole (#2668): the fill of the module initializer is a global's first value, so a global the
/// initializer only fills and reads is a table nothing writes; a copy into a global table runs while its lock holds it; a
/// variable a branch gives one of several tables reads them as one it is declared with does.
/// </summary>
[TestFixture]
public sealed class GlobalArrayWholeEmitTests {

  private const string Whole = "a global array used as a whole";

  private static string Emitted(string source) {
    var module = JavaScriptFrontend.Import("globals.mjs", source).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module));
  }

  private static string[] Problems(string source)
    => [.. RustCrates.Check(JavaScriptFrontend.Import("globals.mjs", source).Module!).Select(problem => problem.Message)];

  /// <summary>Happy path, darkcrypt-cobra128576's shape: the initializer copies a part of one table into another, which later code copies whole.</summary>
  [Test]
  public void AGlobalTheInitializerFillsFromAPart_IsCopiedWhole() {
    var text = Emitted("const S = [3, 1, 4, 1];\nconst L = S.slice(0, 3);\nconst E = S.slice(4, 4);\nexport function f() { const c = [...L]; const e = [...E]; c[0] = 9; return c[0] + L[1] + e.length; }");
    Assert.That(text, Does.Contain("ply_with(&L, |l| ply_copy(source, from, l, to, length))"));
    Assert.That(text, Does.Contain("static S: [i32; 4] = [3, 1, 4, 1];").And.Contain("&S,"));
    Assert.That(text, Does.Contain("let mut c: Vec<i32> = ply_with(&L, |l| l.to_vec());"));
    Assert.That(text, Does.Contain("static E: Mutex<[i32; 0]> = Mutex::new([0; 0]);").And.Contain("let e: Vec<i32> = ply_with(&E, |e1| e1.to_vec());"), "an empty part");
  }

  /// <summary>darkcrypt-dfc's shape: a global the initializer stores into element by element, lent whole to a function that reads it.</summary>
  [Test]
  public void AGlobalTheInitializerStoresInto_IsLentToAReader()
    => Assert.That(Emitted("const E = [11, 22, 33];\nconst KD = [E[1], E[2]];\nconst ONE = [E[0]];\n/** @param {number[]} a @param {number[]} b */\nfunction add(a, b) { return a[0] + b[b.length - 1]; }\nexport function f(y) { const x = [y, y]; return add(x, KD) + add(x, ONE); }"),
      Does.Contain("add(&x, &ply_with(&KD, |kd| kd.to_vec()))").And.Contain("&ply_with(&ONE, |one| one.to_vec())"));

  /// <summary>fugue's shape: a variable a branch gives one of two tables, then only reads.</summary>
  [Test]
  public void AVariableABranchGivesOneOfTwoTables_ReadsACopy() {
    var text = Emitted("const P = new Uint32Array([1, 2, 3]);\nconst Q = new Uint32Array([4, 5]);\nexport function f(v) { let t; if (v === 1) t = P; else t = Q; let s = 0; for (let i = 0; i < t.length; i++) s += t[i]; return s; }");
    Assert.That(text, Does.Contain("ply_with(&P, |p| p.to_vec())").And.Contain("ply_with(&Q, |q| q.to_vec())"));
  }

  /// <summary>Equivalence classes of a copy into a table outside the initializer: from another table, copied out first, and within the table itself.</summary>
  [Test]
  public void ACopyIntoATable_RunsWhileItsLockHoldsIt() {
    var module = RustCrates.Import("private static readonly int[] A = { 1, 2, 3, 4 }; private static readonly int[] B = new int[4]; public static int F(int n) { System.Array.Copy(A, 0, B, 0, n); System.Array.Copy(B, 1, B, 0, 2); A[3] = n; return B[0] + B[1]; }");
    Assert.That(RustCrates.Check(module), Is.Empty);
    var text = RustCrates.ModuleText(RustCrates.Emit(module));
    Assert.That(text, Does.Contain("let source = ply_with(&A, |a| a.to_vec());").And.Contain("ply_with(&B, |b| ply_copy(&source, from, b, to, length))"));
    Assert.That(text, Does.Contain("ply_with(&B, |b| ply_copy_within(b, 1, 0, 2));"));
  }

  /// <summary>Error path: a global the initializer hands to a function that writes it is no table nothing writes, refused by name as before.</summary>
  [Test]
  public void AGlobalTheInitializerHandsToAWriter_StaysRefused()
    => Assert.That(Problems("/** @param {number[]} a */\nfunction fill(a) { a[0] = 7; }\nconst G = [1, 2];\nfill(G);\nexport function f() { const c = [...G]; c[0] = 9; return c[0] + G[1]; }"),
      Has.Some.Contains(Whole));

  /// <summary>Error path: an initializer with a function value, which may run after the fill, keeps a global it fills refused.</summary>
  [TestCase(true)]
  [TestCase(false)]
  public void AnInitializerWithAFunctionValue_KeepsTheGlobalRefused(bool lambda) {
    var g = new IrGlobal("G", IrType.Array(IrType.I32), new IrNewArray(IrType.Array(IrType.I32), new IrConst(IrType.I32, 2)));
    var reader = new IrLambda(IrType.Function(IrType.I32), [], [], [], new IrBlock([new IrReturn(new IrArrayLoad(new IrGlobalRef(g), new IrConst(IrType.I32, 1)))]));
    var hold = new IrLocal("r", IrType.Function(IrType.I32));
    IrStmt[] fill = [new IrStore(new IrGlobalRef(g), new IrConst(IrType.I32, 0), new IrConst(IrType.I32, 5))];
    var init = new IrFunction("init", false, IrType.Void, [], lambda ? [hold] : [], new IrBlock([.. fill, .. lambda ? new IrStmt[] { new IrDeclare(hold, reader) } : [], new IrReturn(null)]));
    var copy = new IrLocal("c", IrType.Array(IrType.I32));
    var f = new IrFunction("f", true, IrType.I32, [], [copy], new IrBlock([
      new IrDeclare(copy, new IrGlobalRef(g)), new IrReturn(new IrArrayLoad(new IrLocalRef(copy), new IrConst(IrType.I32, 0)))]));
    var module = new IrModule("Globals", [init, f], []) { Globals = [g], Initializer = "init" };
    var problems = RustEmitter.Check(module, RustProfile.Default).Select(problem => problem.Message);
    Assert.That(problems.Any(problem => problem.Contains(Whole, System.StringComparison.Ordinal)), Is.EqualTo(lambda));
  }

  /// <summary>
  /// Module-level scratch arrays named by variables of a function, <c>const b = kB, c = kC;</c> (asymmetric/cross.js's KeccakF, #3182):
  /// each variable is the global wherever it stands, written and read under the global's lock.
  /// </summary>
  private static string Scratch(string body) => """
    const kB = new Int32Array(4);
    const kC = new Int32Array(2);
    /** @param {int32[]} s */
    function mix(s) {
      BODY
    }
    /** @param {int32} n @returns {int32} */
    export function f(n) { const s = new Int32Array(4); s[0] = n; mix(s); mix(s); return s[0] + s[3]; }
    """.Replace("BODY", body, System.StringComparison.Ordinal);

  [TestCase("const b = kB, c = kC;\n  for (let r = 0; r < 2; ++r) { c[0] = s[0] ^ s[1]; for (let i = 0; i < 4; ++i) b[i] = s[i] + c[0]; for (let i = 0; i < 4; ++i) s[i] = b[(i + 1) % 4]; }", TestName = "ScratchArraysNamedByVariables_AreTheGlobals")]
  [TestCase("const b = kB;\n  for (let i = 0; i < 4; ++i) b[i] = s[i];", TestName = "AScratchArrayOnlyWritten_IsTheGlobal")]
  [TestCase("const b = kB, c = kB;\n  b[0] = s[0]; s[1] = c[0];", TestName = "TwoVariablesOfOneScratchArray_AreBothTheGlobal")]
  public void ScratchArrays(string body) {
    var text = Emitted(Scratch(body));
    Assert.That(text, Does.Not.Contain("let b").And.Not.Contain("let mut b"));
  }

  [TestCase("let b = kB;\n  b = s;\n  b[0] = 1;", TestName = "AVariableOfAScratchArrayGivenAnother_StaysAVariable")]
  public void ScratchArrayVariableReassigned(string body)
    => Assert.That(Problems(Scratch(body)).Length > 0 || Emitted(Scratch(body)).Contains("let mut b", System.StringComparison.Ordinal), Is.True);

}
