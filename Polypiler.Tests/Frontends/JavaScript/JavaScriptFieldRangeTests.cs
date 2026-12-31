using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// An element of a list a field holds, read at the variable of the loop its length bounds (#3597): inside the list, so without the
/// test that gives <c>undefined</c> outside, unless something the loop runs may assign the field or shorten a list. The expected
/// values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptFieldRangeTests {

  private const string Classes = """
    class T { constructor(k) { this.k = k; } bump() { this.k += 1; } }
    export class A {
      constructor() { /** @type {T[]} */ this.tests = [new T(1), new T(2), new T(3)]; this.n = 0; }
      drop() { this.tests = [new T(9)]; }
      cut() { this.tests.pop(); }
      through() { this.cut(); }
      add(v) { this.n += v; }
      set size(v) { this.tests.length = v; }
      %BODY%
    }

    """;

  private static (IrModule Module, int Guards) Imported(string source) {
    var result = JavaScriptFrontend.Import("m.mjs", source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return (module, module.Functions.Sum(function => IrTree.Nodes(function.Body).Count(node => node is IrConditional { WhenFalse: IrNull })));
  }

  private static void AssertRuns(IrModule module, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Instantiate(module).Call("f", [])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false).Method("f").Invoke(null, [])), Is.EqualTo(expected));
  }

  /// <summary>Happy path and classes: a store and a read, a field of <c>this</c> and of a local, a call that keeps the list, a start past 0.</summary>
  [TestCase("run() { for (let i = 0; i < this.tests.length; i++) this.tests[i].k = 7; return this.tests[0].k; }", 7.0, 1)]
  [TestCase("run() { let s = 0; for (let i = 0; i < this.tests.length; i++) s += this.tests[i].k; return s; }", 6.0, 0)]
  [TestCase("run() { let s = 0; for (let i = 1; i < this.tests.length; i++) { this.add(this.tests[i].k); this.tests[i].bump(); s += Math.max(this.tests[i].k, 1); } return s + this.n; }", 12.0, 0)]
  public void ALoopTheFieldBounds_ReadsWithoutATest(string body, double expected, int guards) {
    var (module, found) = Imported(Classes.Replace("%BODY%", body) + "/** @returns {number} */\nexport function f() { return new A().run(); }");
    Assert.That(found, Is.EqualTo(guards));
    AssertRuns(module, expected);
  }

  [Test]
  public void AFieldOfALocal_ReadsWithoutATest() {
    var (module, guards) = Imported(Classes.Replace("%BODY%", "") + "/** @returns {number} */\nexport function f() { const a = new A(); let s = 0; for (let i = 0; i < a.tests.length; i++) s += a.tests[i].k; return s; }");
    Assert.That(guards, Is.Zero);
    AssertRuns(module, 6);
  }

  /// <summary>
  /// Error paths and boundaries: a body that assigns the field, calls a method that does or that shortens the list, directly or through
  /// another, stores through a setter that does, or pops it; an inclusive bound, another index, a written loop variable, another list.
  /// Each keeps the test, and the module gives what node gives.
  /// </summary>
  [TestCase("run() { let s = 0; for (let i = 0; i < this.tests.length; i++) { this.tests = [new T(5), new T(6)]; s += this.tests[i].k; } return s; }", 11.0)]
  [TestCase("run() { let s = 0; for (let i = 0; i < this.tests.length; i++) { this.drop(); s += this.tests[i].k; } return s; }", 9.0)]
  [TestCase("run() { let s = 0; for (let i = 0; i < this.tests.length; i++) { s += this.tests[i].k; this.through(); } return s; }", 3.0)]
  [TestCase("run() { let s = 0; for (let i = 0; i < this.tests.length; i++) { s += this.tests[i].k; this.tests.pop(); } return s; }", 3.0)]
  [TestCase("run() { let s = 0; for (let i = 0; i < this.tests.length; i++) { s += this.tests[i].k; this.size = 1; } return s; }", 1.0)]
  [TestCase("run() { let s = 0; for (let i = 0; i <= this.tests.length; i++) { if (i < 3) s += this.tests[i].k; } return s; }", 6.0)]
  [TestCase("run() { let s = 0; for (let i = 0; i < this.tests.length; i++) { if (i > 0) s += this.tests[i - 1].k; } return s; }", 3.0)]
  [TestCase("run() { let s = 0; for (let i = 0; i < this.tests.length; i++) { s += this.tests[i].k; i++; } return s; }", 4.0)]
  [TestCase("run() { let s = 0; const o = new A(); for (let i = 0; i < o.tests.length; i++) s += this.tests[i].k; return s; }", 6.0)]
  public void ALoopThatMayLeaveTheList_KeepsTheTest(string body, double expected) {
    var (module, guards) = Imported(Classes.Replace("%BODY%", body) + "/** @returns {number} */\nexport function f() { return new A().run(); }");
    Assert.That(guards, Is.GreaterThan(0));
    AssertRuns(module, expected);
  }

  /// <summary>
  /// A function the loop calls gives the variable of the object another one, or shortens the list where only a name leads to it: a field,
  /// a property or a variable that holds it. Each keeps the test, and an element outside the list is undefined.
  /// </summary>
  [TestCase("", "swap();", 101.0)]
  [TestCase("const h = new H(cut);", "h.step();", 3.0)]
  [TestCase("const h = new H(cut); h.step = cutTwo;", "h.step();", 101.0)]
  [TestCase("let run = () => 1; run = cutTwo;", "run();", 101.0)]
  public void ACallThatLeadsToAShorterList_KeepsTheTest(string before, string call, double expected) {
    const string source = """
      class T { constructor(k) { this.k = k; } }
      export class A {
        constructor(n) { /** @type {T[]} */ this.tests = []; for (let j = 0; j < n; j++) this.tests.push(new T(j + 1)); }
        step() { return 1; }
      }
      class H { constructor(g) { /** @type {function(): number} */ this.step = g; } }
      let cur = new A(3);
      let short = new A(1);
      function swap() { cur = short; }
      function cut() { cur.tests.pop(); return 1; }
      function cutTwo() { cur.tests.pop(); cur.tests.pop(); return 1; }
      /** @returns {number} */
      export function f() {
        %BEFORE%
        let s = 0;
        for (let i = 0; i < cur.tests.length; i++) {
          if (i > 0) { %CALL% }
          const t = cur.tests[i];
          s += t ? t.k : 100;
        }
        return s;
      }
      """;
    var (module, guards) = Imported(source.Replace("%BEFORE%", before).Replace("%CALL%", call));
    Assert.That(guards, Is.GreaterThan(0));
    AssertRuns(module, expected);
  }

  /// <summary>A getter may give another list at each read: it keeps the test.</summary>
  [Test]
  public void AGetter_KeepsTheTest() {
    var (module, guards) = Imported(Classes.Replace("%BODY%", "get all() { return this.tests; }\n  run() { let s = 0; for (let i = 0; i < this.all.length; i++) s += this.all[i].k; return s; }") + "/** @returns {number} */\nexport function f() { return new A().run(); }");
    Assert.That(guards, Is.GreaterThan(0));
    AssertRuns(module, 6);
  }

}
