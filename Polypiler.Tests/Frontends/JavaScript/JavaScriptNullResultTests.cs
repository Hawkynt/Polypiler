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
/// A function or getter that only ever returns <c>null</c> returns the reference type its <c>@returns</c>
/// states, of which <c>null</c> is a value (#1365): the <c>seed</c> getter of the random generators of the
/// Cipher corpus, which cannot give the seed back. The expected values are node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptNullResultTests {

  /// <summary>Happy path and equivalence classes: a getter stating an array or null, a method stating a string.</summary>
  [TestCase(0.0, 11.0)]
  [TestCase(4.0, 15.0)]
  public void AFunctionThatOnlyReturnsNull_ReturnsTheStatedReference(double argument, double expected) {
    var imported = JavaScriptFrontend.Import("m.mjs", """
      class Rng {
        constructor() { this._state = 1; }
        /** @returns {uint8[]|null} The seed cannot be read back: null */
        get seed() { return null; }
        /** @returns {string} */
        name() { return null; }
      }
      export function f(n) { const r = new Rng(); return (r.seed === null ? 1 : 0) + (r.name() === null ? 10 : 0) + n; }
      """);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", [argument])), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("f").Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Error path: without a stated reference type a function of only null has no type to return it in.</summary>
  [TestCase("export function f() { return null; }")]
  [TestCase("/** @returns {number} */ export function f() { return null; }")]
  public void AFunctionThatOnlyReturnsNull_WithoutAStatedReference_IsRefused(string source)
    => Assert.That(JavaScriptFrontend.Import("m.mjs", source).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("'null'"));

}
