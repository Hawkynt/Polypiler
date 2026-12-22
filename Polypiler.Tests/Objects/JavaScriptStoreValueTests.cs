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
/// A store into a field or an element used as a value (#2681), as <c>stream/darkcrypt-zkcrypt3.js</c> returns
/// <c>st.sttTopHash = runEVNN(…)</c>: the reference is evaluated, then the right-hand side once, the value is stored, and the
/// expression yields the right-hand side as it is (ECMA-262 §13.15.2). What the interpreter computes and what C# compiles and
/// runs; the expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptStoreValueTests {

  private const string Stores = """
    class S { constructor() { /** @type {uint32} */ this.h = 0; this.d = 0; } }
    /** @param {S} s @param {number} v @returns {number} */
    function put(s, v) { return s.h = (v * 3) >>> 0; }
    /** @param {number} v @returns {number} */
    export function f(v) {
      const s = new S(); const a = [1, 2, 3]; const b = new Uint8Array(2);
      let i = 0;
      const x = a[i++] = v + 0.5;
      const y = b[1] = v + 300;
      const z = s.d = v / 4;
      return put(s, v) + s.h + x * 10 + y * 100 + b[1] * 1000 + z + a[0] * 7 + i;
    }
    """;

  /// <summary>Happy path, boundaries and equivalence classes: a field returned, an Array element at an index stepped once, a wrapping typed array element.</summary>
  [TestCase(5.0, 79625.75)]
  [TestCase(0.0, 74009.5)]
  public void AStoreAsAValue_YieldsItsRightHandSide(double v, double node) {
    var imported = JavaScriptFrontend.Import("stores.mjs", Stores, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "f", [v])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("f").Invoke(null, [v])), Is.EqualTo(node));
  }

  /// <summary>Error path: a compound assignment into a field inside an expression stays refused by name.</summary>
  [Test]
  public void ACompoundStoreAsAValue_StaysRefused()
    => Assert.That(JavaScriptFrontend.Import("stores.mjs", "class S { constructor() { this.k = 1; } }\n/** @param {number} v @returns {number} */\nexport function g(v) { const s = new S(); return s.k += v; }\n", null)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("an assignment inside an expression"));
}
