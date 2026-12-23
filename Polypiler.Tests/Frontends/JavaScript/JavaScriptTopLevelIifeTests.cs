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
/// A function invoked on the spot at the top level of a module with state (#2572) - <c>(function () { … })();</c> or the arrow
/// form - runs once as the module loads, in source order with the initializers of its variables, as <c>block/kuznyechik.js</c>
/// inverts its S-box and <c>mac/pelican.js</c> fills its tables. One that declares functions stays the wrapper of the module.
/// The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptTopLevelIifeTests {

  private const string Source = """
    const SBOX = new Uint8Array([3, 0, 2, 1]);
    const INV = new Uint8Array(4);
    (function () {
      for (let i = 0; i < 4; ++i) INV[SBOX[i]] = i;
    })();
    const SQUARES = [];
    (() => { for (let i = 0; i < 5; i++) SQUARES.push(i * i); return SQUARES.length; })();
    export function inv(x) { return INV[x & 3]; }
    export function square(x) { return SQUARES[x % 5]; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("tables.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static object Given(string function, int argument)
    => _imported.Module!.Functions.Single(candidate => candidate.Name == function).Parameters[0].Type.IsInteger ? (object)argument : (double)argument;

  /// <summary>
  /// Happy path, boundaries and equivalence classes: the table a function IIFE fills (every entry, the first and the last), the
  /// list an arrow IIFE fills whose result nothing uses (the first, the last, past it by the remainder).
  /// </summary>
  [TestCase("inv", 0, 1.0)]
  [TestCase("inv", 1, 3.0)]
  [TestCase("inv", 2, 2.0)]
  [TestCase("inv", 3, 0.0)]
  [TestCase("square", 0, 0.0)]
  [TestCase("square", 4, 16.0)]
  [TestCase("square", 7, 4.0)]
  public void TheIife_RunsAsTheModuleLoads(string function, int argument, double expected) {
    object[] given = [Given(function, argument)];
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, given)), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, given)), Is.EqualTo(expected));
  }

  /// <summary>Error path: an IIFE that throws throws when the module loads, as node's import does, before any function runs.</summary>
  [Test]
  public void ThrowingIife_ThrowsAsTheModuleLoads() {
    var imported = JavaScriptFrontend.Import("throws.mjs", """
      const T = new Uint8Array(2);
      (function () { if (T.length === 2) throw new Error("boom"); })();
      export function f(x) { return T[x & 1]; }
      """);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(() => compiled.Method("f").Invoke(null, [1]), Throws.Exception);
  }

  /// <summary>Boundary of the order: an IIFE that writes a table declared after it is refused by name, as node's reads it before it is computed.</summary>
  [Test]
  public void IifeBeforeTheTable_IsRefusedByName()
    => Assert.That(JavaScriptFrontend.Import("early.mjs", """
      const A = new Uint8Array(2);
      (function () { B[0] = 1; })();
      const B = new Uint8Array(2);
      export function f(x) { return A[x & 1] + B[x & 1]; }
      """).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("'B, read before the module computes it' is not supported yet"));

  /// <summary>Equivalence class: an IIFE that declares a function is the wrapper of the module, whose function is a helper, not an initializer.</summary>
  [Test]
  public void IifeThatDeclaresAFunction_IsTheWrapper() {
    var imported = JavaScriptFrontend.Import("wrapped.mjs", """
      (function () { function twice(v) { return v * 2; } })();
      export function f(x) { return x + 1; }
      """);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(imported.Module!.Initializer, Is.Null);
  }

}
