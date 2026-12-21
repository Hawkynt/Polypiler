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
/// An Array spread as the last argument of a call of a function of the file (#2507) gives its elements to the parameters from its
/// place on, the Array evaluated once - TEA's <c>OpCodes.Pack32BE(...OpCodes.Hex8ToBytes('9E3779B9'))</c>. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptSpreadArgumentTests {

  private const string Source = """
    const PAIR = [7, 9];
    function pack(a, b) { return ((a & 0xff) << 8) | (b & 0xff); }
    function bytes(s) { const r = []; for (let i = 0; i < s.length; i++) r.push(s.charCodeAt(i) & 255); return r; }
    function three(x, y, z) { return x * 100 + y * 10 + z; }
    let made = 0;
    function counted() { made++; return [1, 2]; }
    export function literal(n) { return pack(...[n, 2]); }
    export function returned() { return pack(...bytes("AB")); }
    export function after(n) { return three(n, ...[4, 5]); }
    export function module() { return pack(...PAIR); }
    export function once() { made = 0; const v = pack(...counted()); return v * 10 + made; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("spread.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: an Array literal filling every parameter, the list a function returns, a
  /// spread after a positional argument, an array of the module, and a spread whose Array is made once.
  /// </summary>
  [TestCase("literal", 1.0, 258.0)]
  [TestCase("returned", 0.0, 16706.0)]
  [TestCase("after", 3.0, 345.0)]
  [TestCase("module", 0.0, 1801.0)]
  [TestCase("once", 0.0, 2581.0)]
  public void SpreadArray_GivesTheParameters(string function, double argument, double expected) {
    object?[] arguments = function is "literal" or "after" ? [argument] : [];
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, arguments)), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(expected));
  }

  /// <summary>
  /// Error path: two spreads, a spread before another argument, a spread past the parameters, a spread into a function of the
  /// library and a spread of an object are refused by name.
  /// </summary>
  [TestCase("function p(a, b) { return a + b; } export function f(n) { return p(...[n], ...[2]); }", "a spread argument")]
  [TestCase("function p(a, b) { return a + b; } export function f(n) { return p(...[n, 1], 2); }", "a spread argument")]
  [TestCase("function p(a) { return a; } export function f(n) { return p(n, ...[2]); }", "a call of p with 2 arguments for 1 parameters")]
  [TestCase("export function f(n) { const a = [n, 2]; return Math.max(...a); }", "a spread argument")]
  [TestCase("function p(a, b) { return a + b; } export function f(n) { const m = { x: 3 }; return p(...m); }", "a spread of { x }")]
  public void Spread_OutsideTheSubset_IsRefused(string source, string message)
    => Assert.That(JavaScriptFrontend.Import("m.mjs", source).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message));

}
