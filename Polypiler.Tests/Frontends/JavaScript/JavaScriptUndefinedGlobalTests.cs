using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A file that calls a global nothing defines (#4161, ecc/fountain-foundation.data.js alone, which calls <c>OpCodes.And32</c> that the
/// files loading it define): node loads it and throws <c>ReferenceError: OpCodes is not defined</c> at the first call (ECMA-262 §9.1.2.1).
/// The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptUndefinedGlobalTests {

  private const string Source = """
    "use strict";
    /** @param {uint8[]} b @returns {int32} */
    function sum(b) { let s = 0; for (let i = 0; i < b.length; i++) s = (s + OpCodes.And32(b[i], 255)) | 0; return s; }
    /** @param {int32} a @param {int32} b @returns {int32} */
    function mix(a, b) { if (b > 1) return a; if (OpCodes.And32(b, 1)) { a = OpCodes.ToInt(OpCodes.Xor32(a, b)); } return a + 1; }
    /** @param {int32} n @returns {int32} */
    function caught(n) { try { return n > 0 ? sum([1, 2]) : mix(n, 1); } catch (e) { return e.message === 'OpCodes is not defined' ? 1 : 0; } }
    /** @returns {int32} */
    function empty() { return sum([]); }
    module.exports = { sum, mix, caught, empty };
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("alone.js", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path and equivalence: the error a catch catches carries node's message, from a loop's body and from the test of an if; and
  /// the boundary: a call no evaluation reaches throws nothing, so the file loads and runs.
  /// </summary>
  [TestCase("caught", 1, 1, TestName = "TheCallInALoop_ThrowsNodesMessage")]
  [TestCase("caught", 0, 1, TestName = "TheCallInTheTestOfAnIf_ThrowsNodesMessage")]
  [TestCase("empty", null, 0, TestName = "ACallNoEvaluationReaches_ThrowsNothing")]
  public void AGlobalNothingDefines(string function, int? n, int expected) {
    object[] arguments = n is { } given ? [given] : [];
    Assert.That(Convert.ToInt32(IrInterpreter.Call(_imported.Module!, function, arguments)), Is.EqualTo(expected), "interpreted");
    Assert.That(Convert.ToInt32(_compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(expected), "C#");
  }

  /// <summary>Error path: uncaught, the call throws node's message out of the function.</summary>
  [Test]
  public void AnUncaughtCall_ThrowsNodesMessage() {
    byte[] values = [1, 2];
    Assert.That(Assert.Throws<IrException>(() => IrInterpreter.Call(_imported.Module!, "sum", [values]))!.Message, Is.EqualTo("OpCodes is not defined"), "interpreted");
    var thrown = Assert.Throws<TargetInvocationException>(() => _compiled.Method("sum").Invoke(null, [values]))!;
    Assert.That(thrown.InnerException!.Message, Is.EqualTo("OpCodes is not defined"), "C#");
  }

  /// <summary>
  /// Error paths: the global read as a value, a call only some evaluations reach, one after a call with an effect and one the file makes
  /// when it loads stay refused as before.
  /// </summary>
  [TestCase("/** @returns {int32} */ function f() { const o = OpCodes; return o.And32(1, 1); }", TestName = "TheGlobalReadAsAValue_IsRefused")]
  [TestCase("/** @param {int32} b @returns {int32} */ function f(b) { return b > 0 && OpCodes.And32(b, 1) > 0 ? 1 : 0; }", TestName = "ACallBehindAnd_IsRefused")]
  [TestCase("/** @param {int32[]} b @returns {int32} */ function f(b) { return b.push(1) + OpCodes.And32(1, 1); }", TestName = "ACallAfterAnEffect_IsRefused")]
  [TestCase("const x = OpCodes.And32(1, 1); /** @returns {int32} */ function f() { return x; }", TestName = "ACallWhenTheFileLoads_IsRefused")]
  public void AGlobalUsedOtherwise_IsRefused(string source) {
    var imported = JavaScriptFrontend.Import("other.js", source + "\nmodule.exports = { f };");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Not.Empty);
  }

}
