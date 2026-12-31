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

  /// <summary>Called directly by a method of a type with that type's own object, <c>super.make()</c>: it is given the method's Rc (#3167).</summary>
  [Test]
  public void AMethodOfAHierarchyThatPassesItsObjectOn_CalledDirectlyWithTheCallersOwnObject_TakesItsRc() {
    var module = JavaScriptFrontend.Import("hierarchy.mjs", Source.Replace("make() { const i = new Inst(this); i.perm.S[1][0] = 7; return i; }", "make() { return super.make(); }", StringComparison.Ordinal)).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Contain("pub fn a_make(this: &Rc<A>) -> Rc<Inst> {\n    base_make(this)\n}"));
  }

  /// <summary>Called directly with another object, one of the trait: refused, as that is no Rc of a type.</summary>
  [Test]
  public void AMethodOfAHierarchyThatPassesItsObjectOn_CalledDirectlyWithAnotherObject_IsRefused() {
    var source = Source.Replace("make() { return new Inst(this); }", "make() { return new Inst(this); }\n      /** @returns {Inst} */\n      again() { return this.make(); }", StringComparison.Ordinal)
      .Replace("return b.make().run(k);", "return b.again().run(k);", StringComparison.Ordinal);
    Assert.That(RustCrates.Check(JavaScriptFrontend.Import("hierarchy.mjs", source).Module!).Select(problem => problem.Message), Has.Some.Contain("'the object of a method that is no Rc'"));
  }

  /// <summary>The test vectors of <c>permutation/simpira-v2.js</c> (#3167): a constructor of a class something derives from calls a method that makes an instance of its algorithm.</summary>
  private const string Vectors = """
    class Base {
      constructor() { /** @type {int32} */ this.size = 0; }
      /** @param {boolean} inverse @returns {Inst} */
      CreateInstance(inverse) { return null; }
    }
    class Inst {
      /** @param {Base} algorithm @param {boolean} inverse */
      constructor(algorithm, inverse) { this.algorithm = algorithm; /** @type {int32} */ this.n = algorithm.size + (inverse ? 1 : 0); }
      /** @returns {int32} */
      result() { return this.n * 2 + this.algorithm.size; }
    }
    class Alg extends Base {
      /** @param {int32} size */
      constructor(size) {
        super();
        this.size = size;
        /** @type {int32} */
        this.expected = this.compute();
      }
      /** @param {boolean} inverse @returns {Inst} */
      CreateInstance(inverse) { return new Inst(this, inverse); }
      /** @returns {int32} */
      compute() { /** @type {Inst} */ const i = this.CreateInstance(false); return i.result(); }
    }
    class Alg8 extends Alg {
      constructor() { super(8); }
    }
    /** @param {int32} k @returns {int32} */
    export function run(k) { /** @type {Alg} */ let a = new Alg(k); if (k > 3) a = new Alg8(); return a.expected + a.CreateInstance(true).result(); }
    """;

  /// <summary>The constructor takes the Rc of a type of its own, which the maker gives, and so does the method it calls.</summary>
  [Test]
  public void AConstructorThatCallsAMethodWhichPassesItsObjectOn_TakesTheMakersRc() {
    var module = JavaScriptFrontend.Import("vectors.mjs", Vectors).Module!;
    Assert.That(RustCrates.Check(module), Is.Empty);
    var text = RustCrates.ModuleText(RustCrates.Emit(module));
    Assert.That(text, Does.Contain("pub fn alg_ctor<T: Alg + 'static>(this: &Rc<T>, size: i32) {"));
    Assert.That(text, Does.Contain("pub fn alg_compute<T: Alg + 'static>(this: &Rc<T>) -> "));
    Assert.That(text, Does.Contain("alg_ctor(&this, size);"));
  }

  /// <summary>A method called directly with another object too, or by itself, stays refused by name.</summary>
  [TestCase("if (this.size > 0) { this.size = this.size - 1; return this.compute(); } return this.CreateInstance(false).result();", TestName = "AMethodThatCallsItself_IsRefused")]
  [TestCase("const other = new Alg8(); return other.compute() + this.CreateInstance(false).result();", TestName = "AnotherObjectBesideTheOwn_IsRefused")]
  public void AMethodTheConstructorRuns_NotAlwaysGivenItsCallersOwnObject(string body) {
    var source = Vectors.Replace("/** @type {Inst} */ const i = this.CreateInstance(false); return i.result();", body, StringComparison.Ordinal);
    Assert.That(source, Is.Not.EqualTo(Vectors));
    Assert.That(RustCrates.Check(JavaScriptFrontend.Import("vectors.mjs", source).Module!).Select(problem => problem.Message), Has.Some.Contain("'the object of a method that is no Rc'"));
  }

}
