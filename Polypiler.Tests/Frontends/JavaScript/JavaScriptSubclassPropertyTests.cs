using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A property a class below declares, read of an object of its base class (#2437), as the instance classes of the Cipher corpus
/// read <c>this.algorithm.LC</c> through the framework's field of the base class <c>Algorithm</c>: the object is read as one of
/// the nearest class that declares it, and an object of no such class the file makes reads it as undefined (#2931). Where outside
/// code, or a class the module computes, may make one of another class, a read nothing proves is refused by name rather than
/// lowered to a cast that traps (#4165). The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptSubclassPropertyTests {

  private const string Source = """
    class Algorithm { constructor() { this.name = "a"; } }
    class Instance { constructor(algorithm) { /** @type {Algorithm} */ this.algorithm = algorithm; } }
    class Middle extends Algorithm { constructor() { super(); /** @type {int32} */ this.depth = 3; } get twice() { return this.depth * 2; } }
    class Deep extends Middle { constructor() { super(); this.depth = 5; } }
    class Other extends Algorithm { constructor() { super(); this.name = "o"; } }
    class Reader extends Instance {
      constructor(algorithm) { super(algorithm); }
      depth() { return this.algorithm.depth; }
      twice() { /** @type {Middle} */ const algorithm = this.algorithm; return algorithm.twice; }
      named() { return this.algorithm.name.length; }
    }
    function reader(n) { if (n > 0) return new Reader(new Deep()); return new Reader(new Middle()); }
    export function read(n) { const r = reader(n); return r.depth() * 100 + r.twice() + r.named(); }
    export function wrong() { return String(new Reader(new Other()).depth()); }
    """;

  private static ImportResult _imported = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("subclass.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: a field and a getter the nearest declaring class has, read of an object of
  /// that class and of one below it, and a key the base class has itself, which needs no cast.
  /// </summary>
  [TestCase(0.0, 307.0)]
  [TestCase(1.0, 511.0)]
  public void PropertyOfAClassBelow_IsReadOfTheObjectAsOne(double argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "read", [argument])), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("read").Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Error path and boundaries (#4165): an object outside code makes of a class the module exports may lack the key, which node
  /// reads undefined of: the read is refused by name rather than lowered to a cast that traps, where a method may store any
  /// object of the base into the field. One the module makes itself reads undefined (#2931), and one of a class of the platform
  /// changes nothing.
  /// </summary>
  [TestCase("new Algorithm()", "", false)]
  [TestCase("new Other()", "", false)]
  [TestCase("new Deep()", "export class Exported extends Algorithm { }", true)]
  [TestCase("new Deep()", "", false)]
  [TestCase("new Deep()", "export function g() { return new Uint8Array(2).length; }", false)]
  public void ObjectOfAnotherClass_IsRefused(string made, string exported, bool refused) {
    var imported = JavaScriptFrontend.Import("other.mjs", $$"""
      class Algorithm { constructor() { this.name = "a"; } }
      class Middle extends Algorithm { constructor() { super(); /** @type {int32} */ this.depth = 3; } }
      class Deep extends Middle { constructor() { super(); this.depth = 5; } }
      class Other extends Algorithm { constructor() { super(); this.name = "o"; } }
      class Holder {
        constructor() { /** @type {Algorithm} */ this.algorithm = new Deep(); }
        /** @param {Algorithm} algorithm */ use(algorithm) { this.algorithm = algorithm; return this; }
        depth() { return this.algorithm.depth; }
      }
      const all = [new Holder().use({{made}})];
      export function f() { return all[0].depth(); }
      {{exported}}
      """);
    var errors = imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message).ToList();
    if (refused)
      Assert.That(errors, Has.Some.Contains("the property depth of Algorithm, which only some objects of it have"));
    else
      Assert.That(errors, Is.Empty);
  }

  private const string Stores = """
    class Algorithm { constructor() { this.name = "a"; } }
    class Middle extends Algorithm { constructor() { super(); /** @type {int32} */ this.depth = 3; } }
    class Deep extends Middle { constructor() { super(); this.depth = 5; } }
    export class Other extends Algorithm { constructor() { super(); this.name = "o"; } }
    class Base { constructor(algorithm) { /** @type {Algorithm} */ this.algorithm = algorithm; } }
    class Holder extends Base { /** @param {Middle} algorithm */ constructor(algorithm) { super(algorithm); this.algorithm = algorithm; } depth() { return this.algorithm.depth; } }
    export class Plain extends Base { /** @param {Other} other */ constructor(other) { super(other); } }
    const all = [new Holder(new Deep()), new Holder(new Middle())];
    /** @param {int32} i @returns {int32} */
    export function f(i) { return all[i].depth() + all[i].algorithm.name.length; }
    """;

  /// <summary>
  /// Happy path and boundaries (#4165): outside code may make an object of another class of the base, but the field read is stored only
  /// by the constructor of the holder, of a parameter stated as the declaring class, after the store of the constructor above it,
  /// which it overwrites; a class beside the holder stores another. The read is one of the declaring class; node gives 6 and 4.
  /// </summary>
  [TestCase(0, 6)]
  [TestCase(1, 4)]
  public void AFieldEveryStoreOfWhichHoldsTheClass_IsReadAsOne(int index, int node) {
    var imported = JavaScriptFrontend.Import("stores.mjs", Stores);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(Convert.ToInt32(IrInterpreter.Call(imported.Module!, "f", [index])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToInt32(compiled.Method("f").Invoke(null, [index])), Is.EqualTo(node));
  }

  /// <summary>
  /// Error path and equivalence classes (#4165): a store that may put an object of another class into the field - by a method of
  /// the holder, by code outside of an object that is not <c>this</c>, by the constructor of a class below the holder, or by
  /// Object.assign, which names no key - leaves the read refused; a store from outside of an object of the declaring class does not,
  /// and a constant that holds the field is read as the field is, a variable that may be assigned again not.
  /// </summary>
  [TestCase("class Reset extends Holder { /** @param {Algorithm} a */ reset(a) { this.algorithm = a; } } export function g() { return new Reset(new Middle()).depth(); }", true)]
  [TestCase("/** @param {Other} o */ export function g(o) { all[0].algorithm = o; return 0; }", true)]
  [TestCase("export function g() { all[0].algorithm = new Deep(); return 0; }", false)]
  [TestCase("class Below extends Holder { /** @param {Other} o */ constructor(o) { super(new Middle()); this.algorithm = o; } } /** @param {Other} o */ export function g(o) { return new Below(o).depth(); }", true)]
  [TestCase("/** @param {Other} o */ export function g(o) { Object.assign(all[0], { algorithm: o }); return 0; }", true)]
  [TestCase("/** @param {int32} i @returns {int32} */ export function g(i) { const a = all[i].algorithm; return a.depth; }", false)]
  [TestCase("/** @param {int32} i @returns {int32} */ export function g(i) { let a = all[i].algorithm; return a.depth; }", true)]
  public void AStoreOfAnotherClass_LeavesTheReadRefused(string more, bool refused) {
    var imported = JavaScriptFrontend.Import("stores.mjs", Stores + more);
    var errors = imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message).ToList();
    if (refused)
      Assert.That(errors, Has.Some.Contains("the property depth of Algorithm, which only some objects of it have"));
    else
      Assert.That(errors, Is.Empty);
  }

  /// <summary>
  /// Happy path, error path and equivalence classes (#4165): the field is stored by the constructor of a base class, of the
  /// parameter the constructors below pass on to it with <c>super</c> - through one that passes its own, one that has none,
  /// or one that passes an object it makes - down to the holder's, stated as the declaring class: the read is one of it, and node
  /// gives 6 and 4. A base constructor that reassigns the parameter, a pattern or a loop that stores the field, Reflect.set and a
  /// store of what a call gives leave the read refused.
  /// </summary>
  [TestCase(B + "class Mid extends Base { constructor(algorithm) { super(algorithm); } }", "", false)]
  [TestCase(B + "class Mid extends Base { }", "", false)]
  [TestCase(B + "class Mid extends Base { constructor(algorithm) { super(algorithm); algorithm = null; } }", "", false)]
  [TestCase(B + "class Mid extends Base { constructor(algorithm) { super(new Deep()); } }", "", false)]
  [TestCase("class Base { constructor(algorithm) { algorithm = held; /** @type {Algorithm} */ this.algorithm = algorithm; } } class Mid extends Base { }", "", true)]
  [TestCase(B + "class Mid extends Base { }", "/** @param {Other} o */ export function g(o) { [all[0].algorithm] = [o]; return 0; }", true)]
  [TestCase(B + "class Mid extends Base { }", "/** @param {Other} o */ export function g(o) { for (all[0].algorithm of [o]) { } return 0; }", true)]
  [TestCase(B + "class Mid extends Base { }", "/** @param {Other} o */ export function g(o) { Reflect.set(all[0], \"algorithm\", o); return 0; }", true)]
  [TestCase(B + "class Mid extends Base { }", "/** @param {Other} other */ export function g(other) { const o = all[0]; o.algorithm = function () { return other; }.call(o); return 0; }", true)]
  public void AFieldTheConstructorsPassOn_IsReadAsTheClassTheyPass(string classes, string more, bool refused) {
    var imported = JavaScriptFrontend.Import("chain.mjs", $$"""
      class Algorithm { constructor() { this.name = "a"; } }
      class Middle extends Algorithm { constructor() { super(); /** @type {int32} */ this.depth = 3; } }
      class Deep extends Middle { constructor() { super(); this.depth = 5; } }
      export class Other extends Algorithm { constructor() { super(); this.name = "o"; } }
      /** @type {Algorithm} */ let held = new Middle();
      /** @param {Other} other */
      export function hold(other) { held = other; }
      {{classes}}
      class Holder extends Mid { /** @param {Middle} algorithm */ constructor(algorithm) { super(algorithm); } depth() { return this.algorithm.depth; } }
      export class Plain extends Base { /** @param {Other} other */ constructor(other) { super(other); } }
      const all = [new Holder(new Deep()), new Holder(new Middle())];
      /** @param {int32} i @returns {int32} */
      export function f(i) { return all[i].depth() + all[i].algorithm.name.length; }
      {{more}}
      """);
    var errors = imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message).ToList();
    if (refused) {
      Assert.That(errors, Has.Some.Contains("the property depth of Algorithm, which only some objects of it have"));
      return;
    }

    Assert.That(errors, Is.Empty);
    var deep = classes.Contains("new Deep()", StringComparison.Ordinal);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    foreach (var (index, node) in new[] { (0, 6), (1, deep ? 6 : 4) }) {
      Assert.That(Convert.ToInt32(IrInterpreter.Call(imported.Module!, "f", [index])), Is.EqualTo(node));
      Assert.That(Convert.ToInt32(compiled.Method("f").Invoke(null, [index])), Is.EqualTo(node));
    }
  }

  private const string B = "class Base { constructor(algorithm) { /** @type {Algorithm} */ this.algorithm = algorithm; } } ";

  /// <summary>
  /// Happy path, error path and boundaries (#4165): of an object that may be of another class, which nothing proves, a read node
  /// would go on to fail on - one whose value is dereferenced at once, or a constant the next statement that does anything
  /// dereferences first - throws node's TypeError at the read, which node throws there or a statement later with nothing done in
  /// between; node gives -1 for an Other and the sum or length for a Middle.
  /// </summary>
  [TestCase("const s = a.sizes; let m = 0; for (let i = 0; i < s.length; i++) m += s[i]; return m;", -1, 6)]
  [TestCase("return a.sizes.length;", -1, 3)]
  [TestCase("const s = a.sizes; const n = s.length; return n;", -1, 3)]
  [TestCase("const s = a.sizes; return s[0] + s[2];", -1, 4)]
  public void AReadNodeWouldFailOn_ThrowsItsTypeError(string body, int other, int middle) {
    this.AnObjectTheModuleMakes_ReadsAsNodeReadsIt(body, other, middle);
    var imported = JavaScriptFrontend.Import("guarded.mjs", Outside(body));
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var method = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false).Method("f");
    foreach (var (name, node) in new[] { ("Other", other), ("Middle", middle) })
      Assert.That(Convert.ToInt32(method.Invoke(null, [Activator.CreateInstance(method.Module.GetTypes().Single(type => type.Name == name))])), Is.EqualTo(node), name);
  }

  /// <summary>
  /// Equivalence classes (#2931, #4165): of an object the module makes itself the read is undefined where its class lacks the key,
  /// and node's result comes of whatever the body does with it.
  /// </summary>
  [TestCase("const s = a.sizes; return s === undefined ? 0 : s.length;", 0, 3)]
  [TestCase("return typeof a.sizes === \"undefined\" ? 0 : 1;", 0, 1)]
  [TestCase("const s = a.sizes; find(2); return s.length;", -1, 3)]
  [TestCase("const s = a.sizes; return 0 < 1 && s.length > 0 ? 1 : 0;", -1, 1)]
  [TestCase("const s = a.sizes || [1]; return s.length;", 1, 3)]
  public void AnObjectTheModuleMakes_ReadsAsNodeReadsIt(string body, int other, int middle) {
    var imported = JavaScriptFrontend.Import("made.mjs", Made(body));
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    foreach (var (n, node) in new[] { (0, other), (1, middle) }) {
      Assert.That(Convert.ToInt32(IrInterpreter.Call(imported.Module!, "f", [n])), Is.EqualTo(node));
      Assert.That(Convert.ToInt32(compiled.Method("f").Invoke(null, [n])), Is.EqualTo(node));
    }
  }

  /// <summary>
  /// Happy path and equivalence classes (#4165): a read tested for its truth - by <c>if</c>, under <c>&amp;&amp;</c> in a test, under
  /// <c>!</c> - counts as false of an object of another class, as the undefined node reads of it does, and as its value of one of
  /// the class: chc's guard of the block sizes of a cipher the registry finds. Node gives the first value for an Other.
  /// </summary>
  [TestCase("if (a.sizes) return a.sizes.length; return 0;", 0, 3)]
  [TestCase("return a.sizes && a.sizes.length > 0 ? 1 : 0;", 0, 1)]
  [TestCase("return !a.sizes ? 7 : 8;", 7, 8)]
  public void AReadTestedForItsTruth_CountsAsNodeCountsIt(string body, int other, int middle)
    => this.AReadNodeWouldFailOn_ThrowsItsTypeError(body, other, middle);

  /// <summary>
  /// Error path and equivalence classes (#4165): a read whose undefined node goes on with - compared, tested by typeof, kept in
  /// a variable that may change, or followed by a call before it is dereferenced, or dereferenced only on one side of a test, or
  /// the value of a logical operator - is refused by name.
  /// </summary>
  [TestCase("const s = a.sizes; return s === undefined ? 0 : s.length;")]
  [TestCase("return typeof a.sizes === \"undefined\" ? 0 : 1;")]
  [TestCase("let s = a.sizes; s = [1]; return s.length;")]
  [TestCase("const s = a.sizes; find(2); return s.length;")]
  [TestCase("const s = a.sizes; if (a.name.length > 5) return s.length; return 0;")]
  [TestCase("const s = a.sizes; return 0 < 1 && s.length > 0 ? 1 : 0;")]
  [TestCase("const s = a.sizes || [1]; return s.length;")]
  public void AReadNodeGoesOnWith_IsRefused(string body) {
    var imported = JavaScriptFrontend.Import("guarded.mjs", Outside(body));
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("the property sizes of Algorithm, which only some objects of it have"));
  }

  private static string Made(string body) => $$"""
    class Algorithm { constructor() { this.name = "a"; } }
    class Middle extends Algorithm { constructor() { super(); /** @type {int32[]} */ this.sizes = [1, 2, 3]; } }
    class Other extends Algorithm { constructor() { super(); this.name = "o"; } }
    /** @param {int32} n */
    function find(n) { if (n > 0) return new Middle(); return new Other(); }
    /** @param {Middle} a @returns {int32} */
    function total(a) { {{body}} }
    /** @param {int32} n @returns {int32} */
    export function f(n) { try { return total(find(n)); } catch (e) { return e instanceof TypeError ? -1 : -2; } }
    """;

  private static string Outside(string body) => $$"""
    export class Algorithm { constructor() { this.name = "a"; } }
    export class Middle extends Algorithm { constructor() { super(); /** @type {int32[]} */ this.sizes = [1, 2, 3]; } }
    export class Other extends Algorithm { constructor() { super(); this.name = "o"; } }
    let found = 0;
    /** @param {int32} n */
    function find(n) { found += n; }
    /** @param {Algorithm} a @returns {int32} */
    function total(a) { {{body}} }
    /** @param {Algorithm} a @returns {int32} */
    export function f(a) { try { return total(a); } catch (e) { return e instanceof TypeError ? -1 : -2; } }
    """;

  /// <summary>
  /// Error path: an object of no class that declares the key reads it as undefined, as JavaScript does, and never traps (#2931): the
  /// file makes an object of a class above the declaring one, so the read tests the object's class.
  /// </summary>
  [Test]
  public void ObjectOfAnotherClass_ReadsUndefined() {
    Assert.That(IrInterpreter.Call(_imported.Module!, "wrong", []), Is.EqualTo("undefined"), "interpreted");
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(compiled.Method("wrong").Invoke(null, []), Is.EqualTo("undefined"), "C#");
  }

  /// <summary>
  /// Equivalence class: two classes that declare the key and derive from neither of each other are tested in turn, and the object
  /// is read as the one it is (#3556); the refusal moved to declarations of two types (<see cref="JavaScriptSiblingPropertyTests"/>).
  /// </summary>
  [TestCase(1.0, 1.0)]
  [TestCase(0.0, 2.0)]
  public void KeyOfTwoUnrelatedClasses_IsReadAsEither(double argument, double expected) {
    var imported = JavaScriptFrontend.Import("unrelated.mjs", """
      class Algorithm { constructor() { this.name = "a"; } }
      class A extends Algorithm { constructor() { super(); this.depth = 1; } }
      class B extends Algorithm { constructor() { super(); this.depth = 2; } }
      class Holder { constructor(algorithm) { /** @type {Algorithm} */ this.algorithm = algorithm; } depth() { return this.algorithm.depth; } }
      export function f(n) { if (n > 0) return new Holder(new A()).depth(); return new Holder(new B()).depth(); }
      """);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", [argument])), Is.EqualTo(expected));
  }

}
