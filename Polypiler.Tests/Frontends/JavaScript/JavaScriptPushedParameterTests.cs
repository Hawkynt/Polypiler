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
/// A parameter on which <c>push</c>, <c>pop</c>, <c>shift</c>, <c>unshift</c> or <c>splice</c> is called is used as an array
/// (#2934; ECMA-262 §23.1.3): an exported helper without JSDoc takes the arrays the file passes, as asymmetric/ntru.js's
/// <c>appendAll(target, source)</c> does. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptPushedParameterTests {

  private const string Source = """
    export function appendAll(target, source) {
      for (let i = 0; i < source.length; i++) target.push(source[i]);
      return target;
    }
    export function dropLast(target) { target.pop(); return target.length; }
    export function dropFirst(target) { target.shift(); target.unshift(9); target.splice(0, 1); return target.length; }
    /** @param {uint8[]} data @returns {number} */
    export function f(data) {
      const b = [7];
      appendAll(b, data);
      appendAll(b, [1, 2]);
      let s = 0;
      for (let i = 0; i < b.length; i++) s = s * 3 + b[i];
      return s + dropLast([1, 2, 3]) * 1000 + dropFirst([4, 5]) * 10000;
    }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("pushed.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: bytes appended through a helper that only pushes, a helper that only pops,
  /// and one that shifts, unshifts and splices; data of three bytes, of none and of the largest byte.
  /// </summary>
  [TestCase(new byte[] { 1, 2, 3 }, 13868.0)]
  [TestCase(new byte[0], 12068.0)]
  [TestCase(new byte[] { 255 }, 14489.0)]
  public void AParameterOnlyPushedOnto_TakesTheArraysPassed(byte[] data, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "f", [data])), Is.EqualTo(expected), "interpreter");
    Assert.That(System.Convert.ToDouble(_compiled.Method("f").Invoke(null, [data])), Is.EqualTo(expected), "C#");
  }

  /// <summary>The note says the helper takes the arrays the file passes.</summary>
  [Test]
  public void TheHelper_IsNotedAsAnArrayByCall()
    => Assert.That(_imported.Caveats.Any(caveat => caveat.Id == JavaScriptFrontend.ArrayParameter && caveat.Description.Contains("dropLast(target)")), Is.True);

  /// <summary>A helper the file passes arrays of numbers and of strings takes arrays of values of either kind (#4159).</summary>
  [Test]
  public void ArraysOfDifferentKinds_AreArraysOfVariants() {
    var result = JavaScriptFrontend.Import("m.mjs", """
      export function appendAll(target, source) { for (let i = 0; i < source.length; i++) target.push(source[i]); return target.length; }
      /** @returns {string} */
      export function f() { const a = [1], b = ["a"]; return appendAll(a, [2]) + appendAll(b, ["b"]) + typeof a[1] + a[1] + typeof b[1] + b[1]; }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrInterpreter.Call(result.Module!, "f", []), Is.EqualTo("4number2stringb"));
  }

}
