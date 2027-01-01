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
/// A property that unrelated classes below a class declare alike, read of an object of that class (#3556), as deoxys-ii's
/// instance reads <c>algorithm.SupportedKeySizes</c> of the <c>AeadAlgorithm</c> it states, which each of its two algorithm classes
/// declares: the object is tested against each declaring class in turn and read as the one it is. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptSiblingPropertyTests {

  private const string Source = """
    class Base { constructor() { this.name = "b"; } }
    class A extends Base { constructor() { super(); /** @type {int32[]} */ this.k = [1]; } }
    class B extends Base { constructor() { super(); /** @type {int32[]} */ this.k = [2, 3]; } }
    class C extends Base { constructor() { super(); } get k() { return [4, 5, 6]; } }
    class Below extends B { constructor() { super(); this.k = [7, 8, 9, 10]; } }
    /** @param {Base} b @returns {int32} */
    function size(b) { return b.k.length; }
    /** @param {Base} b @param {int32[]} made @returns {Base} */
    function counted(b, made) { made[0]++; return b; }
    /** @returns {int32} */ export function a() { return size(new A()) * 10 + 1; }
    /** @returns {int32} */ export function b() { return size(new B()) * 10 + 1; }
    /** @returns {int32} */ export function c() { return size(new C()) * 10 + 1; }
    /** @returns {int32} */ export function below() { return size(new Below()) * 10 + 1; }
    /** @returns {int32} */ export function base() { return size(new Base()); }
    /** @returns {int32} */ export function onceA() { const made = [0]; const k = counted(new A(), made).k; return made[0] * 100 + k.length; }
    /** @returns {int32} */ export function onceC() { const made = [0]; const k = counted(new C(), made).k; return made[0] * 100 + k.length; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("siblings.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path and equivalence classes in the interpreter and in C#: each of two sibling classes with a field, a third with a
  /// getter, and a class below one of them, each read as the class it is.
  /// </summary>
  [TestCase("a", 11)]
  [TestCase("b", 21)]
  [TestCase("c", 31)]
  [TestCase("below", 41)]
  public void APropertySiblingsDeclare_IsReadAsTheClassTheObjectIs(string function, int expected) {
    Assert.That(Convert.ToInt32(IrInterpreter.Call(_imported.Module!, function, [])), Is.EqualTo(expected));
    Assert.That(Convert.ToInt32(_compiled.Method(function).Invoke(null, [])), Is.EqualTo(expected));
  }

  /// <summary>Boundary: an object expression with an effect is evaluated once, however many classes it is tested against.</summary>
  [TestCase("onceA", 101)]
  [TestCase("onceC", 103)]
  public void TheObject_IsEvaluatedOnce(string function, int expected) {
    Assert.That(Convert.ToInt32(IrInterpreter.Call(_imported.Module!, function, [])), Is.EqualTo(expected));
    Assert.That(Convert.ToInt32(_compiled.Method(function).Invoke(null, [])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Error path and boundaries (#4165): an object outside code makes of an exported class beside the declaring ones has no such
  /// property. A read node goes on to fail on at once throws its TypeError; any other, which node reads undefined of, is refused by
  /// name rather than cast to the last of the classes, unless every store of the field read stores one of them.
  /// </summary>
  [TestCase("b.k.length", "", true, false)]
  [TestCase("total(b.k)", "", true, true)]
  [TestCase("new Holder().flip(n).size()", "", true, false)]
  [TestCase("new Holder().flip(n).size()", "/** @param {Holder} h @param {Outside} o */ export function put(h, o) { h.b = o; }", true, true)]
  [TestCase("total(b.k)", "", false, false)]
  public void AnExportedClassWithoutTheProperty_IsNeverCast(string read, string more, bool exported, bool refused) {
    var imported = JavaScriptFrontend.Import("outside.mjs", $$"""
      class Base { constructor() { this.name = "b"; } }
      class A extends Base { constructor() { super(); /** @type {int32[]} */ this.k = [1]; } }
      class B extends Base { constructor() { super(); /** @type {int32[]} */ this.k = [2, 3]; } }
      {{(exported ? "export " : "")}}class Outside extends Base { constructor() { super(); this.name = "o"; } }
      class Holder { constructor() { /** @type {Base} */ this.b = new A(); } flip(n) { if (n > 0) this.b = new B(); return this; } size() { return total(this.b.k); } }
      /** @param {int32[]} k @returns {int32} */ function total(k) { let sum = 0; for (let i = 0; i < k.length; i++) sum += k[i]; return sum; }
      {{more}}
      /** @param {int32} n @returns {Base} */ function made(n) { if (n > 0) return new A(); return new B(); }
      /** @param {int32} n */ export function f(n) { const b = made(n); return {{read}}; }
      """);
    var errors = imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message).ToList();
    if (refused)
      Assert.That(errors, Has.Some.Contains("the property k of Base, which only some objects of it have"));
    else
      Assert.That(errors, Is.Empty);
  }

  /// <summary>
  /// Happy path and boundaries (#4165): a constructor reads the property of its parameter, as deoxys-ii's base instance does, which
  /// the constructors below pass on with <c>super</c>: read where each states a declaring class or, where one states the base
  /// class, every <c>new</c> of the file passes it one; refused where one passes another, or a value whose class is not known, where
  /// outside code may make the object, or where a constructor reassigns the parameter.
  /// </summary>
  [TestCase("/** @param {A} a */", "", "", false)]
  [TestCase("/** @param {Base} a */", "", "", false)]
  [TestCase("/** @param {Base} a */", "class Below extends OfA { } export function g() { return new Below(new B()).kept.length; }", "", false)]
  [TestCase("/** @param {Base} a */", "/** @param {Outside} o */ export function g(o) { return new OfA(o).kept.length; }", "", true)]
  [TestCase("/** @param {Base} a */", "export function g() { return new OfA(held).kept.length; }", "", true)]
  [TestCase("/** @param {Base} a */", "export class Shown extends OfA { }", "", true)]
  [TestCase("/** @param {A} a */", "/** @param {Outside} o */ export function g(o) { return new Instance(o).kept.length; }", "", true)]
  [TestCase("/** @param {A} a */", "", "a = held;", true)]
  public void AParameterTheConstructorsBelowPassOn_IsReadAsTheClassesTheyState(string stated, string more, string before, bool refused) {
    var imported = JavaScriptFrontend.Import("passed.mjs", $$"""
      export class Base { constructor() { this.name = "b"; } }
      class A extends Base { constructor() { super(); /** @type {int32[]} */ this.k = [1]; } }
      class B extends Base { constructor() { super(); /** @type {int32[]} */ this.k = [2, 3]; } }
      export class Outside extends Base { constructor() { super(); this.name = "o"; } }
      /** @type {Base} */ let held = new A();
      /** @param {Base} b */ export function hold(b) { held = b; }
      class Instance { /** @param {Base} a */ constructor(a) { {{before}} /** @type {int32[]} */ this.kept = a.k; } }
      class OfA extends Instance { {{stated}} constructor(a) { super(a); } }
      class OfB extends Instance { /** @param {B} b */ constructor(b) { super(b); } }
      {{more}}
      /** @param {int32} n @returns {int32} */ export function f(n) { if (n > 0) return new OfB(new B()).kept.length; return new OfA(new A()).kept.length; }
      """);
    var errors = imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message).ToList();
    if (refused) {
      Assert.That(errors, Has.Some.Contains("the property k of Base, which only some objects of it have"));
      return;
    }

    Assert.That(errors, Is.Empty);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    foreach (var (n, node) in new[] { (0, 1), (1, 2) }) {
      Assert.That(Convert.ToInt32(IrInterpreter.Call(imported.Module!, "f", [n])), Is.EqualTo(node));
      Assert.That(Convert.ToInt32(compiled.Method("f").Invoke(null, [n])), Is.EqualTo(node));
    }
  }

  /// <summary>
  /// Equivalence classes (#4165): in a module with a factory, as the Cipher files are, every class is written as public, but outside
  /// code makes objects only of those the factory hands on: a base class it keeps to itself is no reason to refuse the read, one it
  /// hands on is, whether it is the base or an instance class; a global class of a script is always within reach.
  /// </summary>
  [TestCase("A: A, B: B, Outside: Outside", false)]
  [TestCase("A: A, B: B, Outside: Outside, Instance: Instance", true)]
  [TestCase("A: A, B: B, Outside: Outside, OfB: OfB", true)]
  public void AClassTheFactoryKeeps_IsNotMadeOutside(string handed, bool refused) {
    const string classes = """
      class Base { constructor() { this.name = "b"; } }
      class A extends Base { constructor() { super(); /** @type {int32[]} */ this.k = [1]; } make() { return new OfA(this); } }
      class B extends Base { constructor() { super(); /** @type {int32[]} */ this.k = [2, 3]; } make() { return new OfB(this); } }
      class Outside extends Base { constructor() { super(); this.name = "o"; } }
      class Instance { /** @param {Base} a */ constructor(a) { /** @type {int32[]} */ this.kept = a.k; } }
      class OfA extends Instance { /** @param {Base} a */ constructor(a) { super(a); } }
      class OfB extends Instance { /** @param {Base} b */ constructor(b) { super(b); } }
      /** @returns {int32} */ function f() { return new A().make().kept.length * 10 + new B().make().kept.length; }
      """;
    string[] Errors(string source) => [.. JavaScriptFrontend.Import("factory.js", source, null, _ => null).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message)];
    var wrapped = Errors($$"""
      (function (root, factory) { if (typeof module === 'object' && module.exports) module.exports = factory(); else root.Made = factory(); })(this, function () {
      {{classes}}
        return { {{handed}}, f: f };
      });
      """);
    Assert.That(wrapped, refused ? Has.Some.Contains("the property k of Base, which only some objects of it have") : Is.Empty);
    Assert.That(Errors(classes), Has.Some.Contains("the property k of Base, which only some objects of it have"), "a script");
  }

  /// <summary>Error path: an object of the base itself reads undefined, whose length throws, as node's TypeError.</summary>
  [Test]
  public void AnObjectOfNoDeclaringClass_ThrowsAtTheRead()
    => Assert.That(() => IrInterpreter.Call(_imported.Module!, "base", []), Throws.Exception);

  /// <summary>
  /// Equivalence class (#2931): where the file makes an object of none of the declaring classes, such an object reads the property
  /// as undefined, which a test tells and a read of its length throws on, as node's TypeError; one of a declaring class reads its own.
  /// </summary>
  [Test]
  public void AnObjectOfNoDeclaringClass_ReadsUndefined() {
    var result = JavaScriptFrontend.Import("none.mjs", """
      class Base { constructor() { this.name = "b"; } }
      class A extends Base { constructor() { super(); /** @type {int32[]} */ this.k = [1]; } }
      class B extends Base { constructor() { super(); /** @type {int32[]} */ this.k = [2, 3]; } }
      /** @param {Base} b @returns {int32} */
      function size(b) { const k = b.k; return k === undefined ? -1 : k.length; }
      /** @param {Base} b @returns {int32} */
      function deref(b) { try { return b.k.length; } catch (e) { return e instanceof TypeError ? -2 : -3; } }
      /** @returns {string} */ export function run() { return [size(new A()), size(new B()), size(new Base()), deref(new Base()), deref(new B())].join(","); }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(result.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(IrInterpreter.Call(result.Module!, "run", []), Is.EqualTo("1,2,-1,-2,2"));
    Assert.That(compiled.Method("run").Invoke(null, []), Is.EqualTo("1,2,-1,-2,2"));
  }

  /// <summary>Error path: such a read of a value no null can stand for, an object literal, is refused by name.</summary>
  [Test]
  public void AnObjectOfNoDeclaringClass_OfAStruct_IsRefused() {
    var result = JavaScriptFrontend.Import("struct.mjs", """
      class Base {}
      class A extends Base { constructor() { super(); this.k = { a: 1 }; } }
      class B extends Base { constructor() { super(); this.k = { a: 2 }; } }
      /** @param {Base} b @returns {number} */
      function size(b) { return b.k.a; }
      export function f() { return size(new A()) + size(new B()) + size(new Base()); }
      """);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("of an object that may be none of them"));
  }

  /// <summary>Error path: classes below that declare the property of two types are refused by name.</summary>
  [Test]
  public void DeclarationsOfTwoTypes_AreRefused() {
    var result = JavaScriptFrontend.Import("two.mjs", """
      class Base {}
      class A extends Base { constructor() { super(); /** @type {int32[]} */ this.k = [1]; } }
      class B extends Base { constructor() { super(); this.k = "x"; } }
      /** @param {Base} b @returns {int32} */
      function size(b) { return b.k.length; }
      export function f() { return size(new A()) + size(new B()); }
      """);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("which the classes below declare as"));
  }

  private const string Classes = """
    class Base { constructor() { this.name = "b"; } }
    class A extends Base { constructor() { super(); this.k = [1]; this.rows = [[1], [2]]; this.n = 1; this.s = "a"; } }
    class B extends Base { constructor() { super(); this.k = [2, 3]; this.rows = [[3, 4]]; this.n = 2; this.s = "bc"; } }

    """;

  private const string Alone = """
    class Base { constructor() { this.name = "b"; } }
    class A extends Base { constructor() { super(); this.k = [1]; this.rows = [[1], [2]]; } }

    """;

  /// <summary>
  /// Equivalence classes of a store into the Array a read through the base gives: the elements of the field of every class that
  /// declares it widen, or the Array becomes a list, as where the field is read of its own class (#2438). Before, 2.5 was stored
  /// as 2 without a word through a variable, and trapped at the read itself.
  /// </summary>
  [TestCase("b.k[0] = 2.5; return b.k[0];", 2.5, 2.5)]
  [TestCase("b.k[0] += 0.5; return b.k[0];", 1.5, 2.5)]
  [TestCase("b.k[0] = 5000000000; return b.k[0];", 5000000000.0, 5000000000.0)]
  [TestCase("const k = b.k; k[0] = 2.5; return b.k[0];", 2.5, 2.5)]
  [TestCase("half(b.k); return b.k[0];", 2.5, 2.5)]
  [TestCase("b.k.push(7.5); return b.k.length * 10 + b.k[b.k.length - 1];", 27.5, 37.5)]
  [TestCase("const k = b.k; k.push(7.5); return b.k[b.k.length - 1];", 7.5, 7.5)]
  [TestCase("b.k.pop(); return b.k.length;", 0.0, 1.0)]
  [TestCase("b.rows[0].push(9.5); return b.rows[0][b.rows[0].length - 1];", 9.5, 9.5)]
  [TestCase("const r = b.rows[0]; r[0] = 2.5; return b.rows[0][0];", 2.5, 2.5)]
  public void AStoreThroughTheBase_ReachesTheFieldOfEverySibling(string body, double first, double second) {
    var module = Compiled(Classes, body, "export function first() { return g(new A()); } export function second() { return g(new B()); }", out var compiled);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "first", [])), Is.EqualTo(first));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "second", [])), Is.EqualTo(second));
    Assert.That(Convert.ToDouble(compiled.Method("first").Invoke(null, [])), Is.EqualTo(first));
    Assert.That(Convert.ToDouble(compiled.Method("second").Invoke(null, [])), Is.EqualTo(second));
  }

  /// <summary>Boundary: one class below that declares the field (#2437) takes the stores as two do.</summary>
  [TestCase("b.k[0] = 2.5; return b.k[0];", 2.5)]
  [TestCase("const k = b.k; k[0] = 2.5; return b.k[0];", 2.5)]
  [TestCase("b.k.push(2.5); return b.k[1];", 2.5)]
  [TestCase("b.rows[0].push(2.5); return b.rows[0][1];", 2.5)]
  public void AStoreThroughTheBase_ReachesTheFieldOfTheOneClassBelow(string body, double expected) {
    var module = Compiled(Alone, body, "export function first() { return g(new A()); }", out var compiled);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "first", [])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(compiled.Method("first").Invoke(null, [])), Is.EqualTo(expected));
  }

  /// <summary>Boundary: the object a store goes through is evaluated once, though its class is tested.</summary>
  [Test]
  public void TheObjectOfAStore_IsEvaluatedOnce() {
    var module = Compiled(Classes, "return 0;", """
      let made = 0;
      /** @param {Base} o @returns {Base} */
      function through(o) { made++; return o; }
      export function first() { made = 0; const a = new A(); through(a).k[0] += 4.5; return made * 100 + a.k[0]; }
      """, out var compiled);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "first", [])), Is.EqualTo(105.5));
    Assert.That(Convert.ToDouble(compiled.Method("first").Invoke(null, [])), Is.EqualTo(105.5));
  }

  /// <summary>
  /// Equivalence classes (#2931): a test the kind of the property decides, where the file makes an object of none of the declaring
  /// classes, gives node's value for that object as for one of them: <c>typeof b.n</c> is "undefined" of a <c>new Base()</c>.
  /// </summary>
  [TestCase("return typeof b.n;", "number", "undefined")]
  [TestCase("return typeof b.k;", "object", "undefined")]
  [TestCase("return typeof b.s === \"undefined\";", "false", "true")]
  [TestCase("return b.n === undefined;", "false", "true")]
  [TestCase("return b.n != null;", "true", "false")]
  [TestCase("return b.k === undefined;", "false", "true")]
  [TestCase("return b.s == null;", "false", "true")]
  [TestCase("return b?.k === undefined;", "false", "true")]
  [TestCase("return undefined !== b.s;", "true", "false")]
  [TestCase("return typeof b.k.length;", "number", "TypeError")]
  [TestCase("return typeof b.k[0];", "number", "TypeError")]
  public void ATestTheKindDecides_GivesNodesValue(string body, string first, string second) {
    var module = Compiled(Classes, body, """
      /** @param {Base} b @returns {string} */
      function told(b) { try { return String(g(b)); } catch (e) { return e instanceof TypeError ? "TypeError" : "other"; } }
      /** @returns {string} */ export function first() { return told(new A()); }
      /** @returns {string} */ export function second() { return told(new Base()); }
      """, out var compiled);
    Assert.That(IrInterpreter.Call(module, "first", []), Is.EqualTo(first));
    Assert.That(IrInterpreter.Call(module, "second", []), Is.EqualTo(second));
    Assert.That(compiled.Method("first").Invoke(null, []), Is.EqualTo(first));
    Assert.That(compiled.Method("second").Invoke(null, []), Is.EqualTo(second));
  }

  /// <summary>
  /// Error path: typeof of a read through the property that does not throw, <c>typeof b.k?.length</c>, is refused by name rather than
  /// told without the read; one that may throw is evaluated (#4205).
  /// </summary>
  [Test]
  public void ATypeofReadingThroughTheProperty_IsRefused() {
    var result = Written(Classes, "return typeof b.k?.length;", "export function first() { return g(new A()); } export function second() { return g(new Base()); }");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("typeof of b.k?.length, which only some of the classes below declare"));
  }

  /// <summary>
  /// Error path: where the file makes no object of none of the declaring classes, the read casts to the last of them, and a test the
  /// kind would decide is refused by name rather than decided.
  /// </summary>
  [TestCase("return typeof b.n;", "typeof of b.n")]
  [TestCase("return b.k === undefined;", "a test for null or undefined of b.k")]
  [TestCase("return Array.isArray(b.k);", "Array.isArray of b.k")]
  public void ATestTheKindWouldDecide_IsRefused(string body, string named) {
    var result = Written(Classes, body, "export function first() { return g(new A()); } export function second() { return g(new B()); }");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(named + ", which only some of the classes below declare"));
  }

  /// <summary>
  /// Equivalence class (#2931): <c>Array.isArray</c> of the property of an object of none of the declaring classes reads undefined,
  /// which is no Array, and of one of them the Array it declares; node's values.
  /// </summary>
  [Test]
  public void ArrayIsArrayOfAnObjectOfNone_IsFalse() {
    var module = Compiled(Classes, "return Array.isArray(b.k) ? 1 : 0;", "export function first() { return g(new A()); } export function second() { return g(new Base()); }", out var compiled);
    Assert.That(Convert.ToInt32(IrInterpreter.Call(module, "first", [])), Is.EqualTo(1));
    Assert.That(Convert.ToInt32(IrInterpreter.Call(module, "second", [])), Is.EqualTo(0));
    Assert.That(Convert.ToInt32(compiled.Method("first").Invoke(null, [])), Is.EqualTo(1));
    Assert.That(Convert.ToInt32(compiled.Method("second").Invoke(null, [])), Is.EqualTo(0));
  }

  private static ImportResult Written(string classes, string body, string calls) => JavaScriptFrontend.Import("stores.mjs", $$"""
    {{classes}}
    {{(body.Contains("half(", StringComparison.Ordinal) ? "function half(a) { a[0] = 2.5; }" : "")}}
    /** @param {Base} b */
    function g(b) { {{body}} }
    {{calls}}
    """);

  private static IrModule Compiled(string classes, string body, string calls, out GeneratedCSharp compiled) {
    var imported = Written(classes, body, calls);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    return imported.Module!;
  }

}
