using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A method of a class something derives from that passes its object on (#2475): its function takes the <c>Rc</c>
/// of a type of its own, <c>&amp;Rc&lt;T&gt;</c> with <c>T</c> sized, its slot is required of the trait and every
/// struct's implementation calls it with its own <c>Rc</c>; and an array of a shared list reached through fields,
/// <c>this.perm.S[0][0] = v</c>, written in place.
/// </summary>
[TestFixture]
public sealed class HierarchySelfEmitTests {

  private const string Source = """
    class Perm {
      constructor() { /** @type {number[][]} */ this.S = [[1, 2], [3, 4]]; }
    }
    class Inst {
      /** @param {Base} algo */
      constructor(algo) { this.algo = algo; this.perm = new Perm(); }
      /** @param {number} k @returns {number} */
      run(k) { this.perm.S[1] = [k, k + 1]; this.perm.S[0][0] = k * 3; return this.algo.n() * 100 + this.perm.S[0][0] + this.perm.S[1][1]; }
    }
    class Base {
      /** @returns {number} */
      n() { return 1; }
      /** @returns {Inst} */
      make() { return new Inst(this); }
    }
    class A extends Base { /** @returns {number} */ n() { return 2; } /** @returns {Inst} */ make() { const i = new Inst(this); i.perm.S[1][0] = 7; return i; } }
    class B extends Base { /** @returns {number} */ n() { return 3; } }
    /** @param {number} k @returns {number} */
    export function f(k) { /** @type {Base} */ let b = new B(); if (k > 0) b = new A(); return b.make().run(k); }
    """;

  private static string Emitted() => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("hierarchy.mjs", Source).Module!));

  [Test]
  public void AMethodOfAHierarchyThatPassesItsObjectOn_TakesTheRcOfASizedType() {
    Assert.That(RustCrates.Check(JavaScriptFrontend.Import("hierarchy.mjs", Source).Module!), Is.Empty);
    var text = Emitted();
    Assert.That(text, Does.Contain("pub fn base_make<T: Base + 'static>(this: &Rc<T>) -> Rc<Inst> {\n    Inst::new(Rc::<T>::clone(this))\n}"));
  }

  [Test]
  public void ItsSlot_IsRequiredOfTheTrait_AndEveryStructCallsIt() {
    var text = Emitted();
    Assert.That(text, Does.Contain("    fn make(self: Rc<Self>) -> Rc<Inst>;\n}"));
    Assert.That(text, Does.Contain("    fn make(self: Rc<Self>) -> Rc<Inst> {\n        base_make(&self)\n    }"));
    Assert.That(text, Does.Contain("    fn make(self: Rc<Self>) -> Rc<Inst> {\n        a_make(&self)\n    }"));
  }

  [Test]
  public void AnArrayOfASharedListReachedThroughFields_IsWrittenInPlace()
    => Assert.That(Emitted(), Does.Contain("let at = ply_list_index("));

  [Test]
  public void AMethodOfAHierarchyThatPassesItsObjectOn_CalledDirectly_IsRefused()
    => Assert.That(RustCrates.Check(JavaScriptFrontend.Import("hierarchy.mjs", Source.Replace("make() { const i = new Inst(this); i.perm.S[1][0] = 7; return i; }", "make() { return super.make(); }", StringComparison.Ordinal)).Module!)
      .Select(problem => problem.Message), Has.Some.Contain("'the object of a method that is no Rc'"));

}
