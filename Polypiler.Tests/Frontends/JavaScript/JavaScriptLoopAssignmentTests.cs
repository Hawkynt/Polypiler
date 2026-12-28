using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// Behind a loop only a <c>break</c> leaves - <c>for (;;)</c>, <c>while (true)</c> - a variable is assigned that every <c>break</c> of
/// the loop has assigned (#2915): asymmetric/rabin-williams.js draws <c>blind</c> until it has an inverse, asymmetric/sqisign.js
/// <c>z</c> until it is no square. A <c>break</c> before the assignment stays refused by name. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptLoopAssignmentTests {

  private const string Loops = """
    /** @param {number} n @returns {number} */
    export function once(n) { let x; let y; for (;;) { x = n * 3; n++; if (x % 7 === 1) { y = x + 1; break; } } return x + y; }
    /** @param {number} n @returns {number} */
    export function spin(n) { let x; while (true) { x = n; if (n > 3) break; n += 2; } return x; }
    /** @param {number} n @returns {number} */
    export function twice(n) { let x; for (;;) { if (n > 5) { x = 1; break; } if (n < -5) { x = 2; break; } n = n * 2 + 1; } return x; }
    /** @param {number} n @returns {number} */
    export function returns(n) { let x; for (;;) { x = n; if (x > 2) return x * 10; n++; } }
    """;

  private static ImportResult Import(string source) => JavaScriptFrontend.Import("loops.mjs", source);

  /// <summary>
  /// Happy path, equivalence classes and boundaries: one break after the assignments (node gives 31), <c>while (true)</c> (4), two
  /// breaks that both assign (1), and a loop no break leaves (30).
  /// </summary>
  [TestCase("once", 1.0, 31.0)]
  [TestCase("spin", 0.0, 4.0)]
  [TestCase("twice", 1.0, 1.0)]
  [TestCase("returns", 0.0, 30.0)]
  public void AVariableEveryBreakAssigned_IsAssignedBehindTheLoop(string function, double argument, double node) {
    var imported = Import(Loops);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, function, [argument])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(node));
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
  }

  /// <summary>
  /// Error paths: a break before the assignment, and a loop whose test may end it before any pass, stay refused by name; so does a
  /// labelled break from a nested loop, which leaves through the pending jump, whose assignments the target's own definite
  /// assignment does not follow.
  /// </summary>
  [TestCase("let x; for (;;) { if (n > 5) break; x = n; n++; } return x;")]
  [TestCase("let x; for (;;) { if (n > 5) { x = 1; break; } if (n < 0) break; n++; } return x;")]
  [TestCase("let x; while (n < 9) { x = n; if (n > 5) break; n++; } return x;")]
  [TestCase("let x; outer: for (;;) { for (let i = 0; i < 3; i++) { if (i + n > 4) { x = i; break outer; } } n++; } return x;")]
  public void ABreakThatMayComeFirst_StaysRefused(string body) {
    var imported = Import($"/** @param {{number}} n @returns {{number}} */ export function f(n) {{ {body} }}");
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("'x' may be read before it is assigned"), string.Join("; ", imported.Diagnostics));
  }

}
