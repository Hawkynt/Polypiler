using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// One array two variables hold where neither is written while both do (#3183), asymmetric/cross.js's <c>vPacked = vBar</c>
/// after <c>vBar</c> is filled, read by both until the next round gives <c>vBar</c> a new array: the second takes a copy,
/// which nothing tells apart; one declared with the array and only read while it lives borrows it, <c>let b: &amp;[u8] = &amp;a;</c>.
/// A write of either while both hold it still refuses the two owners by name.
/// </summary>
[TestFixture]
public sealed class SharedReadArrayEmitTests {

  private static string Source(string body) => $$"""
    /** @param {Uint8Array} a @returns {int32} */
    function sum(a) { let s = 0; for (let i = 0; i < a.length; ++i) s = s + a[i]; return s; }
    /** @param {Uint8Array} a */
    function set(a) { a[0] = 9; }
    /** @param {Uint8Array[]} l */
    function setFirst(l) { l[0][0] = 9; }
    class Box {
      /** @param {Uint8Array} v */
      constructor(v) { /** @type {Uint8Array} */ this.v = v; }
      /** @param {int32} x */
      put(x) { this.v[0] = x; }
    }
    /** @param {int32} n @returns {int32} */
    export function f(n) {
      /** @type {Uint8Array[]} */
      const kept = [];
      let total = 0;
      {{body}}
    }
    """;

  private static (string Text, string[] Problems) Emitted(string body) {
    var imported = JavaScriptFrontend.Import("shared.mjs", Source(body));
    Assert.That(imported.Diagnostics, Is.Empty);
    var problems = RustCrates.Check(imported.Module!).Select(problem => problem.Message).ToArray();
    return (problems.Length == 0 ? RustCrates.ModuleText(RustCrates.Emit(imported.Module!)) : "", problems);
  }

  private const string Round = "let b = new Uint8Array(1); for (let i = 0; i < n; ++i) { const a = new Uint8Array(2); a[0] = i; a[1] = 1; b = a; ";

  [TestCase("total = total + sum(a) + sum(b); } return total;", TestName = "ACopyPassedToAReader_IsACopy")]
  [TestCase("kept.push(b); total = total + a[0]; } return total + kept.length;", TestName = "ACopyKeptInAList_IsACopy")]
  [TestCase("total = total + a[1]; } return total + b[0];", TestName = "ACopyReadAfterTheLoop_IsACopy")]
  public void ACopyNeitherWritesWhileBothHoldIt_IsACopy(string rest) {
    var (text, problems) = Emitted(Round + rest);
    Assert.That(problems, Is.Empty);
    Assert.That(text, Does.Match(@"\bb = a\.(clone|to_vec)\(\);"));
  }

  [Test]
  public void ACopyReturned_IsACopy() {
    var (text, problems) = Emitted("const a = new Uint8Array(2); a[0] = n; const b = a; total = a[0] + b[0]; return total + sum(b);");
    Assert.That(problems, Is.Empty);
    Assert.That(text, Does.Match(@"let b: Vec<u8> = a\.(clone|to_vec)\(\);"));
    // Neither is written after the copy: neither needs to be mutable for it.
    Assert.That(text, Does.Not.Contain("let mut b"));
  }

  [TestCase("const b = a; total = a[0] + b[1] + sum(b) + sum(a); return total;", TestName = "ASecondVariableOnlyRead_SharesTheArray")]
  [TestCase("const b = a; total = sum(b) + a[0]; a[1] = 3; return total + a[1];", TestName = "ASecondVariableReadBeforeTheOriginalIsWritten_SharesTheArray")]
  public void ASecondVariableDeclaredWithTheArrayAndOnlyRead_SharesIt(string rest) {
    var (text, problems) = Emitted("const a = new Uint8Array(2); a[0] = n; " + rest);
    Assert.That(problems, Is.Empty);
    Assert.That(text, Does.Contain("let b: &[u8] = &a;"));
  }

  [Test]
  public void AnArrayAListKeepsWrittenThroughTheOtherVariable_IsRefusedByName() {
    // The list holds the one array of the IR: a copy pushed would not see the write.
    var (_, problems) = Emitted("const a = new Uint8Array(2); a[0] = n; const b = a; kept.push(b); total = sum(b) + a[0]; a[1] = 2; return total + kept[0][1];");
    Assert.That(problems, Has.Some.Contain("one array shared by the variables"));
  }

  [Test]
  public void ASecondVariableWhileTheOriginalIsWritten_IsRefusedByName() {
    var (_, problems) = Emitted("const a = new Uint8Array(2); a[0] = n; const b = a; a[1] = 2; return b[1];");
    Assert.That(problems, Has.Some.Contain("one array shared by the variables"));
  }

  [TestCase("a[1] = 2; total = total + b[1]; } return total;", TestName = "TheOriginalWrittenAfterTheCopy_IsRefusedByName")]
  [TestCase("b[1] = 2; total = total + a[1]; } return total;", TestName = "TheCopyWrittenAfterIt_IsRefusedByName")]
  [TestCase("set(b); total = total + a[0]; } return total;", TestName = "TheCopyHandedToAWriter_IsRefusedByName")]
  public void AWriteWhileBothHoldIt_IsRefusedByName(string rest) {
    var (_, problems) = Emitted(Round + rest);
    Assert.That(problems, Has.Some.Contain("one array shared by the variables 'a' and 'b'").Or.Some.Contain("one array shared by the variables 'b' and 'a'"));
  }

