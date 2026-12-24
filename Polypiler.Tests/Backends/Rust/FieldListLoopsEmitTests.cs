using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A loop over a local list of fields of <c>this</c> whose rows it writes, as Blowfish and bcrypt fill their S-boxes
/// (#2891): one copy of the body per field, the list's element the field itself, where nothing after the list is
/// made may store one of those fields. Otherwise the refusal stays.
/// </summary>
[TestFixture]
public sealed class FieldListLoopsEmitTests {

  private const string Refusal = "a list of arrays other places hold, whose rows are written";

  /// <summary>A class of two tables; <paramref name="init"/> is the body of its method <c>init</c>, <paramref name="more"/> more methods.</summary>
  private static IrModule Module(string init, string more = "") => JavaScriptFrontend.Import("boxes.mjs", $$"""
    class Box {
      constructor() { this.s1 = [1, 2, 3, 4]; this.s2 = [5, 6, 7, 8]; this.s3 = [0, 0, 0, 0]; }
      /** @param {int32} x @returns {int32} */
      mix(x) { return (x + this.s1[x & 3] + this.s2[(x >> 2) & 3]) | 0; }
      {{more}}
      init() {
        let v = 1;
        {{init}}
      }
    }
    /** @returns {int32} */
    export function run() { const b = new Box(); b.init(); return b.s1[3] * 1000 + b.s2[3]; }
    """).Module!;

  private const string Fill = """
    for (let n = 0; n < boxes.length; n++) {
      const s = boxes[n];
      for (let i = 0; i < 4; i++) { v = this.mix(v); s[i] = v; }
    }
    """;

  private static string[] Problems(IrModule module) => [.. RustCrates.Check(module).Select(problem => problem.Message)];

  private static string Emitted(IrModule module) => RustCrates.ModuleText(RustCrates.Emit(module, level: OptimizationLevel.None));

  // Test design 1, happy path: the rows are the fields, written where the loop writes them.
  [Test]
  public void RowsWrittenWhileACalleeReadsTheFields_AreTheFields() {
    var module = Module("const boxes = [this.s1, this.s2];\n" + Fill);
    Assert.That(Problems(module), Is.Empty);
    var text = Emitted(module);
    // The first copy keeps the body's counter, each other one has a new one.
    Assert.That(text, Does.Contain("self.s1[i as usize] = v;"));
    Assert.That(text, Does.Contain("self.s2[i1 as usize] = v;"));
    Assert.That(text, Does.Not.Contain("boxes"));
  }

  // Test design 2, error path: a field stored after the list is made.
  [Test]
  public void FieldStoredAfterTheList_IsRefused()
    => Assert.That(Problems(Module("const boxes = [this.s1, this.s2];\nthis.s1 = [0, 0, 0, 0];\n" + Fill)), Has.Some.Contains(Refusal));

  // Test design 3, error path: a call after the list reaches a method that stores one of the fields.
  [Test]
  public void CallThatReachesAStoreOfAField_IsRefused()
    => Assert.That(Problems(Module("const boxes = [this.s1, this.s2];\nthis.reset();\n" + Fill, "reset() { this.renew(); }\nrenew() { this.s2 = [9, 9, 9, 9]; }")), Has.Some.Contains(Refusal));

  // Test design 4, error path: a call through a function value after the list.
  [Test]
  public void CallThroughAFunctionValue_IsRefused()
    => Assert.That(Problems(Module("const boxes = [this.s1, this.s2];\nconst f = () => { this.s3[0] = 1; };\nf();\n" + Fill)), Has.Some.Contains(Refusal));

  // Test design 5, error path: the list read by another index, or passed on.
  [TestCase("const boxes = [this.s1, this.s2];\nboxes[1][0] = 7;\n")]
  [TestCase("const boxes = [this.s1, this.s2];\nthis.keep(boxes);\n")]
  public void ListUsedOtherwise_IsRefused(string before)
    => Assert.That(Problems(Module(before + Fill, "/** @param {int32[][]} list */\nkeep(list) { list[0][1] = 3; }")), Has.Some.Contains(Refusal));

  // Test design 6, error path: a body that breaks.
  [Test]
  public void BodyThatBreaks_IsRefused()
    => Assert.That(Problems(Module("""
      const boxes = [this.s1, this.s2];
      for (let n = 0; n < boxes.length; n++) {
        const s = boxes[n];
        if (v > 100) break;
        for (let i = 0; i < 4; i++) { v = this.mix(v); s[i] = v; }
      }
      """)), Has.Some.Contains(Refusal));

  // Test design 7, boundaries: a list of one field, and of three - one of them a field no call reads.
  [TestCase("const boxes = [this.s2];\n", 1)]
  [TestCase("const boxes = [this.s1, this.s2, this.s3];\n", 3)]
  public void ListOfFields_HasACopyPerField(string list, int copies) {
    var module = Module(list + Fill);
    Assert.That(Problems(module), Is.Empty);
    var text = Emitted(module);
    Assert.That(text.Split("= v;").Length - 1, Is.EqualTo(copies));
  }

  // Test design 10, boundaries of a constant bound: the list's length, as bcrypt writes it, and one short of it.
  [TestCase(2, true)]
  [TestCase(1, false)]
  public void ConstantBound_IsTheLengthOrRefused(int bound, bool written) {
    var problems = Problems(Module($"const boxes = [this.s1, this.s2];\nfor (let n = 0; n < {bound}; n++) {{ const s = boxes[n]; for (let i = 0; i < 4; i++) {{ v = this.mix(v); s[i] = v; }} }}\n"));
    Assert.That(problems, written ? Is.Empty : Has.Some.Contains(Refusal));
  }

  // Test design 8, equivalence: the counter read in the body is the constant of its copy.
  [Test]
  public void CounterReadInTheBody_IsItsConstant() {
    var module = Module("""
      const boxes = [this.s1, this.s2];
      for (let n = 0; n < boxes.length; n++) {
        const s = boxes[n];
        for (let i = 0; i < 4; i++) { v = this.mix(v + n); s[i] = v; }
      }
      """);
    Assert.That(Problems(module), Is.Empty);
    Assert.That(Emitted(module), Does.Not.Contain("boxes"));
  }

  /// <summary>
  /// A variable that names a field of a plain struct no call reads, written while a call takes the struct as a whole: read
  /// as the field where each use stands, since a borrow held for the variable's life would hold the struct (#2891).
  /// </summary>
  [Test]
  public void FieldNoCallReads_IsTheFieldWhileTheStructIsCalled() {
    var module = Module("const s = this.s3;\nfor (let i = 0; i < 4; i++) { v = this.mix(v); s[i] = v; }\n");
    Assert.That(Problems(module), Is.Empty);
    Assert.That(Emitted(module), Does.Contain("self.s3[i as usize] = v;"));
  }

  // Test design 9, equivalence: a list whose rows are only read stays a list.
  [Test]
  public void RowsOnlyRead_StayAList() {
    var module = Module("""
      const boxes = [this.s1, this.s2];
      for (let n = 0; n < boxes.length; n++) {
        const s = boxes[n];
        for (let i = 0; i < 4; i++) v = (v + s[i]) | 0;
      }
      this.s3[0] = v;
      """);
    Assert.That(Problems(module), Is.Empty);
    Assert.That(Emitted(module), Does.Contain("boxes"));
  }

}
