using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// Function values the Cipher framework's block absorber needs (#2467): a field that holds one, <c>None</c>
/// until its constructor sets it; a closure of a constructor that captures its object, which then takes the
/// object's <c>Rc</c> and calls its methods on the clone the closure owns; and signatures that take and give
/// arrays - a vector of their own each - and shared lists.
/// </summary>
[TestFixture]
public sealed class FunctionValueEmitTests {

  private const string Source = """
    class Absorber {
      /** @param {function(number[]):void} process */
      constructor(process) { this._process = process; /** @type {number[]} */ this._held = [0.5, 0.5]; }
      /** @param {number} v */
      put(v) { this._held[0] = v; this._process(this._held); }
      /** @param {function(number[], number):number[][]} finalize @returns {number[][]} */
      finish(finalize) { return finalize(this._held.slice(0, 1), 1); }
    }
    class Base { constructor() { this.total = 0; } }
    class Summer extends Base {
      constructor() { super(); this._absorber = new Absorber(block => this._add(block)); }
      /** @param {number[]} block */
      _add(block) { this.total += block[0]; }
      /** @param {number} v */
      feed(v) { this._absorber.put(v); }
      /** @returns {number} */
      last() { const rows = this._absorber.finish((held, n) => [held, [n]]); return rows[1][0]; }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { const s = new Summer(); s.feed(n); return s.total + s.last(); }
    """;

  private static string Emitted(string source = Source) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("absorber.mjs", source).Module!));

  private static string[] Problems(string source) => [.. RustCrates.Check(JavaScriptFrontend.Import("absorber.mjs", source).Module!).Select(problem => problem.Message)];

  [Test]
  public void AFieldOfAFunctionValue_IsTheOptionOfItsRc() {
    var text = Emitted();
    Assert.That(text, Does.Contain("    pub process: RefCell<Option<Rc<dyn Fn(Vec<f64>)>>>,\n"));
    Assert.That(text, Does.Contain("*self.process.borrow_mut() = process.clone();"));
  }

  [Test]
  public void AFieldOfAFunctionValue_IsATypeClippyCallsComplex_AndTheCrateAllowsIt()
    => Assert.That(RustCrates.Text(RustCrates.Emit(JavaScriptFrontend.Import("absorber.mjs", Source).Module!), "src/lib.rs"), Does.Contain("clippy::type_complexity"));

  [Test]
  public void AFunctionValueGivenAnArray_GetsAVectorOfItsOwn()
    => Assert.That(Emitted(), Does.Contain("let callee = &self.process.borrow().clone();\n            let argument = self.held.borrow().clone();\n            ply_non_null(callee)(argument)"));

  [Test]
  public void AFunctionValueThatGivesAList_GivesTheSharedList()
    => Assert.That(Emitted(), Does.Contain("finalize: Rc<dyn Fn(Vec<f64>, i32) -> Rc<RefCell<Vec<Vec<f64>>>>>,"));

  [Test]
  public void AClosureOfAConstructor_ThatCapturesItsObject_OwnsAClone() {
    var text = Emitted();
    Assert.That(text, Does.Contain("pub fn summer_ctor(this: &Rc<Summer>) {"));
    Assert.That(text, Does.Contain("let this = Rc::clone(this);"));
    Assert.That(text, Does.Contain("summer_add(&this, &block);"), "a method the closure calls on its object is a call of its function");
  }

  [Test]
  public void AClosureOfAConstructorOfAClassOfNoHierarchy_OwnsACloneOfItsObject() {
    var text = Emitted("""
      class Absorber {
        /** @param {function(number):void} process */
        constructor(process) { this._process = process; }
        /** @param {number} v */
        put(v) { this._process(v); }
      }
      class Hasher {
        constructor() { this.total = 0; this._absorber = new Absorber(v => this._add(v)); }
        /** @param {number} v */
        _add(v) { this.total += v; }
        /** @param {number} v */
        feed(v) { this._absorber.put(v); }
      }
      /** @param {number} n @returns {number} */
      export function f(n) { const h = new Hasher(); h.feed(n); return h.total; }
      """);
    Assert.That(text, Does.Contain("fn init(self: &Rc<Self>) {"));
    Assert.That(text, Does.Contain("let this1 = Rc::clone(self);"));
    Assert.That(text, Does.Contain("this1.add(v);"));
  }

  [Test]
  public void AFunctionValueThatWritesTheArrayItIsGiven_IsRefused()
    => Assert.That(Problems(Source.Replace("block => this._add(block)", "block => { block[0] = 1; this._add(block); }", System.StringComparison.Ordinal)),
      Has.Some.Contain("'a function value that writes the array it is given'"));

  [Test]
  public void AnArrayThatMayBeNull_GivenToAFunctionValue_IsRefused()
    => Assert.That(Problems(Source.Replace("put(v) { this._held[0] = v; this._process(this._held); }",
      "put(v) { /** @type {number[]} */ const h = v > 0 ? this._held : null; this._process(h); }", System.StringComparison.Ordinal)),
      Has.Some.Contain("'an array that may be null given to a function value'"));

}
