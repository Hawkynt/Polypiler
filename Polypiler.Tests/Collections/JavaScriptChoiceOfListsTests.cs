using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Collections;

/// <summary>
/// A choice of two lists - <c>c ? x.dec(a) : x.enc(a)</c>, <c>cached ?? x.enc(a)</c> - assigned to a field or spread into a push
/// (#2569): either list holds what the choice does, as <c>ecc/bch.js</c> and <c>block/darkcrypt-diamond2.js</c> choose between the
/// results of two methods JSDoc states bytes of, one of which returns wider numbers. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptChoiceOfListsTests {

  private const string Source = """
    class C {
      constructor() {
        this.result = [];
        /** @type {uint8[]|null} */
        this.cached = null;
      }
      /** @param {number[]} a @returns {uint8[]} */
      enc(a) { const r = []; for (const v of a) r.push(v * 300); return r; }
      /** @param {number[]} a @returns {uint8[]} */
      dec(a) { const r = []; for (const v of a) r.push(v & 7); return r; }
      /** @param {number[]} a @param {boolean} inverse */
      run(a, inverse) { this.result = inverse ? this.dec(a) : this.enc(a); return this.result; }
    }
    /** @param {number} n @param {boolean} inverse */
    export function choice(n, inverse) { const c = new C(); const out = c.run([n, n + 1], inverse); return out[0] * 1000 + out[1]; }
    /** @param {number} n @param {boolean} inverse */
    export function spread(n, inverse) {
      const c = new C();
      /** @type {uint8[]} */
      const out = [];
      out.push(...(inverse ? c.dec([n]) : c.enc([n])));
      out.push(...(n > 1 ? c.dec([n]) : c.enc([n + 1])));
      let s = 0; for (const v of out) s = s * 10000 + v; return s;
    }
    /** @param {number} n */
    export function fallback(n) {
      const c = new C();
      c.cached = n > 4 ? c.dec([n]) : null;
      /** @type {uint8[]} */
      const out = [];
      out.push(...(c.cached ?? c.enc([n])));
      return out[0] + out.length * 1000000;
    }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("lists.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static void Check(string function, object[] given, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, given)), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, given)), Is.EqualTo(expected));
  }

  /// <summary>Happy path and both branches of a choice assigned to a field: the bytes of the one, the wider numbers of the other.</summary>
  [TestCase(3.0, true, 3004.0)]
  [TestCase(3.0, false, 901200.0)]
  [TestCase(0.0, false, 300.0)]
  [TestCase(9.0, false, 2703000.0)]
  public void ChoiceAssignedToAField_HoldsEitherList(double n, bool inverse, double expected) => Check("choice", [n, inverse], expected);

  /// <summary>
  /// Equivalence class: a choice spread into a push, either branch; the boundary of the second choice (n = 1 and n = 2).
  /// </summary>
  [TestCase(3.0, true, 30003.0)]
  [TestCase(3.0, false, 9000003.0)]
  [TestCase(1.0, true, 10600.0)]
  [TestCase(2.0, true, 20002.0)]
  public void ChoiceSpreadIntoAPush_HoldsEitherList(double n, bool inverse, double expected) => Check("spread", [n, inverse], expected);

  /// <summary>Equivalence class: the fallback of a null field; the boundary where the field is set (n = 4 and n = 5).</summary>
  [TestCase(0.0, 1000000.0)]
  [TestCase(4.0, 1001200.0)]
  [TestCase(5.0, 1000005.0)]
  [TestCase(13.0, 1000005.0)]
  public void FallbackSpreadIntoAPush_HoldsEitherList(double n, double expected) => Check("fallback", [n], expected);

}
