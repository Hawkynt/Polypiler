using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// An object of a class where JSDoc states a class derived from it (#4156), as block/cascade.js hands the <c>Algorithm</c> the registry
/// finds to a parameter stated <c>BlockCipherAlgorithm</c>: JavaScript passes the object as it is, so a property it lacks reads
/// <c>undefined</c> (ECMA-262 §13.3.2) and a method it lacks is the TypeError. The expected values are node's: for the argument 0 the
/// object is of the base class, for 1 of the derived one.
/// </summary>
[TestFixture]
public sealed class JavaScriptBaseWhereDerivedTests {

  private const string Classes = """
    class Algorithm { constructor() { this.name = 'x'; } }
    class BlockCipherAlgorithm extends Algorithm { constructor() { super(); this.keySize = 16; } bits() { return this.keySize * 8; } }
    class Other { constructor() { this.zip = 1; } }
    /** @param {int32} i @returns {Algorithm} */
    function find(i) { if (i === 1) return new BlockCipherAlgorithm(); return new Algorithm(); }

    """;

  /// <summary>
  /// Happy path and boundary of each place: the field of the issue's fixture, a result, a setter with and without a getter and an
  /// override, an Array, a list the caller fills, rows of rows, and an Array handed to a method, an override, a setter and an optional
  /// parameter; the property the derived class alone has, arithmetic with it, a property of both and the method the derived class
  /// alone has.
  /// </summary>
  [TestCase("class Cascade { constructor(i) { /** @type {Algorithm} */ this.alg = find(i); } /** @param {BlockCipherAlgorithm} alg */ keyOf(alg) { return alg.keySize; } run() { return this.keyOf(this.alg); } }\nexport function f(n) { return String(new Cascade(n).run()); }", "undefined", "16", TestName = "FieldPassedToAMethod")]
  [TestCase("/** @param {BlockCipherAlgorithm} alg */\nfunction g(alg) { return alg.keySize * 2; }\nexport function f(n) { return String(g(find(n))); }", "NaN", "32", TestName = "ArithmeticWithTheProperty")]
  [TestCase("/** @param {BlockCipherAlgorithm} alg */\nfunction g(alg) { return alg.bits(); }\nexport function f(n) { return String(g(find(n))); }", "TypeError", "128", TestName = "MethodOfTheDerivedClass")]
  [TestCase("/** @returns {BlockCipherAlgorithm} */\nfunction r(n) { return find(n); }\nexport function f(n) { return String(r(n).keySize); }", "undefined", "16", TestName = "ResultStatedDerived")]
  [TestCase("class H { constructor() { /** @type {BlockCipherAlgorithm} */ this._b = null; } /** @param {BlockCipherAlgorithm} v */ set b(v) { this._b = v; } get b() { return this._b; } }\nexport function f(n) { const h = new H(); h.b = find(n); return h.b.keySize + h.b.name; }", "undefinedx", "16x", TestName = "SetterAndGetter")]
  [TestCase("class H { constructor() { this._s = 0; } /** @param {BlockCipherAlgorithm} v */ set b(v) { this._s = v.bits(); } get s() { return this._s; } }\nexport function f(n) { const h = new H(); h.b = find(n); return String(h.s); }", "TypeError", "128", TestName = "SetterThatCallsTheMethod")]
  [TestCase("class H { constructor() { this._b = null; } /** @param {BlockCipherAlgorithm} v */ set b(v) { this._b = v; } get b() { return this._b; } }\nclass I extends H { /** @param {BlockCipherAlgorithm} v */ set b(v) { this._b = v; } get b() { return this._b; } }\nexport function f(n) { const h = new I(); h.b = find(n); return h.b.keySize + ':'; }", "undefined:", "16:", TestName = "SetterAnotherOverrides")]
  [TestCase("/** @param {BlockCipherAlgorithm[]} l */\nfunction g(l) { let s = ''; for (const b of l) s += b.keySize + ','; return s; }\nexport function f(n) { return g([find(n), find(1)]); }", "undefined,16,", "16,16,", TestName = "ElementsOfAnArray")]
  [TestCase("/** @param {BlockCipherAlgorithm[]} l */\nfunction g(l) { return l.length ? l[0].bits() : 0; }\nexport function f(n) { const l = []; for (let i = 0; i < 2; i++) l.push(find(n)); return String(g(l)); }", "TypeError", "128", TestName = "MethodOfAnElementOfAList")]
  [TestCase("/** @param {BlockCipherAlgorithm[][]} l */\nfunction g(l) { return l[0][0].keySize; }\nexport function f(n) { return String(g([[find(n)]])); }", "undefined", "16", TestName = "ElementsOfRows")]
  [TestCase("class P { /** @param {BlockCipherAlgorithm[]} l */ m(l) { return 1; } }\nclass Q extends P { /** @param {BlockCipherAlgorithm[]} l */ m(l) { return l[0].keySize; } }\n/** @param {P} p */\nfunction go(p, n) { return p.m([find(n)]); }\nexport function f(n) { return go(new P(), n) + ':' + go(new Q(), n); }", "1:undefined", "1:16", TestName = "ArrayPassedToAnOverride")]
  [TestCase("class H { constructor() { this._l = 0; } /** @param {BlockCipherAlgorithm[]} v */ set b(v) { this._l = v[0].keySize; } get s() { return this._l; } }\nexport function f(n) { const h = new H(); h.b = [find(n)]; return String(h.s); }", "undefined", "16", TestName = "ArrayPassedToASetter")]
  [TestCase("/** @param {BlockCipherAlgorithm[]} [l] */\nfunction g(l) { return l ? l[0].keySize : -1; }\nexport function f(n) { return g() + ':' + g([find(n)]); }", "-1:undefined", "-1:16", TestName = "OptionalArray")]
  [Category("Slow")]
  public void AnObjectOfTheBaseClass_ReadsWhatNodeReads(string source, string ofTheBase, string ofTheDerived) {
    var folder = Path.Combine(Path.GetTempPath(), "polypiler-jsbasewherederived-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try {
      var path = Path.Combine(folder, "snippet.mjs");
      File.WriteAllText(path, Classes + source);
      using var printed = new StringWriter();
      using var error = new StringWriter();
      var output = Path.Combine(folder, "out");
      Assert.That(TranslateCommand.Run([path, "--from", "javascript", "--to", "csharp", "--output", output], printed, error), Is.Zero, error.ToString());
      var text = File.ReadAllText(Path.Combine(output, "snippet.cs"));
      var method = GeneratedCSharp.Compile(text, false).Method("f");
      string Called(int n) {
        try {
          return (string)method.Invoke(null, [Convert.ChangeType(n, method.GetParameters()[0].ParameterType)])!;
        } catch (System.Reflection.TargetInvocationException thrown) when (thrown.InnerException is NullReferenceException) {
          // The IR's TypeError.
          return "TypeError";
        }
      }

      Assert.That(new[] { Called(0), Called(1) }, Is.EqualTo(new[] { ofTheBase, ofTheDerived }), text);
    } finally {
      Directory.Delete(folder, true);
    }
  }

