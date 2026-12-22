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
/// A new array of integers whose every element fits goes where a list of bytes is expected (#2391): an
/// array filled with a constant, or one a function called where it is written builds element by element,
/// is copied into the narrower elements, as the compression algorithms of the Cipher corpus hand
/// <c>new Array(n).fill(0)</c> to a variable that holds bytes. The expected values are node's on the
/// same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptFreshIntegerArrayTests {

  private const string Source = """
    function bytes(s) { const r = []; for (let i = 0; i < s.length; i++) r.push(s.charCodeAt(i) & 255); return r; }
    export function filled(n) { let acc = bytes("ab"); if (n > 0) acc = new Array(n).fill(0x61); let s = 0; for (const v of acc) s += v; return s + acc.length; }
    export function built(n) { let acc = bytes("a"); if (n > 0) acc = (function () { const b = new Array(n); for (let i = 0; i < n; i++) b[i] = 0x62; return b; })(); let s = 0; for (const v of acc) s += v; return s + acc.length; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("fresh.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: an array filled with a constant and one built
  /// element by element, each taken (some elements) or not (none, the bytes stay).
  /// </summary>
  [TestCase("filled", 0.0, 197.0)]
  [TestCase("filled", 3.0, 294.0)]
  [TestCase("built", 0.0, 98.0)]
  [TestCase("built", 2.0, 198.0)]
  public void ANewArrayOfFittingIntegers_IsTheListOfBytes(string function, double argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  private const string Held = """
    /**
     * @param {uint8[]} data
     * @returns {number}
     */
    function total(data) { let s = 0; for (let i = 0; i < data.length; i++) s += data[i]; return s; }
    class H {
      constructor() {
        /** @type {int32[]} */
        this.t = [1, 2, 300];
      }
    }
    export function held() { const h = new H(); h.t[0] = -5; return total(h.t); }
    """;

  /// <summary>
  /// Equivalence class of #2569: an array of integers a field also holds reaches a parameter stated <c>uint8[]</c>, which is
  /// a hint, so the parameter takes the field's integers and the sum is node's 297.
  /// </summary>
  [Test]
  public void AnArrayOfIntegersAFieldHolds_WidensTheHint() {
    var imported = JavaScriptFrontend.Import("m.mjs", Held);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "held", [])), Is.EqualTo(297.0));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("held").Invoke(null, [])), Is.EqualTo(297.0));
  }

  /// <summary>
  /// Error path: under <c>--jsdoc-contracts</c> an array of integers a field also holds stays refused where a stated
  /// <c>uint8[]</c> is a contract, as a copy would hide the writes the object sees later (#2498).
  /// </summary>
  [Test]
  public void AnArrayOfIntegersAFieldHolds_IsRefusedByTheContract()
    => Assert.That(JavaScriptFrontend.Import("m.mjs", Held, contracts: true)
      .Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("int32[] where uint8[] is expected"));

}
