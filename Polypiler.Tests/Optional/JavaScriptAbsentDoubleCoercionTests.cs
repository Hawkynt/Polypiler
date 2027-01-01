using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Optional;

/// <summary>
/// Doubles that may be undefined or null where JavaScript coerces them (#2658): a field only a method sets is stepped from the
/// NaN ToNumber makes of undefined, and passed to a helper that reads it only under ToInt32, which makes 0 of NaN and null, as the
/// counter of <c>stream/darkcrypt-hermes.js</c>. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptAbsentDoubleCoercionTests {

  private const string Source = """
    class H {
      constructor() { this.n = 1; }
      /** @param {number} k */
      setup(k) { this.c = k; }
      /** @param {number} k @returns {number} */
      run(k) {
        this.c++;
        if (this.c >= 7) this.c -= 7;
        return OpCodes.And32(this.c, 0xFF) + this.n;
      }
    }
    const OpCodes = { /** @param {int32} a @param {int32} b @returns {int32} */ And32: function(a, b) { return a & b; } };
    /** @param {number} k @returns {number} */
    export function f(k) { const h = new H(); if (k > 2) h.setup(k); return h.run(k) * 100 + h.run(k); }
    """;

  /// <summary>Happy path, boundaries and equivalence classes: a field never set, set below the wrap, at it and past it.</summary>
  [TestCase(0.0, 101.0)]
  [TestCase(3.0, 506.0)]
  [TestCase(6.0, 102.0)]
  [TestCase(13.0, 802.0)]
  public void AFieldThatMayBeUndefined_IsSteppedAndCoerced(double k, double node) {
    var imported = JavaScriptFrontend.Import("absent.mjs", Source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [k])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [k])), Is.EqualTo(node));
  }

  /// <summary>Error path: a step of a field of strings stays refused by name.</summary>
  [Test]
  public void AStepOfAStringField_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("absent.mjs", "class S { constructor() { this.t = 'a'; } go() { this.t++; } }\n/** @returns {number} */\nexport function g() { const s = new S(); s.go(); return 1; }\n", null)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("++ of the field t of the type"));
}
