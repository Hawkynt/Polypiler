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
/// An object literal whose shape null reaches is an object of a class made for its keys (#2793), as block/redoc.js keeps the
/// tables it builds once in <c>let redoc2Tables = null</c>: a struct is never null, a class is, and a copy of it shares the
/// object as in JavaScript. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptNullableRecordTests {

  private const string Cache = """
    let tables = null;
    let built = 0;
    /** @returns {{ perm: number[], size: number }} */
    function getTables() {
      if (tables) return tables;
      built++;
      const perm = [3, 1, 2];
      tables = { perm, size: perm.length };
      return tables;
    }
    /** @returns {number} */
    export function run() {
      const before = tables === null ? 1 : 0;
      const a = getTables();
      const b = getTables();
      return before * 1000 + built * 100 + (a === b ? 10 : 0) + a.perm[0] + b.size;
    }
    """;

  private const string Coalesced = """
    let cache = null;
    /** @returns {{ a: number, b: number }} */
    function make() { return { a: 4, b: 5 }; }
    /** @returns {number} */
    export function run() {
      const first = cache ?? make();
      cache = first;
      const second = cache ?? make();
      return (first === second ? 100 : 0) + second.a * 10 + second.b;
    }
    """;

  /// <summary>
  /// Happy path, boundaries and equivalence: a cache read while still null, built once and handed back, the same object both
  /// times (node gives 1116); one a <c>??</c> fills (node gives 145). Each shape is a class in C#.
  /// </summary>
  [TestCase(Cache, 1116.0)]
  [TestCase(Coalesced, 145.0)]
  public void ARecordNullReaches_IsAnObjectOfAClass(string source, double node) {
    var imported = JavaScriptFrontend.Import("tables.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "run", [])), Is.EqualTo(node));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(text, Does.Contain("class Literal"), text);
    var compiled = GeneratedCSharp.Compile(text, false);
    Assert.That(Convert.ToDouble(compiled.Method("run").Invoke(null, [])), Is.EqualTo(node));
  }

  /// <summary>Error path: a record only undefined reaches stays a struct, refused by name.</summary>
  [Test]
  public void ARecordOnlyUndefinedReaches_IsRefusedByName()
    => Assert.That(JavaScriptFrontend.Import("snippet.js", "let p = undefined; function f() { if (!p) p = { x: 1 }; return p.x; }", ["f"]).Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.EqualTo("''p', a { x } that may be undefined' is not supported yet"));

}
