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
/// A call of the file that leaves out a parameter JSDoc states passes <c>undefined</c> (#2407), as
/// JavaScript does: OpCodes' <c>ConstantTimeCompare(arr1, arr2, length)</c> states an int32 length and
/// starts with <c>length = length || Math.min(…)</c>, and its callers leave the length out. The expected
/// values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptMissingStatedArgumentTests {

  private const string Source = """
    /**
     * @param {uint8[]} arr1
     * @param {uint8[]} arr2
     * @param {int32} length
     * @returns {boolean}
     */
    function compare(arr1, arr2, length) {
      length = length || Math.min(arr1.length, arr2.length);
      let result = 0;
      for (let i = 0; i < length; i++) {
        const val1 = i < arr1.length ? arr1[i] : 0;
        const val2 = i < arr2.length ? arr2[i] : 0;
        result |= val1 ^ val2;
      }
      result |= arr1.length ^ arr2.length;
      return result === 0;
    }
    export function f(n) { /** @type {uint8[]} */ const a = [1, 2, 3]; /** @type {uint8[]} */ const b = [1, 2, n & 255]; return (compare(a, b) ? 1 : 0) + (compare(a, b, 2) ? 10 : 0) + (compare(a, b, 0) ? 100 : 0); }
    /** @param {uint8[]} bytes @returns {number} */
    function size(bytes) { return bytes ? bytes.length : -1; }
    export function g(n) { /** @type {uint8[]} */ const a = [1, 2]; return size() * 10 + size(a) + n; }
    /** @param {int32} x @returns {number} */
    function plus(x = 5) { return x + 1; }
    export function h(n) { return plus() * 100 + plus(n | 0); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("missing.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: the length left out, given and given as 0, which
  /// <c>||</c> replaces as it replaces undefined; an array left out; a parameter with a default, which a
  /// call that leaves it out takes as before.
  /// </summary>
  [TestCase("f", 3.0, 111.0)]
  [TestCase("f", 4.0, 10.0)]
  [TestCase("g", 0.0, -8.0)]
  [TestCase("h", 1.0, 602.0)]
  public void ALeftOutParameter_IsUndefined(string function, double argument, double expected) {
    object[] given = [_imported.Module!.Functions.Single(candidate => candidate.Name == function).Parameters[0].Type == IrType.I32 ? (object)(int)argument : argument];
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, given)), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, given)), Is.EqualTo(expected));
  }

  /// <summary>Equivalence: undefined in arithmetic is NaN where node computes NaN.</summary>
  [Test]
  public void UndefinedInArithmetic_IsNaN() {
    var result = JavaScriptFrontend.Import("nan.mjs", "/** @param {int32} k @returns {number} */\nfunction twice(k) { return k * 2; }\nexport function e(n) { return twice() + n; }");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module!, "e", [1.0])), Is.NaN);
  }

  /// <summary>
  /// Error path: a function called from outside keeps the contract it states (#2828); the call of the file that leaves its parameter
  /// out calls a copy without it, an overload of the function, where it is undefined.
  /// </summary>
  [Test]
  public void AnExportedFunction_KeepsItsContract() {
    var result = JavaScriptFrontend.Import("exported.mjs", "/** @param {int32} k @returns {number} */\nexport function twice(k) { return k * 2; }\nexport function e(n) { return twice() + n; }");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(result.Module!.Functions.Single(function => function.Name == "twice").Parameters.Select(parameter => parameter.Type), Is.EqualTo(new[] { IrType.I32 }));
    Assert.That(result.Module.Functions.Single(function => function.Name == "twice_without_k").OverloadOf, Is.EqualTo("twice"));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module, "e", [1.0])), Is.NaN);
  }

}
