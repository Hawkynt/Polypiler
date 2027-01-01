using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Objects;

/// <summary>
/// A method a class below the object's class declares (#2619), as <c>kdf/pbkdf2.js</c> calls <c>ComputeMac</c> of the instance an
/// algorithm creates, known only as an <c>IAlgorithmInstance</c>: the object is read as one of the nearest class that declares the
/// method, which dispatches below it. Where the module may hold an object of a class without it (#4165), the object is read as one
/// of that class or none, and the call of none throws the TypeError node throws; a cast that traps is left only where every object
/// the module can make has the method. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptMethodBelowTests {

  private const string Source = """
    class Base { constructor() { this.k = 1; } }
    class Mid extends Base { }
    class Mac extends Mid { mac(x, y = 10) { return x * 2 + y + this.k; } }
    class Hmac extends Mac { mac(x, y = 10) { return x * 3 + y; } }
    class Alg { create() { return new Base(); } }
    class MacAlg extends Alg { create() { return new Mac(); } }
    class HmacAlg extends Alg { create() { return new Hmac(); } }
    /** @param {number} n @returns {number} */
    export function f(n) { const reg = [new Alg(), new MacAlg(), new HmacAlg()]; const m = reg[n % 3].create(); return m.mac(n); }
    /** @param {number} n @returns {number} */
    export function g(n) { const reg = [new MacAlg(), new HmacAlg()]; const m = reg[n % 2].create(); m.mac(n, 0); return m.k; }
    """;

  private static IrModule _module = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    var imported = JavaScriptFrontend.Import("below.mjs", Source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    _module = imported.Module!;
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_module, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: the method of a class two levels below, its override nearest the object, an
  /// argument left out and the result used, and one passed in full whose result is discarded.
  /// </summary>
  [TestCase("f", 1.0, 13.0)]
  [TestCase("f", 2.0, 16.0)]
  [TestCase("f", 4.0, 19.0)]
  [TestCase("g", 0.0, 1.0)]
  [TestCase("g", 1.0, 1.0)]
  public void AMethodAClassBelowDeclares_IsCalledOfTheObject(string function, double n, double node) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_module, function, [n])), Is.EqualTo(node));
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, [n])), Is.EqualTo(node));
  }

  /// <summary>Error path: an object of the class itself has no such method, where node throws a TypeError, which the call throws (#4165).</summary>
  [Test]
  public void AnObjectWithoutTheMethod_ThrowsATypeError() {
    Assert.That(() => IrInterpreter.Call(_module, "f", [3.0]), Throws.Exception);
    Assert.That(() => _compiled.Method("f").Invoke(null, [3.0]), Throws.InnerException.TypeOf<NullReferenceException>());
  }

  /// <summary>
  /// Error path and equivalence classes (#4165): the TypeError of a call of an object without the method is caught as node catches
  /// it, and the call of one with it still dispatches; node gives -1 and 7.
  /// </summary>
  [TestCase(0, -1)]
  [TestCase(1, 7)]
  public void TheTypeErrorOfAnObjectWithoutTheMethod_IsCaught(int index, int node) {
    var module = Imported("""
      class Base { constructor() { this.n = 1; } }
      class Derived extends Base { constructor() { super(); this.v = 7; } only() { return this.v; } }
      /** @type {Base[]} */
      const all = [new Base(), new Derived()];
      /** @param {int32} i @returns {int32} */
      export function run(i) { try { return all[i].only(); } catch (e) { return e instanceof TypeError ? -1 : -2; } }
      """);
    Assert.That(Convert.ToInt32(IrInterpreter.Call(module, "run", [index])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToInt32(compiled.Method("run").Invoke(null, [index])), Is.EqualTo(node));
  }

  /// <summary>
  /// Boundary (#4165): the arguments are evaluated, in their order, before the call finds no method, as JavaScript evaluates them:
  /// a value read before a later argument writes its variable is the one passed. Node gives 21 without the method and 712 with it.
  /// </summary>
  [TestCase(0, 21)]
  [TestCase(1, 712)]
  public void TheArgumentsOfAMissingMethod_AreEvaluatedFirst(int index, int node) {
    var module = Imported("""
      class Base { constructor() { this.n = 1; } }
      class Derived extends Base { constructor() { super(); this.v = 7; } only(a, b) { return this.v * 100 + a * 10 + b; } }
      /** @type {Base[]} */
      const all = [new Base(), new Derived()];
      /** @param {int32} i @returns {int32} */
      export function run(i) { let c = 1; try { return all[i].only(c, c = 2); } catch (e) { return c * 10 + (e instanceof TypeError ? 1 : 2); } }
      """);
    Assert.That(Convert.ToInt32(IrInterpreter.Call(module, "run", [index])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToInt32(compiled.Method("run").Invoke(null, [index])), Is.EqualTo(node));
  }

  /// <summary>
  /// Boundaries (#4165): a call through a field every store of which holds a declaring class keeps the cast, as a read does; an
  /// argument that only reads is left in the call.
  /// </summary>
  [TestCase("", "((Derived)this.o).only((double)this.k)")]
  [TestCase("/** @param {Holder} h @param {Exported} e */ export function g(h, e) { h.o = e; }", "(this.o as Derived).only((double)this.k)")]
  public void TheStoresOfTheField_DecideTheCast(string more, string written) {
    var module = Imported($$"""
      class Base { constructor() { this.n = 1; } }
      class Derived extends Base { constructor() { super(); this.v = 7; } only(a) { return this.v + a; } }
      export class Exported extends Base { }
      class Holder { constructor() { /** @type {Base} */ this.o = new Derived(); this.k = 1; } run() { return this.o.only(this.k); } }
      const all = [new Holder()];
      /** @param {int32} i @returns {int32} */
      export function run(i) { return all[i].run(); }
      {{more}}
      """);
    Assert.That(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, Does.Contain(written));
    Assert.That(Convert.ToInt32(IrInterpreter.Call(module, "run", [0])), Is.EqualTo(8));
  }

  /// <summary>
  /// Boundaries (#4165): where every object the module makes of the class or below is one of the class that declares the method,
  /// the cast stays, and it cannot trap; so it does beside a class the module exports, where the only store of the field holds what
  /// the module gives it, and an object of a class of the platform is of no class of the module.
  /// </summary>
  [TestCase("new Holder(new Derived())", "", false)]
  [TestCase("new Holder(new Derived()), new Holder(new Base())", "", true)]
  [TestCase("new Holder(new Derived())", "export class Exported extends Base { }", false)]
  [TestCase("new Holder(new Derived())", "export function g() { return new Uint8Array(2).length + new Map().size; }", false)]
  public void TheObjectsTheModuleMakes_DecideTheCast(string made, string more, bool other) {
    var module = Imported($$"""
      class Base { constructor() { this.n = 1; } }
      class Derived extends Base { constructor() { super(); this.v = 7; } only() { return this.v + 1; } }
      class Holder { constructor(o) { /** @type {Base} */ this.o = o; } run() { return this.o.only(); } }
      const all = [{{made}}];
      /** @param {int32} i @returns {int32} */
      export function run(i) { return all[i].run(); }
      {{more}}
      """);
    var source = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(source, other ? Does.Contain("as Derived") : Does.Contain("((Derived)this.o)"));
    Assert.That(source, other ? Does.Not.Contain("((Derived)this.o)") : Does.Not.Contain("as Derived"));
    Assert.That(Convert.ToInt32(IrInterpreter.Call(module, "run", [0])), Is.EqualTo(8));
    Assert.That(Convert.ToInt32(GeneratedCSharp.Compile(source, false).Method("run").Invoke(null, [0])), Is.EqualTo(8));
  }

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("made.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  /// <summary>Error path: two classes below that declare the method apart from each other leave no one to call, which stays refused.</summary>
  [Test]
  public void TwoClassesBelowDeclaringIt_AreRefused() {
    var imported = JavaScriptFrontend.Import("siblings.mjs", """
      class Base { }
      class A extends Base { m() { return 1; } }
      class B extends Base { m() { return 2; } }
      class Maker { make(n) { return n > 0 ? new A() : new B(); } }
      /** @param {number} n @returns {number} */
      export function f(n) { /** @type {Base} */ const o = new Maker().make(n); return o.m(); }
      """);
    Assert.That(imported.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Message.Contains("which it does not have", StringComparison.Ordinal)), Is.True, string.Join("; ", imported.Diagnostics));
  }
}