  [Test]
  public void AWriteInTheNextRoundOfAnArrayTheCopyStillHolds_IsRefusedByName() {
    var (_, problems) = Emitted("const a = new Uint8Array(2); let b = new Uint8Array(1); for (let i = 0; i < n; ++i) { a[0] = i; b = a; total = total + a[1]; } return total + b[0];");
    Assert.That(problems, Has.Some.Contain("one array shared by the variables"));
  }

  private const string Two = "const a = new Uint8Array(2); a[0] = n; const b = a; ";

  // What keeps the array holds the one array of the IR: a write through it reaches every variable, and no copy would see it.
  [TestCase("kept.push(b); kept[0][0] = 4; return sum(a) + b[1];", TestName = "AWriteOfTheListsElement_IsRefusedByName")]
  [TestCase("total = b[0]; kept.push(a); kept[0][0] = 4; return total + sum(b);", TestName = "AWriteOfTheListsElementWhileTheSecondBorrows_IsRefusedByName")]
  [TestCase("kept.push(b); const c = kept[0]; c[0] = 4; return a[0] + b[0];", TestName = "AWriteOfAVariableGivenTheListsElement_IsRefusedByName")]
  [TestCase("kept.push(b); setFirst(kept); return sum(a) + b[1];", TestName = "ACalleeThatWritesTheListsElement_IsRefusedByName")]
  [TestCase("kept.push(b); for (const r of kept) r[0] = 4; return sum(a) + b[1];", TestName = "AWriteOfTheElementOfAnEnumeration_IsRefusedByName")]
  [TestCase("const x = new Box(a); x.v[0] = 5; return sum(b);", TestName = "AWriteOfTheFieldThatKeepsIt_IsRefusedByName")]
  [TestCase("const x = new Box(a); x.put(5); return sum(b) + a[1];", TestName = "AMethodThatWritesTheFieldThatKeepsIt_IsRefusedByName")]
  public void AWriteThroughWhatKeepsTheArray_IsRefusedByName(string rest) {
    var (_, problems) = Emitted(Two + rest);
    Assert.That(problems, Has.Some.Contain("one array shared by the variables"));
  }

  [TestCase("kept.push(b); return sum(a) + b[1] + kept[0][0];", TestName = "AListThatKeepsItOnlyRead_IsNotRefused")]
  [TestCase("const w = [new Uint32Array(2)]; kept.push(b); w[0][1] = 5; return sum(a) + b[1] + w[0][1];", TestName = "AWriteOfAKeptArrayOfAnotherType_IsNotRefused")]
  [TestCase("kept.push(new Uint8Array(2)); kept[0][1] = 7; total = sum(b) + a[0]; kept.push(b); return total + kept[1][0];", TestName = "AWriteOfTheListsElementBeforeItKeepsTheArray_IsNotRefused")]
  public void AnArrayKeptThatNothingWritesWhileItIs_IsNotRefused(string rest)
    => Assert.That(Emitted(Two + rest).Problems, Is.Empty);

  // The way out of a try carries what both hold past the array the rest of the round gives the second.
  [TestCase("while (true) { b = a; try { if (n > 0) break; total += 1; } finally { total += 2; } b = new Uint8Array(3); }", TestName = "ABreakOutOfATry_IsRefusedByName")]
  [TestCase("for (let i = 0; i < 3; ++i) { b = a; try { if (i === 2) continue; total += 1; } finally { total += 2; } b = new Uint8Array(3); }", TestName = "AContinueOutOfATry_IsRefusedByName")]
  [TestCase("for (let i = 0; i < 3; ++i) { b = a; try { switch (n) { case 1: continue; default: total += 1; } } finally { total += 2; } b = new Uint8Array(3); }", TestName = "AContinueOutOfASwitchInATry_IsRefusedByName")]
  public void AJumpOutOfATryWhileBothHoldIt_IsRefusedByName(string loop) {
    var (_, problems) = Emitted("const a = new Uint8Array(2); let b = new Uint8Array(2); " + loop + " a[0] = 7; return total + b[0];");
    Assert.That(problems, Has.Some.Contain("one array shared by the variables"));
  }

  [Test]
  public void ABreakOfALoopWithinATry_IsNotRefused()
    => Assert.That(Emitted("const a = new Uint8Array(2); a[1] = 1; let b = new Uint8Array(1); for (let i = 0; i < 2; ++i) { b = a; try { for (let j = 0; j < 3; ++j) { if (j === 1) break; total += j; } } finally { total += 1; } total += b[0]; b = new Uint8Array(1); } a[0] = 3; return total + a[0] + b[0];").Problems, Is.Empty);

  [TestCase("const g = () => { a[1] = 5; return b[0]; }; return g() + a[1];", TestName = "AWriteInAClosureCalledWhileBothHoldIt_IsRefusedByName")]
  [TestCase("const g = () => { a[1] = 5; return 0; }; const b = a; return g() + b[1];", TestName = "AWriteInAClosureMadeBeforeTheCopy_IsRefusedByName")]
  public void AWriteInAClosure_IsRefusedByName(string rest) {
    var (_, problems) = Emitted("const a = new Uint8Array(2); a[0] = n; " + (rest.Contains("const b", System.StringComparison.Ordinal) ? "" : "const b = a; ") + rest);
    Assert.That(problems, Has.Some.Contain("one array shared by the variables"));
  }

}
