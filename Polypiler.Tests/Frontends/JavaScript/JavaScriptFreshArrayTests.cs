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
/// A new array nothing else holds goes where a growable list is expected as a list of its elements
/// (#2387): the variable that grows takes the array a function, a method, a function called where it is
/// written or a copy makes, as the test vectors of the Cipher algorithms take <c>OpCodes.CreateArray</c>.
/// The expected values are node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptFreshArrayTests {

  private const string Source = """
    function fill(n) { const out = new Array(n); for (let i = 0; i < n; i++) out[i] = i & 255; return out; }
    function zeros(n) { return new Array(n).fill(0); }
    class Maker { make(n) { const out = fill(n); out[0] = 9; return out; } }
    export function grown(n) { let acc = []; acc.push(1); acc = fill(n); acc.push(7); return acc.length * 100 + acc[acc.length - 1]; }
    export function copied(n) { const src = fill(n); let acc = []; acc.push(1); acc = src.slice(0); acc.push(9); return acc.length * 100 + src.length; }
    export function iife(n) { let acc = []; acc.push(1); acc = (function () { const z = fill(n); return z; })(); acc.push(7); return acc.length * 100 + acc[0]; }
    export function method(n) { const m = new Maker(); let acc = []; acc.push(1); acc = m.make(n); acc.push(7); return acc.length * 100 + acc[0]; }
    export function filled(n) { let acc = []; acc.push(1); acc = n > 1 ? zeros(n) : null; return acc === null ? -1 : acc.length; }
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
  /// Happy path, boundaries and equivalence classes: an array a function returns, of no elements and of
  /// some; a copy, which leaves the array it copies as it was; an array a function called where it is
  /// written returns from a local; one a method returns; one filled, or null, of a choice.
  /// </summary>
  [TestCase("grown", 3.0, 407.0)]
  [TestCase("grown", 0.0, 107.0)]
  [TestCase("copied", 4.0, 504.0)]
  [TestCase("iife", 3.0, 400.0)]
  [TestCase("method", 2.0, 309.0)]
  [TestCase("filled", 3.0, 3.0)]
  [TestCase("filled", 1.0, -1.0)]
  public void ANewArray_IsTheListThatGrows(string function, double argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>
  /// An array somebody else may hold - a parameter's, filled - is copied into the list at the boundary (#2571), as the
  /// module says with the js-array-copy caveat; a module of new arrays alone has no such caveat.
  /// </summary>
  [Test]
  public void AnArrayAnotherPlaceMayHold_IsCopied() {
    Assert.That(_imported.Caveats.Select(caveat => caveat.Id), Has.No.Member(JavaScriptFrontend.ArrayCopy));
    var imported = JavaScriptFrontend.Import("m.mjs", "/** @param {int32[]} a @returns {number} */ export function f(a) { let s = [0]; s.push(2); if (a.length > 5) s = a.fill(0); return s.length; }");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(imported.Caveats.Select(caveat => caveat.Id), Has.Member(JavaScriptFrontend.ArrayCopy));
  }

}
