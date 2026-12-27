using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A field that code the constructor runs reads before the constructor assigns it (#3432): <c>this</c> passed to a function, a
/// method of <c>this</c> called and an arrow that captures <c>this</c> run before <c>this.n = n</c>, and read <c>undefined</c>, where the
/// import read the 0 a field of integers starts at. Such a field is the stated type or undefined, as one declared without a value
/// (#2375); one the constructor, or a method it calls as a statement, assigns before anything sees the object keeps its type.
/// Every value as node gives it.
/// </summary>
[TestFixture]
public sealed class JavaScriptEarlyFieldTests {

  private const string Source = """
    class Params {
      /** @param {int32} n @param {int32} k */
      constructor(n, k) {
        /** @type {number} */
        this.early = edge(this, [3, 5, 7, 9]);
        /** @type {int32} */
        this.n = n;
        /** @type {int32} */
        this.k = k;
      }
    }
    /** @param {Params} p @param {int32[]} t */
    function edge(p, t) { const nk = p.n - p.k; let s = 0; for (let j = 0; j < nk; ++j) s += t[j & 3]; return s + nk + 1; }
    export function run(which) { const p = which === 0 ? new Params(5, 3) : new Params(40000, 2); return p.early + 1000 * edge(p, [3, 5, 7, 9]); }
    export function late(which) { const p = which === 0 ? new Params(5, 3) : new Params(40000, 2); return edge(p, [3, 5, 7, 9]); }
    class Method {
      /** @param {int32} n */
      constructor(n) {
        /** @type {number} */
        this.first = this.peek();
        /** @type {int32} */
        this.n = n;
      }
      peek() { return this.n + 1; }
    }
    export function method(n) { return new Method(n).first; }
    export function peeked(n) { return new Method(n).peek(); }
    class Arrow {
      /** @param {int32} n */
      constructor(n) {
        const twice = () => this.n * 2;
        /** @type {number} */
        this.first = twice();
        /** @type {int32} */
        this.n = n;
      }
    }
    export function arrow(n) { return new Arrow(n).first; }
    class Before {
      /** @param {int32} n */
      constructor(n) {
        /** @type {int32} */
        this.n = n;
        /** @type {number} */
        this.first = half(this);
        /** @type {int32} */
        this.k = 3;
      }
    }
    /** @param {Before} b */
    function half(b) { return b.n >> 1; }
    export function before(n) { const b = new Before(n); return b.first + b.k; }
    class Setup {
      /** @param {int32} n */
      constructor(n) {
        this.init(n);
        /** @type {int32} */
        this.total = this.n + 1;
      }
      /** @param {int32} n */
      init(n) {
        if (n < 0) return;
        /** @type {int32} */
        this.n = n;
      }
    }
    export function setup(n) { return new Setup(n).total; }
    class Plain {
      /** @param {int32} n */
      constructor(n) {
        this.init(n);
        /** @type {int32} */
        this.total = this.n + 1;
      }
      /** @param {int32} n */
      init(n) {
        /** @type {int32} */
        this.n = n;
      }
    }
    export function plain(n) { return new Plain(n).total; }
    class Alias {
      /** @param {int32} n */
      constructor(n) {
        const self = this;
        /** @type {number} */
        this.first = self.n + 1;
        /** @type {int32} */
        this.n = n;
      }
    }
    export function alias(n) { return new Alias(n).first; }
    class Both {
      /** @param {int32} n */
      constructor(n) {
        if (n > 0) {
          /** @type {int32} */
          this.n = n;
        } else this.n = -n;
        /** @type {number} */
        this.total = this.n + 1;
      }
    }
    export function both(n) { return new Both(n).total; }
    class Thrown {
      /** @param {int32} n */
      constructor(n) {
        if (n < 0) throw new Error("negative");
        else {
          /** @type {int32} */
          this.n = n;
        }
        /** @type {number} */
        this.total = this.n + 1;
      }
    }
    export function thrown(n) { return new Thrown(n).total; }
    class Once {
      /** @param {int32} n */
      constructor(n) {
        if (n > 0) {
          /** @type {int32} */
          this.n = n;
        }
        /** @type {number} */
        this.total = this.n + 1;
      }
    }
    export function once(n) { return new Once(n).total; }
    class Getter {
      /** @param {int32} n */
      constructor(n) {
        /** @type {number} */
        this.first = this.twice;
        /** @type {int32} */
        this.n = n;
      }
      get twice() { return this.n * 2; }
    }
    export function getter(n) { return new Getter(n).first; }
    class Base {
      /** @param {int32} n */
      constructor(n) {
        /** @type {int32} */
        this.n = n;
      }
    }
    class Derived extends Base {
      /** @param {int32} n */
      constructor(n) {
        super(n);
        /** @type {number} */
        this.k = this.n + 1;
      }
    }
    export function derived(n) { return new Derived(n).k; }
    class Box {
      /** @param {Made} p */
      constructor(p) {
        /** @type {number} */
        this.v = p.n;
      }
      size() { return this.v + 1; }
    }
    /** @param {Made} p */
    function make(p) { return new Box(p).size(); }
    class Made {
      /** @param {int32} n */
      constructor(n) {
        /** @type {number} */
        this.first = make(this);
        /** @type {int32} */
        this.n = n;
      }
    }
    export function made(n) { return new Made(n).first; }
    /** @param {Passed} p */
    function peekN(p) { return p.n + 1; }
    /** @param {Passed} p @param {function(Passed): number} f */
    function apply(p, f) { return f(p); }
    class Passed {
      /** @param {int32} n */
      constructor(n) {
        /** @type {number} */
        this.first = apply(this, peekN);
        /** @type {int32} */
        this.n = n;
      }
    }
    export function passed(n) { return new Passed(n).first; }
    const Helpers = {
      /** @param {Held} p */
      read(p) { return p.n + 1; }
    };
    class Held {
      /** @param {int32} n */
      constructor(n) {
        /** @type {number} */
        this.first = Helpers.read(this);
        /** @type {int32} */
        this.n = n;
      }
    }
    export function held(n) { return new Held(n).first; }
    /** @param {int32} n */
    function Legacy(n) {
      this.twice = function () { return 2; };
      /** @type {number} */
      this.first = this.peek();
      /** @type {int32} */
      this.n = n;
    }
    Legacy.prototype.peek = function () { return this.n + 1; };
    export function legacy(n) { return new Legacy(n).first + new Legacy(n).twice(); }
    class Store {
      /** @param {int32} n */
      constructor(n) {
        this.v = n;
        /** @type {number} */
        this.first = this.k + 1;
        /** @type {int32} */
        this.k = 2;
      }
      /** @param {int32} x */
      set v(x) { this.m = x; }
    }
    export function store(n) { const s = new Store(n); return s.first; }
    """;

  private static readonly System.Lazy<IrModule> _module = new(() => {
    var imported = JavaScriptFrontend.Import("early.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    return imported.Module!;
  });

  private static IrType Field(string type, string name)
    => _module.Value.Types.OfType<IrClassType>().Single(candidate => candidate.Name == type).Fields.Single(candidate => candidate.Name == name).Type;

  private static object? Call(string function, double argument) => IrInterpreter.Call(_module.Value, function, [argument]);

  [TestCase(0)]
  [TestCase(1)]
  public void AFieldReadThroughThisHandedOnBeforeItIsStored_IsUndefined(int which)
    => Assert.That(Call("run", which), Is.NaN);

  [TestCase(0, 11d)]
  [TestCase(1, 279983d)]
  public void TheSameFieldReadOnceTheConstructorStoredIt_IsItsValue(int which, double expected)
    => Assert.That(Call("late", which), Is.EqualTo(expected));

  [TestCase("Params", "n")]
  [TestCase("Params", "k")]
  [TestCase("Setup", "n")]
  public void AFieldReadBeforeItIsDefinitelyAssigned_IsTheTypeOrUndefined(string type, string name)
    => Assert.That(Field(type, name).IsOptional, Is.True);

  [TestCase("Before", "n")]
  [TestCase("Before", "k")]
  [TestCase("Plain", "n")]
  [TestCase("Plain", "total")]
  public void AFieldAssignedBeforeAnythingReadsIt_KeepsItsType(string type, string name)
    => Assert.That(Field(type, name).IsOptional, Is.False);

  [Test]
  public void AMethodOfThisCalledBeforeTheStore_ReadsUndefined()
    => Assert.That(Call("method", 4), Is.NaN);

  [Test]
  public void TheMethodCalledOnceTheObjectIsMade_ReadsTheValue()
    => Assert.That(Call("peeked", 4), Is.EqualTo(5d));

  [Test]
  public void AnArrowThatCapturesThisCalledBeforeTheStore_ReadsUndefined()
    => Assert.That(Call("arrow", 4), Is.NaN);

  [Test]
  public void AFieldStoredBeforeThisIsHandedOn_IsItsValue()
    => Assert.That(Call("before", 9), Is.EqualTo(7d));

  [TestCase(4, 5d)]
  [TestCase(-1, double.NaN)]
  public void AMethodTheConstructorCallsThatMayReturnBeforeTheStore_LeavesTheFieldUndefined(int n, double expected)
    => Assert.That(Call("setup", n), Is.EqualTo(expected));

  [TestCase(4, 5d)]
  [TestCase(-1, 0d)]
  public void AMethodTheConstructorCallsThatAlwaysStores_AssignsTheField(int n, double expected)
    => Assert.That(Call("plain", n), Is.EqualTo(expected));

  [TestCase("alias", 4, double.NaN)]
  [TestCase("once", 4, 5d)]
  [TestCase("once", -4, double.NaN)]
  [TestCase("getter", 4, double.NaN)]
  [TestCase("made", 4, double.NaN)]
  [TestCase("passed", 4, double.NaN)]
  [TestCase("held", 4, double.NaN)]
  [TestCase("both", 4, 5d)]
  [TestCase("both", -4, 5d)]
  [TestCase("thrown", 4, 5d)]
  [TestCase("derived", 4, 5d)]
  [TestCase("legacy", 4, double.NaN)]
  [TestCase("store", 4, double.NaN)]
  public void EachWayThisReachesAReadBeforeTheStore_GivesTheValueNodeGives(string function, int n, double expected)
    => Assert.That(Call(function, n), Is.EqualTo(expected));

  [TestCase("Alias", true)]
  [TestCase("Once", true)]
  [TestCase("Getter", true)]
  [TestCase("Made", true)]
  [TestCase("Passed", true)]
  [TestCase("Held", true)]
  [TestCase("Legacy", true)]
  [TestCase("Both", false)]
  [TestCase("Thrown", false)]
  public void AFieldIsTheTypeOrUndefinedExactlyWhereSomethingMayReadItEarly(string type, bool optional)
    => Assert.That(Field(type, "n").IsOptional, Is.EqualTo(optional));

  /// <summary>
  /// A store of a property runs its setter and no getter, a read its getter and no setter, a compound assignment both (#3432): the
  /// getter of <c>tagSize</c> the base constructor's store never runs leaves <c>_tagSize</c> its type, so the base constructor's
  /// call of the overridden setter, which renews it, is admitted as before.
  /// </summary>
  private const string Accessors = """
    class Base {
      constructor() {
        /** @type {int32} */
        this.tagSize = 0;
      }
    }
    class Derived extends Base {
      /** @param {int32} least */
      constructor(least) {
        super();
        /** @type {int32} */
        this.least = least;
        /** @type {int32} */
        this._tagSize = 16;
      }
      /** @param {int32} size */
      set tagSize(size) {
        if (size !== 0) {
          if (size < this.least)
            throw new Error("too small");
        }
        this._tagSize = size ? size : 16;
      }
      /** @returns {int32} */
      get tagSize() { return this._tagSize; }
    }
    export function tag(size) { const d = new Derived(4); if (size !== 0) d.tagSize = size; return d.tagSize; }
    class Box {
      /** @param {int32} n */
      constructor(n) {
        /** @type {number} */
        this.size = grow(this) + look(this);
        /** @type {int32} */
        this.n = n;
        /** @type {int32} */
        this.n2 = n + 1;
        /** @type {int32} */
        this.w = n + 2;
        /** @type {number} */
        this.m = 0;
      }
      /** @returns {number} */
      get k() { return this.n; }
      /** @param {number} v */
      set k(v) { this.m = v + this.n2; }
      /** @returns {int32} */
      get j() { return 1; }
      /** @param {int32} v */
      set j(v) { this.m = this.w; }
    }
    /** @param {Box} b */
    function grow(b) { b.k += 1; return 3; }
    /** @param {Box} b */
    function look(b) { return b.j; }
    export function box(n) { const b = new Box(n); return b.size + b.m + b.k; }
    """;

  private static readonly System.Lazy<IrModule> _accessors = new(() => {
    var imported = JavaScriptFrontend.Import("accessors.mjs", Accessors);
    Assert.That(imported.Diagnostics, Is.Empty);
    return imported.Module!;
  });

  [TestCase("Derived", "_tagSize", false)]
  [TestCase("Derived", "least", true)]
  [TestCase("Box", "n", true)]
  [TestCase("Box", "n2", true)]
  [TestCase("Box", "w", false)]
  public void AnAccessorRunsOnlyForTheAccessItServes(string type, string name, bool optional)
    => Assert.That(_accessors.Value.Types.OfType<IrClassType>().Single(candidate => candidate.Name == type).Fields.Single(candidate => candidate.Name == name).Type.IsOptional, Is.EqualTo(optional));

  [TestCase("tag", 0, 16d)]
  [TestCase("tag", 8, 8d)]
  [TestCase("box", 4, 8d)]
  public void TheAccessorsGiveTheValuesNodeGives(string function, int argument, double expected)
    => Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_accessors.Value, function, [(double)argument])), Is.EqualTo(expected));

  /// <summary>
  /// The ways a constructor names its object other than <c>const s = this</c>, and the values of declared fields, which run before
  /// its first statement (#3432); then the names that hold another object, or read what is stored, which leave the field its type.
  /// </summary>
  private const string Names = """
    class Assigned {
      /** @param {int32} n */
      constructor(n) { let s; s = this; /** @type {number} */ this.r = s.n + 1; /** @type {int32} */ this.n = n; }
    }
    export function ofAssigned(n) { return new Assigned(n).r; }
    class Second {
      /** @param {int32} n */
      constructor(n) { const s = this, t = s; /** @type {number} */ this.r = t.n + 1; /** @type {int32} */ this.n = n; }
    }
    export function ofSecond(n) { return new Second(n).r; }
    class Chosen {
      /** @param {int32} n */
      constructor(n) { const s = n > 0 ? this : null; /** @type {number} */ this.r = s.n + 1; /** @type {int32} */ this.n = n; }
    }
    export function ofChosen(n) { return new Chosen(n).r; }
    class Later {
      /** @param {int32} n */
      constructor(n) { let s = null; s = this; /** @type {number} */ this.r = s.n + 1; /** @type {int32} */ this.n = n; }
    }
    export function ofLater(n) { return new Later(n).r; }
    class Given {
      /** @param {int32} n */
      constructor(n) { const s = same(this); /** @type {number} */ this.r = s.n + 1; /** @type {int32} */ this.n = n; }
    }
    /** @param {Given} p @returns {Given} */ function same(p) { return p; }
    export function ofGiven(n) { return new Given(n).r; }
    class Element {
      /** @param {int32} n */
      constructor(n) { const a = [this]; const s = a[0]; /** @type {number} */ this.r = s.n + 1; /** @type {int32} */ this.n = n; }
    }
    export function ofElement(n) { return new Element(n).r; }
    class Walked {
      /** @param {int32} n */
      constructor(n) { const a = [this]; /** @type {number} */ this.r = 0; for (const s of a) this.r = s.n + 1; /** @type {int32} */ this.n = n; }
    }
    export function ofWalked(n) { return new Walked(n).r; }
    class Branch {
      /** @param {int32} n */
      constructor(n) { const s = this; if (n < 0) { /** @type {int32} */ this.n = n; /** @type {number} */ this.r = g(); } else this.r = g(); this.n = n; function g() { return s.n + 1; } }
    }
    export function ofBranch(n) { return new Branch(n).r; }
    class Published {
      /** @param {int32} n */
      constructor(n) { last = this; /** @type {number} */ this.r = look(); /** @type {int32} */ this.n = n; }
    }
    /** @type {Published|null} */
    let last = null;
    function look() { return last.n + 1; }
    export function ofPublished(n) { return new Published(n).r; }
    class Fluent {
      /** @returns {Fluent} */ self() { return this; }
      /** @param {int32} n */
      constructor(n) { const s = this.self(); /** @type {number} */ this.r = s.n + 1; /** @type {int32} */ this.n = n; }
    }
    export function ofFluent(n) { return new Fluent(n).r; }
    class Function {
      /** @param {int32} n */
      constructor(n) { const s = this; const g = function () { return s.n + 1; }; /** @type {number} */ this.r = g(); /** @type {int32} */ this.n = n; }
    }
    export function ofFunction(n) { return new Function(n).r; }
    class Hoisted {
      /** @param {int32} n */
      constructor(n) { const s = this; /** @type {number} */ this.r = g(); /** @type {int32} */ this.n = n; function g() { return s.n + 1; } }
    }
    export function ofHoisted(n) { return new Hoisted(n).r; }
    class Through {
      peek() { return this.n + 1; }
      /** @param {int32} n */
      constructor(n) { const s = this; /** @type {number} */ this.r = s.peek(); /** @type {int32} */ this.n = n; }
    }
    export function ofThrough(n) { return new Through(n).r; }
    class Handed {
      /** @param {Handed} p @param {int32} n */ init(p, n) { /** @type {number} */ this.r = p.n + 1; /** @type {int32} */ this.n = n; }
      /** @param {int32} n */
      constructor(n) { this.init(this, n); }
    }
    export function ofHanded(n) { return new Handed(n).r; }
    class Initial {
      r = this.n + 1;
      /** @param {int32} n */
      constructor(n) { /** @type {int32} */ this.n = n; }
    }
    export function ofInitial(n) { return new Initial(n).r; }
    class InitialCall {
      r = this.peek(); peek() { return this.n + 1; }
      /** @param {int32} n */
      constructor(n) { /** @type {int32} */ this.n = n; }
    }
    export function ofInitialCall(n) { return new InitialCall(n).r; }
    class Copied {
      /** @param {int32} n */
      constructor(n) { const s = this; /** @type {int32} */ this.n = n; /** @type {number} */ this.r = s.n + 1; }
    }
    export function ofCopied(n) { return new Copied(n).r; }
    class Settings {
      /** @returns {Plain} */ settings() { return new Plain(3); }
      /** @param {int32} n */
      constructor(n) { const s = this.settings(); /** @type {int32} */ this.n = n; /** @type {number} */ this.r = s.n + 1; }
    }
    class Plain { /** @param {int32} n */ constructor(n) { /** @type {int32} */ this.n = n; } }
    export function ofSettings(n) { return new Settings(n).r; }
    class Holder {
      /** @param {int32} n */
      constructor(n) { const s = new Kept(this); /** @type {int32} */ this.n = n; /** @type {number} */ this.r = s.n + 1; }
    }
    class Kept { /** @param {Holder} p */ constructor(p) { /** @type {Holder} */ this.p = p; /** @type {int32} */ this.n = 6; } }
    export function ofHolder(n) { return new Holder(n).r; }
    class Read {
      /** @param {int32} n */
      constructor(n) { const s = this; /** @type {int32} */ this.k = 2; /** @type {number} */ this.r = s.k + 1; /** @type {int32} */ this.n = n; }
    }
    export function ofRead(n) { return new Read(n).r; }
    """;

  private static readonly System.Lazy<IrModule> _names = new(() => {
    var imported = JavaScriptFrontend.Import("names.mjs", Names);
    Assert.That(imported.Diagnostics, Is.Empty);
    return imported.Module!;
  });

  private static bool IsOptional(string type)
    => _names.Value.Types.OfType<IrClassType>().Single(candidate => candidate.Name == type).Fields.Single(candidate => candidate.Name == "n").Type.IsOptional;

  [TestCase("Assigned")]
  [TestCase("Second")]
  [TestCase("Chosen")]
  [TestCase("Later")]
  [TestCase("Given")]
  [TestCase("Element")]
  [TestCase("Walked")]
  [TestCase("Fluent")]
  [TestCase("Function")]
  [TestCase("Hoisted")]
  [TestCase("Branch")]
  [TestCase("Published")]
  [TestCase("Through")]
  [TestCase("Handed")]
  [TestCase("Initial")]
  [TestCase("InitialCall")]
  public void AFieldReadEarlyThroughAnyNameOfTheObject_IsUndefined(string type) {
    Assert.That(IsOptional(type), Is.True);
    Assert.That(IrInterpreter.Call(_names.Value, "of" + type, [4d]), Is.NaN);
  }

  [TestCase("Copied", 5d)]
  [TestCase("Settings", 4d)]
  [TestCase("Holder", 7d)]
  [TestCase("Read", 3d)]
  public void ANameThatReadsNothingEarly_LeavesTheFieldItsType(string type, double expected) {
    Assert.That(IsOptional(type), Is.False);
    Assert.That(IrInterpreter.Call(_names.Value, "of" + type, [4d]), Is.EqualTo(expected));
  }

}
