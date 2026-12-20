using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Records;

/// <summary>
/// Object literals of different keys that reach one place are one record of the keys of all of them
/// (#2385): a key a literal lacks reads <c>undefined</c> on its value, as the test vectors of the Cipher
/// algorithms leave out <c>rounds</c>. The expected values are node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptRecordUnionTests {

  private const string Source = """
    function vectors() { return [{ input: 1, expected: 2 }, { input: 3, expected: 4, rounds: 8 }, { expected: 5, input: 6 }]; }
    export function rounds() { const tests = vectors(); let s = 0; for (let i = 0; i < tests.length; i++) s += tests[i].rounds === undefined ? 1 : tests[i].rounds; return s; }
    export function firsts() { const tests = vectors(); let s = 0; for (const t of tests) s += t.input * 10 + t.expected; return s; }
    """;

  /// <summary>
  /// Happy path and equivalence classes: a key only the second literal has, read as undefined on the others,
  /// and keys a literal lists in another order.
  /// </summary>
  [TestCase("rounds", 10.0)]
  [TestCase("firsts", 111.0)]
  public void LiteralsOfDifferentKeys_AreOneRecord(string function, double expected) {
    var imported = JavaScriptFrontend.Import("rec.mjs", Source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, function, [])), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method(function).Invoke(null, [])), Is.EqualTo(expected));
  }

  /// <summary>Boundary: an empty literal and one of one key are one record whose key the first lacks.</summary>
  [Test]
  public void AnEmptyLiteral_JoinsOneOfOneKey() {
    var imported = JavaScriptFrontend.Import("m.mjs", "export function f(n) { let o = {}; if (n > 0) o = { k: 3 }; return o.k === undefined ? -1 : o.k; }");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That((Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", [0.0])), Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", [1.0]))), Is.EqualTo((-1.0, 3.0)));
  }

  /// <summary>Error paths: a common key of two kinds no variant holds stays PLY1105; the keys of such a record listed are refused, as they differ between its values.</summary>
  [TestCase("export function f(n) { let o = { a: true }; if (n > 0) o = { a: 2, b: 1 }; return 1; }", "holds both")]
  [TestCase("export function f(n) { let o = { a: 1 }; if (n > 0) o = { a: 2, b: 1 }; let s = 0; for (const k of Object.keys(o)) s += 1; return s; }", "")]
  public void ARecordOutsideTheSubset_IsRefused(string source, string message) {
    var diagnostics = JavaScriptFrontend.Import("m.mjs", source).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToList();
    Assert.That(diagnostics, Is.Not.Empty);
    Assert.That(diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message));
  }

}