  /// <summary>
  /// Error paths: a class JSDoc states that is not derived from the object's stays refused by name, of an argument, a setter and an
  /// Array, and so does an Array of the derived class another place holds, where the parameter takes the base class.
  /// </summary>
  [TestCase("/** @param {Other} a */\nfunction g(a) { return a.zip; }\nexport function f(n) { return g(find(n)); }", "Algorithm where Other is expected")]
  [TestCase("class H { constructor() { this._z = 0; } /** @param {Other} v */ set b(v) { this._z = v.zip; } }\nexport function f(n) { const h = new H(); h.b = find(n); return 1; }", "Algorithm where Other is expected")]
  [TestCase("/** @param {Other[]} l */\nfunction g(l) { return l[0].zip; }\nexport function f(n) { return g([find(n)]); }", "Algorithm where Other is expected")]
  [TestCase("/** @param {BlockCipherAlgorithm[]} l */\nfunction g(l) { return l[0].keySize; }\nexport function f(n) { const own = [new BlockCipherAlgorithm()]; return g(own) + ':' + g([find(n)]) + own[0].keySize; }", "own, a BlockCipherAlgorithm list another place may hold, where Algorithm list is expected")]
  public void WhatIsNoClassAbove_IsRefusedByName(string source, string message) {
    var imported = JavaScriptFrontend.Import("snippet.mjs", Classes + source);
    Assert.That(imported.Module, Is.Null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message), Has.Some.EqualTo($"'{message}' is not supported yet"));
  }

}
