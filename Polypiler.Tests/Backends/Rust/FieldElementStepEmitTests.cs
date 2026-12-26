using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// Steps of an element of an array field (#3325): of an object shared behind <c>Rc</c>, whose field is a cell, the
/// element is read in a statement of its own before the cell is borrowed again to write it; a value step, a float
/// step and an element of a plain struct are written as before.
/// </summary>
[TestFixture]
public sealed class FieldElementStepEmitTests {

  internal const string Source = """
    class Counts {
      constructor() { this.counts = new Int32Array(4); this.weights = new Float64Array(4); this.size = 0; }
      /** @param {int32} s */
      inc(s) { if (this.counts[s] === 0) ++this.size; ++this.counts[s]; }
      /** @param {int32} s @returns {int32} */
      dec(s) { return this.counts[s]--; }
      /** @param {int32} s @returns {int32} */
      pre(s) { return ++this.counts[s]; }
      /** @param {int32} s */
      weigh(s) { this.weights[s]++; }
    }
    class Plain {
      constructor() { this.counts = new Int32Array(2); }
      /** @param {int32} s */
      inc(s) { ++this.counts[s]; }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      const all = [new Counts(), new Counts()];
      const c = all[k & 1];
      c.inc(k & 3); all[k & 1].inc(k & 3); c.inc(1);
      const was = c.dec(1);
      const now = c.pre(2);
      c.weigh(3); c.weigh(3);
      const p = new Plain(); p.inc(1); p.inc(1);
      let r = was * 1000 + now * 100 + c.size * 10 + c.weights[3];
      r = r * 10 + p.counts[1];
      return k > 8 ? r + c.counts[k] : r;
    }
    """;

  private static string Emitted() => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("steps.mjs", Source).Module!));

  [Test]
  public void AStepStatementOfASharedObjectsElement_ReadsTheElementFirst()
    => Assert.That(Emitted(), Does.Contain("let old = self.counts.borrow()[s as usize];\n        self.counts.borrow_mut()[s as usize] = old.wrapping_add(1);\n    }"));

  [Test]
  public void AStepUsedAsAValue_KeepsItsOldValueBinding() {
    var text = Emitted();
    Assert.That(text, Does.Contain("let old = self.counts.borrow_mut()[s as usize];\n            self.counts.borrow_mut()[s as usize] = old.wrapping_sub(1);\n            old"));
    Assert.That(text, Does.Contain("self.counts.borrow_mut()[s as usize] = old.wrapping_add(1);\n            old\n        }) as f64\n            + 1.0"));
  }

  [Test]
  public void AFloatStepStatement_IsOneCompoundAssignment()
    => Assert.That(Emitted(), Does.Contain("self.weights.borrow_mut()[s as usize] += 1.0;"));

  [Test]
  public void AStepOfAPlainStructsElement_IsOneAssignment()
    => Assert.That(Emitted(), Does.Contain("self.counts[s as usize] = self.counts[s as usize].wrapping_add(1);"));

}
