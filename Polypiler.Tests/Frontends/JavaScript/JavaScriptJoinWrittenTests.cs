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
/// <c>join</c> of numbers, truth values and BigInts (#2739, ECMA-262 §23.1.3.18): each element written as ToString writes it,
/// joined by the separator. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptJoinWrittenTests {

  private const string Source = """
    /** @returns {string} */ export function list() { /** @type {number[]} */ const a = [1, 2.5]; a.push(-3); return a.join(", "); }
    /** @returns {string} */ export function bits() { /** @type {number[]} */ const a = []; a.push(1); a.push(0); a.push(1); return a.join(''); }
    /** @returns {string} */ export function plain() { return [7, 8].join(); }
    /** @returns {string} */ export function typed() { return new Uint8Array([255, 0]).join("-"); }
    /** @returns {string} */ export function flags() { return [true, false].join("|"); }
    /** @returns {string} */ export function empty() { /** @type {number[]} */ const a = []; a.push(1); a.pop(); return "<" + a.join(",") + ">"; }
    /** @returns {string} */ export function big() { return [1n, -20n].join(" "); }
    """;

  /// <summary>
  /// Happy path, boundaries and equivalence classes: a list with a fraction and a negative number, an empty separator, no
  /// separator, a typed array, truth values, an empty list and BigInts.
  /// </summary>
  [TestCase("list", "1, 2.5, -3")]
  [TestCase("bits", "101")]
  [TestCase("plain", "7,8")]
  [TestCase("typed", "255-0")]
  [TestCase("flags", "true|false")]
  [TestCase("empty", "<>")]
  [TestCase("big", "1 -20")]
  public void Join_WritesEachElementAsToStringDoes(string function, string node) {
    var imported = JavaScriptFrontend.Import("join.mjs", Source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    Assert.That(IrInterpreter.Call(imported.Module!, function, []), Is.EqualTo(node), "interpreter");
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(compiled.Method(function).Invoke(null, []), Is.EqualTo(node), "C#");
  }

  /// <summary>Error path: join with two arguments stays refused.</summary>
  [Test]
  public void JoinWithTwoArguments_IsRefused() {
    var imported = JavaScriptFrontend.Import("join.mjs", "/** @returns {string} */ export function f() { return [1, 2].join(\",\", 1); }\n");
    Assert.That(imported.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Message.Contains("join with 2 arguments", StringComparison.Ordinal)), Is.True, string.Join("; ", imported.Diagnostics));
  }
}
