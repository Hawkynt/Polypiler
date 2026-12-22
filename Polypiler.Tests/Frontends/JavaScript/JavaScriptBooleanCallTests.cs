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
/// <c>Boolean(x)</c> is ToBoolean of <c>x</c> and <c>Boolean()</c> false (ECMA-262 §20.3.1.1, #2656), as the padding setter of
/// <c>mac/iso9797alg3.js</c> normalizes its flag. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptBooleanCallTests {

  private const string Source = """
    class M {
      constructor() { this._p = false; }
      /** @param {boolean} value */
      set usePadding(value) { this._p = Boolean(value); }
      get usePadding() { return this._p; }
    }
    /** @param {number} k @param {string} s @returns {number} */
    export function f(k, s) {
      const m = new M(); m.usePadding = k > 1;
      let r = m.usePadding ? 1 : 0;
      r = r * 10 + (Boolean(k) ? 1 : 0);
      r = r * 10 + (Boolean(s) ? 1 : 0);
      r = r * 10 + (Boolean() ? 1 : 0);
      return r;
    }
    """;

  /// <summary>Happy path, boundaries and equivalence classes: a truth value, numbers 0, -1 and NaN, strings empty and not, and no argument.</summary>
  [TestCase(0.0, "", 0.0)]
  [TestCase(2.0, "x", 1110.0)]
  [TestCase(-1.0, "", 100.0)]
  [TestCase(double.NaN, "ab", 10.0)]
  public void Boolean_IsToBoolean(double k, string s, double node) {
    var imported = JavaScriptFrontend.Import("flags.mjs", Source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [k, s])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [k, s])), Is.EqualTo(node));
  }

  /// <summary>Error path: Boolean with two arguments is refused by name.</summary>
  [Test]
  public void BooleanWithTwoArguments_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("flags.mjs", "/** @param {number} k @returns {boolean} */\nexport function g(k) { return Boolean(k, 1); }\n", null)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo("'Boolean with 2 arguments' is not supported yet"));
}
