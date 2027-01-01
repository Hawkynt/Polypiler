using System;
using System.Collections.Generic;
using System.IO;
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
/// A property a file adds to objects of a class outside its constructor, as the Cipher algorithms give
/// their test vectors a key with <c>this.tests[i].key = k</c>; and <c>Array.isArray</c> of a field of a
/// class of a required file that only <c>null</c> reaches, as the framework checks <c>test.input</c> of
/// generators without input. The expected values are node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptAddedPropertyTests {

  private const string Added = """
    class TestCase { constructor(input) { this.input = input; } }
    class Algo {
      constructor() {
        this.tests = [new TestCase([1, 2]), new TestCase([3])];
        this.tests[0].key = [9, 8, 7];
        for (let i = 0; i < this.tests.length; i++) this.tests[i].rounds = 4 + i;
      }
    }
    class B { constructor() { this.v = 1; } }
    class D extends B { }
    export function vectors(i) { const a = new Algo(); const t = a.tests[i]; return (t.key === undefined ? -1 : t.key.length) * 100 + t.rounds; }
    export function derived() { const d = new D(); const e = new B(); d.extra = 5; return d.extra * 10 + (e.extra === undefined ? 1 : 2); }
    """;

  private static ImportResult Translate(string source) => JavaScriptFrontend.Import("m.mjs", source);

  private static IrModule Import(ImportResult result) {
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static void Check(IrModule module, string function, object? argument, double expected) {
    object[] arguments = argument is null ? [] : [argument];
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, function, arguments)), Is.EqualTo(expected));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(Convert.ToDouble(GeneratedCSharp.Compile(text, false).Method(function).Invoke(null, arguments)), Is.EqualTo(expected), text);
  }

  private static string Refusal(string source) => string.Join("; ", Translate(source).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message));

  /// <summary>
  /// Happy path and equivalence classes: a property one object gets and one every object gets in a loop, read
  /// on an object that has it and on one that does not; a property added to an object of a class without a
  /// constructor belongs to the base class that has one, whose own objects read it as undefined.
  /// </summary>
  [TestCase("vectors", 0.0, 304.0)]
  [TestCase("vectors", 1.0, -95.0)]
  [TestCase("derived", null, 51.0)]
  public void APropertyAddedOutsideTheConstructor_IsAFieldThatStartsUndefined(string function, object? argument, double expected)
    => Check(Import(Translate(Added)), function, argument, expected);

  /// <summary>
  /// Equivalence classes: a property a method adds, one an arrow function inside a method adds while the
  /// constructor runs, and one added to an object of a class without a constructor of its own.
  /// </summary>
  [TestCase("class P { constructor() { this.x = 1; } later() { this.y = 2; } }\nexport function h() { const p = new P(); p.later(); return p.y + p.x; }", 3.0)]
  [TestCase("class P { constructor() { this.m(); } m() { const g = () => { this.y = 2; }; g(); } }\nexport function h() { return new P().y; }", 2.0)]
  [TestCase("class B { constructor() { this.b = 1; } } class P extends B { }\nexport function h() { const p = new P(); p.c = 4; return p.b + p.c; }", 5.0)]
  public void APropertyAddedByAMethodOrToADerivedObject_IsAField(string source, double expected)
    => Check(Import(Translate(source)), "h", null, expected);

  /// <summary>
  /// Exceptions and boundaries: a compound store of a key no object has, a key of a method, and a class whose
  /// lineage has no constructor stay refused.
  /// </summary>
  [TestCase("class P { constructor() { this.v = 1; } }\nexport function h() { const p = new P(); p.count += 1; return p.v; }", "a property added outside the constructor")]
  [TestCase("class P { constructor() { this.v = 1; } m() { return 2; } }\nexport function h() { const p = new P(); p.m = 3; return p.v; }", "an assignment to the method or getter m")]
  [TestCase("class P { m() { return 2; } }\nexport function h() { const p = new P(); p.k = 3; return p.m(); }", "a property added outside the constructor")]
  public void AStoreThatAddsNoField_IsRefused(string source, string message) => Assert.That(Refusal(source), Does.Contain(message));

  private static readonly string _root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "polypiler-added"));

  private static ImportResult Linked(string entry, string library) {
    var files = new Dictionary<string, string> { [Path.Combine(_root, "main.js")] = entry, [Path.Combine(_root, "lib.js")] = library };
    return JavaScriptFrontend.Import(Path.Combine(_root, "main.js"), entry, null, path => files.GetValueOrDefault(path));
  }

  private const string Library = """
    class TestCase {
      /** @param {byte[]} input */
      constructor(input) {
        /** @type {byte[]} */
        this.input = input;
      }
    }
    function valid(test) { if (!Array.isArray(test.input) && test.input !== null) throw new Error("bad"); return test.input === null ? 7 : 8; }
    module.exports = { TestCase, valid };
    """;

  /// <summary>
  /// Happy path: <c>Array.isArray</c> of the stated field of a class of a required file that only null reaches
  /// is a test of null, and the check passes as in node.
  /// </summary>
  [Test]
  public void IsArrayOfAFieldOnlyNullReaches_IsATestOfNull() {
    var module = Import(Linked("const Lib = require('./lib');\nfunction f() { return Lib.valid(new Lib.TestCase(null)); }\nmodule.exports = { f };", Library));
    Check(module, "f", null, 7.0);
  }

  /// <summary>Boundary: the same class in the entry file, which others may make objects of, stays refused.</summary>
  [Test]
  public void IsArrayOfAFieldOfTheEntryFile_StaysRefused() {
    var source = Library.Replace("module.exports = { TestCase, valid };", "export function f() { return valid(new TestCase(null)); }");
    Assert.That(Refusal(source), Does.Contain("which JSDoc may have meant as an Array"));
  }

}
