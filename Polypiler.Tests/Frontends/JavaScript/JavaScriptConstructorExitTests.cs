using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A field a constructor may end without assigning (#3449): a return before the store, a branch that does not store, and a throw
/// out of the constructor once <c>this</c> is held elsewhere, by a throw or by a call that may throw, leave the field <c>undefined</c> on the object, where the import read the 0
/// a field of integers starts at. Such a field is the stated type or undefined; a throw while nothing holds the object marks
/// nothing, nor does a field every path stores. Every value as node gives it.
/// </summary>
[TestFixture]
public sealed class JavaScriptConstructorExitTests {

  private const string Source = """
    class Opt {
      /** @param {int32} n */
      constructor(n) {
        if (n < 0) return;
        /** @type {int32} */
        this.n = n;
      }
    }
    export function opt(n) { return new Opt(n).n + 1; }
    class Guarded {
      /** @param {int32} n */
      constructor(n) {
        if (n < 0) throw new Error("negative");
        /** @type {int32} */
        this.n = n;
      }
    }
    export function guarded(n) { return new Guarded(n).n + 1; }
    class After {
      /** @param {int32} n */
      constructor(n) {
        /** @type {int32} */
        this.n = n;
        if (n < 0) return;
        /** @type {int32} */
        this.k = 2;
      }
    }
    export function after(n) { const o = new After(n); return o.n + o.k; }
    class Both {
      /** @param {int32} n */
      constructor(n) {
        if (n < 0) {
          /** @type {int32} */
          this.n = 0;
          return;
        }
        this.n = n;
      }
    }
    export function both(n) { return new Both(n).n + 1; }
    class Kept {
      /** @param {int32} n @param {Kept[]} list */
      constructor(n, list) {
        list.push(this);
        if (n < 0) throw new Error("negative");
        /** @type {int32} */
        this.n = n;
      }
    }
    export function kept(n) {
      /** @type {Kept[]} */
      const list = [];
      try { const made = new Kept(n, list); list.push(made); } catch (e) { }
      return list[0].n + 1;
    }
    class Branch {
      /** @param {int32} n */
      constructor(n) {
        if (n > 0) {
          /** @type {int32} */
          this.n = n;
        }
      }
    }
    export function branch(n) { return new Branch(n).n + 1; }
    /** @param {int32} n */
    function check(n) { if (n < 0) throw new Error("negative"); return n; }
    /** @param {int32} a @param {int32} b */
    function sum(a, b) { return a + b; }
    class Listed {
      /** @param {int32} n @param {Listed[]} list */
      constructor(n, list) {
        list.push(this);
        /** @type {int32} */
        this.k = sum(n, 1);
        /** @type {int32} */
        this.m = Math.max(n, 0);
        /** @type {int32} */
        this.n = check(n);
      }
    }
    export function listed(n) {
      /** @type {Listed[]} */
      const list = [];
      try { const made = new Listed(n, list); list.push(made); } catch (e) { }
      return list[0].n + list[0].k + list[0].m;
    }
    class Frozen {
      /** @param {int32} n @param {Frozen[]} other */
      constructor(n, other) {
        /** @type {int32[]} */
        const list = [];
        Object.freeze(list);
        other.push(this);
        list.push(n);
        /** @type {int32} */
        this.n = n;
      }
    }
    export function frozen(n) {
      /** @type {Frozen[]} */
      const other = [];
      try { const made = new Frozen(n, other); other.push(made); } catch (e) { }
      return other[0].n + 1;
    }
    class Open {
      /** @param {int32} n @param {Open[]} other @param {int32[]} list */
      constructor(n, other, list) {
        other.push(this);
        list.push(n);
        /** @type {int32} */
        this.n = n;
      }
    }
    export function open(n) {
      /** @type {Open[]} */
      const other = [];
      /** @type {int32[]} */
      const list = [];
      try { const made = new Open(n, other, list); other.push(made); } catch (e) { }
      return other[0].n + 1;
    }
    class LocalList {
      /** @param {int32} n @param {LocalList[]} other */
      constructor(n, other) {
        other.push(this);
        /** @type {int32[]} */
        const parts = [];
        parts.push(n);
        /** @type {int32} */
        this.n = parts[0];
      }
    }
    export function localList(n) {
      /** @type {LocalList[]} */
      const other = [];
      const made = new LocalList(n, other);
      return made.n + other.length;
    }
    class FieldList {
      /** @param {int32} n @param {FieldList[]} other */
      constructor(n, other) {
        /** @type {int32[]} */
        this.items = [];
        other.push(this);
        this.items.push(n);
        /** @type {int32} */
        this.n = n;
      }
    }
    export function fieldList(n) {
      /** @type {FieldList[]} */
      const other = [];
      const made = new FieldList(n, other);
      return made.n + made.items.length;
    }
    """;

  private static readonly System.Lazy<IrModule> _module = new(() => {
    var imported = JavaScriptFrontend.Import("exit.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    return imported.Module!;
  });

  private static IrType Field(string type, string name)
    => _module.Value.Types.OfType<IrClassType>().Single(candidate => candidate.Name == type).Fields.Single(candidate => candidate.Name == name).Type;

  private static object? Call(string function, double argument) => IrInterpreter.Call(_module.Value, function, [argument]);

  [TestCase("opt", 4, 5d)]
  [TestCase("opt", -1, double.NaN)]
  [TestCase("guarded", 4, 5d)]
  [TestCase("after", 4, 6d)]
  [TestCase("after", -1, double.NaN)]
  [TestCase("both", 4, 5d)]
  [TestCase("both", -1, 1d)]
  [TestCase("kept", 4, 5d)]
  [TestCase("kept", -1, double.NaN)]
  [TestCase("branch", 4, 5d)]
  [TestCase("branch", -1, double.NaN)]
  [TestCase("listed", 4, 13d)]
  [TestCase("listed", -1, double.NaN)]
  [TestCase("frozen", 4, double.NaN)]
  [TestCase("frozen", -1, double.NaN)]
  [TestCase("open", 4, 5d)]
  [TestCase("open", -1, 0d)]
  [TestCase("localList", 4, 5d)]
  [TestCase("fieldList", 4, 5d)]
  public void AnObjectReadAfterItsConstructorEnded_GivesTheValueNodeGives(string function, int n, double expected)
    => Assert.That(Call(function, n), Is.EqualTo(expected));

  [Test]
  public void AThrowWhileNothingHoldsTheObject_StillThrows()
    => Assert.That(() => Call("guarded", -1), Throws.Exception);

  [TestCase("Opt", "n", true)]
  [TestCase("After", "k", true)]
  [TestCase("Kept", "n", true)]
  [TestCase("Branch", "n", true)]
  [TestCase("Listed", "n", true)]
  [TestCase("Listed", "k", false)]
  [TestCase("Listed", "m", false)]
  [TestCase("Frozen", "n", true)]
  [TestCase("Open", "n", false)]
  [TestCase("LocalList", "n", false)]
  [TestCase("FieldList", "n", true)]
  [TestCase("Guarded", "n", false)]
  [TestCase("After", "n", false)]
  [TestCase("Both", "n", false)]
  public void AFieldIsTheTypeOrUndefinedExactlyWhereTheObjectMayLeaveTheConstructorWithoutIt(string type, string name, bool optional)
    => Assert.That(Field(type, name).IsOptional, Is.EqualTo(optional));

  /// <summary>
  /// A push on an Array that reaches <c>Object.freeze</c> throws (#3477), here once <c>other</c> holds the object, so the field is the
  /// type or undefined and node gives NaN for <c>frozen</c>. The same push on an Array nothing freezes throws on nothing.
  /// </summary>
  [Test]
  public void APushOnAnArrayThatMayBeFrozen_MayThrowAndAnOrdinaryOneNot()
    => Assert.That((Field("Frozen", "n").IsOptional, Field("Open", "n").IsOptional), Is.EqualTo((true, false)));

  /// <summary>An Array that is frozen on one path only, or that the caller froze, is refused by name at the push of the constructor (#3477).</summary>
  [TestCase("if (n < 0) Object.freeze(list);")]
  [TestCase("Object.freeze(list);")]
  public void APushOnAParameterTheCallerMayFreeze_IsRefusedByName(string freeze) {
    var source = "class Held { /** @param {int32} n @param {int32[]} list */ constructor(n, list) { list.push(n); /** @type {int32} */ this.n = n; } } "
      + "export function f(n) { /** @type {int32[]} */ const list = []; " + freeze + " return new Held(n, list).n; }";
    Assert.That(JavaScriptFrontend.Import("held.mjs", source).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("push of an Array that may be frozen"));
  }

  /// <summary>
  /// What holds <c>this</c> past a failed construction (#3449): the base constructor, a setter it runs and a method of the class
  /// hold nothing where their bodies store <c>this</c> nowhere, so a setter that may throw from the base constructor marks none of
  /// the fields the derived one assigns after it; an Array of the module that <c>this</c> is pushed onto does. A throw a
  /// <c>catch</c> of the constructor catches is no exit, and what the <c>try</c> assigned is undefined after it. A method of the
  /// function the base constructor hands <c>this</c> to reads the derived field before it is assigned, as node does.
  /// </summary>
  private const string Holding = """
    class Instance {
      constructor() {
        /** @type {int32} */
        this.tagSize = 0;
      }
    }
    class Sized extends Instance {
      /** @param {int32} least */
      constructor(least) {
        super();
        /** @type {int32} */
        this.least = least;
        /** @type {int32} */
        this.KEY_SIZE = 32;
        /** @type {int32} */
        this._tag = 16;
      }
      /** @param {int32} size */
      set tagSize(size) {
        if (size !== 0) {
          if (size < this.least)
            throw new Error("too small");
        }
        this._tag = size ? size : 16;
      }
      /** @returns {int32} */
      get tagSize() { return this._tag; }
    }
    export function sized(n) { const s = new Sized(n); return s.KEY_SIZE + s.least + s.tagSize; }
    /** @type {Registered[]} */
    const registry = [];
    class Registered {
      /** @param {int32} n */
      constructor(n) {
        registry.push(this);
        this.check(n);
        /** @type {int32} */
        this.n = n;
      }
      /** @param {int32} n */
      check(n) { if (n < 0) throw new Error("negative"); }
    }
    export function registered(n) { registry.length = 0; try { const made = new Registered(n); made.check(n); } catch (e) { } return registry[0].n + 1; }
    class Tried {
      /** @param {int32} n */
      constructor(n) {
        try {
          /** @type {int32} */
          this.v = parse(n);
        } catch (e) {
        }
        /** @type {int32} */
        this.w = this.v === undefined ? -1 : this.v;
      }
    }
    /** @param {int32} n @returns {int32} */
    function parse(n) { if (n < 0) throw new Error("negative"); return n * 2; }
    export function tried(n) { return new Tried(n).w; }
    class Base {
      constructor() {
        /** @type {number} */
        this.first = describe(this);
      }
    }
    /** @param {Peeking} made @returns {number} */
    function describe(made) { return made.n + 1; }
    class Peeking extends Base {
      /** @param {int32} n */
      constructor(n) {
        super();
        /** @type {int32} */
        this.n = n;
      }
    }
    export function peeking(n) { return new Peeking(n).first; }
    """;

  private static readonly System.Lazy<IrModule> _holding = new(() => {
    var imported = JavaScriptFrontend.Import("holding.mjs", Holding);
    Assert.That(imported.Diagnostics, Is.Empty);
    return imported.Module!;
  });

  [TestCase("Sized", "KEY_SIZE", false)]
  [TestCase("Sized", "_tag", false)]
  [TestCase("Sized", "least", true)]
  [TestCase("Registered", "n", true)]
  [TestCase("Tried", "v", true)]
  [TestCase("Tried", "w", false)]
  [TestCase("Peeking", "n", true)]
  public void OnlyAnObjectSomethingOutsideHolds_LeavesAFailedConstructionWithoutItsFields(string type, string name, bool optional)
    => Assert.That(_holding.Value.Types.OfType<IrClassType>().Single(candidate => candidate.Name == type).Fields.Single(candidate => candidate.Name == name).Type.IsOptional, Is.EqualTo(optional));

  [TestCase("sized", 4, 52d)]
  [TestCase("registered", 4, 5d)]
  [TestCase("registered", -1, double.NaN)]
  [TestCase("tried", 4, 8d)]
  [TestCase("tried", -1, -1d)]
  [TestCase("peeking", 4, double.NaN)]
  public void TheHoldingCases_GiveTheValuesNodeGives(string function, int n, double expected)
    => Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_holding.Value, function, [(double)n])), Is.EqualTo(expected));

  /// <summary>
  /// An object that captures <c>this</c> holds it only where it becomes reachable from outside (#3449): an arrow handed to
  /// <c>new Absorber(…)</c>, stored in a field of <c>this</c>, holds nothing where Absorber's constructor keeps it in its own
  /// field, so the fields after it keep their int and bool even though that constructor may throw, and so does a throw of the
  /// constructor itself after the absorber is stored; a constructor that pushes the arrow onto an Array of the module before it
  /// throws lets node reach the object, whose field is then undefined.
  /// </summary>
  private const string Absorbing = """
    class Absorber {
      /** @param {int32} size @param {function(int32): int32} each */
      constructor(size, each) {
        if (!(size > 0)) throw new Error("size");
        if (typeof each !== "function") throw new Error("each");
        /** @type {int32} */
        this.size = size;
        this.each = each;
      }
      /** @param {int32} v @returns {int32} */
      feed(v) { return this.each(v); }
    }
    /** @type {function(int32): int32 []} */
    const kept = [];
    class Leaky {
      /** @param {int32} size @param {function(int32): int32} each */
      constructor(size, each) {
        kept.push(each);
        if (!(size > 0)) throw new Error("size");
        /** @type {int32} */
        this.size = size;
        this.each = each;
      }
      /** @param {int32} v @returns {int32} */
      feed(v) { return this.each(v); }
    }
    class Hashing {
      /** @param {int32} rate */
      constructor(rate) {
        /** @type {int32} */
        this._sum = 0;
        this._absorber = new Absorber(rate, v => this._take(v));
        /** @type {int32} */
        this._outputSize = 32;
        /** @type {boolean} */
        this._done = false;
      }
      /** @param {int32} v @returns {int32} */
      _take(v) { this._sum = (this._sum + v) | 0; return this._sum; }
    }
    class Leaking {
      /** @param {int32} rate */
      constructor(rate) {
        /** @type {int32} */
        this._sum = 0;
        this._absorber = new Leaky(rate, v => this._take(v));
        /** @type {int32} */
        this._outputSize = 32;
      }
      /** @param {int32} v @returns {int32} */
      _take(v) { this._sum = (this._sum + v) | 0; return this._sum; }
    }
    class Throwing {
      /** @param {int32} rate */
      constructor(rate) {
        /** @type {int32} */
        this._sum = 0;
        this._absorber = new Absorber(4, v => this._take(v));
        if (rate < 0) throw new Error("rate");
        /** @type {int32} */
        this._outputSize = 32;
      }
      /** @param {int32} v @returns {int32} */
      _take(v) { this._sum = (this._sum + v) | 0; return this._sum; }
    }
    /** @param {int32} n @returns {number} */
    export function hashing(n) { const h = new Hashing(4); h._absorber.feed(n); return h._outputSize + (h._done ? 1 : 0) + h._sum; }
    /** @param {int32} n @returns {number} */
    export function leaking(n) { kept.length = 0; try { const l = new Leaking(n); l._absorber.feed(0); } catch (e) { } return kept[0](5); }
    /** @param {int32} n @returns {number} */
    export function throwing(n) { try { const t = new Throwing(n); t._absorber.feed(1); return t._outputSize + t._sum; } catch (e) { return -1; } }
    """;

  private static readonly System.Lazy<IrModule> _absorbing = new(() => {
    var imported = JavaScriptFrontend.Import("absorbing.mjs", Absorbing);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    return imported.Module!;
  });

  private static IrType Absorbed(string type, string name)
    => _absorbing.Value.Types.OfType<IrClassType>().Single(candidate => candidate.Name == type).Fields.Single(candidate => candidate.Name == name).Type;

  [TestCase("Hashing", "_outputSize", false)]
  [TestCase("Hashing", "_done", false)]
  [TestCase("Throwing", "_outputSize", false)]
  [TestCase("Leaking", "_outputSize", true)]
  public void AnArrowOnlyAnObjectOfOurOwnKeeps_HoldsNothing(string type, string name, bool optional)
    => Assert.That(Absorbed(type, name).IsOptional, Is.EqualTo(optional));

  [Test]
  public void TheKeptFields_KeepTheirTypes()
    => Assert.That((Absorbed("Hashing", "_outputSize"), Absorbed("Hashing", "_done"), Absorbed("Throwing", "_outputSize")), Is.EqualTo((IrType.I32, IrType.Bool, IrType.I32)));

  [TestCase("hashing", 4, 36d)]
  [TestCase("hashing", 0, 32d)]
  [TestCase("leaking", 4, 5d)]
  [TestCase("leaking", -1, 5d)]
  [TestCase("throwing", 4, 33d)]
  [TestCase("throwing", -1, -1d)]
  public void TheAbsorbingCases_GiveTheValuesNodeGives(string function, int n, double expected)
    => Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_absorbing.Value, function, [n])), Is.EqualTo(expected));

  /// <summary>
  /// The equivalence classes of a capturing argument of <c>new C(…)</c>: held where C's constructor lets it or C's <c>this</c> go,
  /// where the argument is not a plain parameter of C, where the object is not kept only in a field, and where the class is not one
  /// of the file; not held where C keeps it in its own fields, inherits a constructor that does, or only tests and reads it.
  /// </summary>
  private const string Created = Absorbing + """
    class Bare extends Absorber { }
    class Spread { /** @param {function(int32): int32} [each] */ constructor(each = (v) => v) { this.each = each; } /** @param {int32} v @returns {int32} */ feed(v) { return this.each(v); } }
    class Calling { /** @param {function(int32): int32} each */ constructor(each) { this.each = each; this.init(); } init() { } /** @param {int32} v @returns {int32} */ feed(v) { return this.each(v); } }
    class Deferred { /** @param {function(int32): int32} each */ constructor(each) { this.run = () => each(1); } }
    class Checked { /** @param {function(int32): int32} each */ constructor(each) { if (each === null) throw new Error("each"); this.each = each; } /** @param {int32} v @returns {int32} */ feed(v) { return this.each(v); } }
    class Setting { /** @param {function(int32): int32} each */ constructor(each) { this.each = each; } /** @param {function(int32): int32} v */ set each(v) { kept.push(v); } }
    class Owned { /** @param {WithOwned} owner */ constructor(owner) { this.owner = owner; } }
    class Registering { /** @param {function(int32): int32} each */ constructor(each) { others.push(this); this.each = each; } /** @param {int32} v @returns {int32} */ feed(v) { return this.each(v); } }
    /** @type {Registering[]} */
    const others = [];
    class WithBare {
      /** @param {int32} n */
      constructor(n) { this._a = new Bare(4, v => this._t(v)); if (n < 0) throw new Error("n"); /** @type {int32} */ this._f = 1; }
      /** @param {int32} v @returns {int32} */
      _t(v) { return v; }
    }
    class WithSpread {
      /** @param {int32} n */
      constructor(n) { this._a = new Spread(v => this._t(v)); if (n < 0) throw new Error("n"); /** @type {int32} */ this._f = 1; }
      /** @param {int32} v @returns {int32} */
      _t(v) { return v; }
    }
    class WithCalling {
      /** @param {int32} n */
      constructor(n) { this._a = new Calling(v => this._t(v)); if (n < 0) throw new Error("n"); /** @type {int32} */ this._f = 1; }
      /** @param {int32} v @returns {int32} */
      _t(v) { return v; }
    }
    class WithDeferred {
      /** @param {int32} n */
      constructor(n) { this._a = new Deferred(v => this._t(v)); if (n < 0) throw new Error("n"); /** @type {int32} */ this._f = 1; }
      /** @param {int32} v @returns {int32} */
      _t(v) { return v; }
    }
    class WithChecked {
      /** @param {int32} n */
      constructor(n) { this._a = new Checked(v => this._t(v)); if (n < 0) throw new Error("n"); /** @type {int32} */ this._f = 1; }
      /** @param {int32} v @returns {int32} */
      _t(v) { return v; }
    }
    class WithSetting {
      /** @param {int32} n */
      constructor(n) { this._a = new Setting(v => this._t(v)); if (n < 0) throw new Error("n"); /** @type {int32} */ this._f = 1; }
      /** @param {int32} v @returns {int32} */
      _t(v) { return v; }
    }
    class WithOwned {
      /** @param {int32} n */
      constructor(n) { this._a = new Owned(this); if (n < 0) throw new Error("n"); /** @type {int32} */ this._f = 1; }
      /** @param {int32} v @returns {int32} */
      _t(v) { return v; }
    }
    class WithListing {
      /** @param {int32} n */
      constructor(n) { this._a = new Absorber(4, this === null ? (v) => v : (v) => v + 1); if (n < 0) throw new Error("n"); /** @type {int32} */ this._f = 1; }
      /** @param {int32} v @returns {int32} */
      _t(v) { return v; }
    }
    class WithRegistering {
      /** @param {int32} n */
      constructor(n) { this._a = new Registering(v => this._t(v)); if (n < 0) throw new Error("n"); /** @type {int32} */ this._f = 1; }
      /** @param {int32} v @returns {int32} */
      _t(v) { return v; }
    }
    class WithLocal {
      /** @param {int32} n */
      constructor(n) { const a = new Absorber(4, v => this._t(v)); a.feed(0); if (n < 0) throw new Error("n"); /** @type {int32} */ this._f = 1; }
      /** @param {int32} v @returns {int32} */
      _t(v) { return v; }
    }
    /** @param {int32} n @returns {number} */
    export function all(n) { let s = 0; try { s += new WithBare(n)._f; } catch (e) { } try { s += new WithSpread(n)._f; } catch (e) { } try { s += new WithCalling(n)._f; } catch (e) { } try { s += new WithDeferred(n)._f; } catch (e) { } try { s += new WithChecked(n)._f; } catch (e) { } try { s += new WithSetting(n)._f; } catch (e) { } try { s += new WithOwned(n)._f; } catch (e) { } try { s += new WithListing(n)._f; } catch (e) { } try { s += new WithRegistering(n)._f; } catch (e) { } try { s += new WithLocal(n)._f; } catch (e) { } return s; }
    """;

  private static readonly System.Lazy<IrModule> _created = new(() => {
    var imported = JavaScriptFrontend.Import("created.mjs", Created);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    return imported.Module!;
  });

  [TestCase("WithBare", false)]
  [TestCase("WithSpread", true)]
  [TestCase("WithCalling", true)]
  [TestCase("WithDeferred", true)]
  [TestCase("WithChecked", false)]
  [TestCase("WithSetting", true)]
  [TestCase("WithOwned", false)]
  [TestCase("WithListing", true)]
  [TestCase("WithRegistering", true)]
  [TestCase("WithLocal", true)]
  public void ACapturingArgumentOfANewObject_HoldsWhereItEscapes(string type, bool optional)
    => Assert.That(_created.Value.Types.OfType<IrClassType>().Single(candidate => candidate.Name == type).Fields.Single(candidate => candidate.Name == "_f").Type.IsOptional, Is.EqualTo(optional));

  [TestCase(1, 10d)]
  [TestCase(-1, 0d)]
  public void TheCreatedCases_GiveTheValuesNodeGives(int n, double expected)
    => Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_created.Value, "all", [n])), Is.EqualTo(expected));

}
