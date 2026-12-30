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
/// Object literals with string values (#4162, block/ff.js's test vectors <c>{ n: 'Sample #1 AES-128', k: K128, r: 10, p: '0123456789' }</c>):
/// a string is a value nothing changes, so the record of the literal holds what the object would (ECMA-262 §13.2.5). The expected values
/// are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptRecordStringTests {

  private const string Source = """
    /** @returns {int32} */
    export function run() { const tests = [{ n: 'Sample #1', r: 10, p: '0123456789' }, { n: 'Sample #2', r: 36, p: 'abc' }]; return tests[1].r + tests[0].p.length; }
    /** @returns {string} */
    export function one() { return { n: 'a' }.n; }
    /** @returns {string} */
    export function each() { const tests = [{ n: 'x', r: 1 }, { n: 'yy', r: 2 }]; let s = ''; for (const t of tests) s += t.n + t.r; return s; }
    /** @returns {int32} */
    export function empty() { const v = { n: '', r: 0 }; return v.n.length + v.r; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("vectors.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence: a list of vectors read by key, one object of one string, the records of a for…of and an
  /// empty string beside a zero.
  /// </summary>
  [TestCase("run", 46, TestName = "AListOfVectors_ReadsByKey")]
  [TestCase("one", "a", TestName = "OneObjectOfOneString_ReadsIt")]
  [TestCase("each", "x1yy2", TestName = "TheVectorsOfAForOf_ReadByKey")]
  [TestCase("empty", 0, TestName = "AnEmptyString_BesideAZero")]
  public void AnObjectLiteralWithStrings(string function, object expected) {
    Assert.That(Normal(IrInterpreter.Call(_imported.Module!, function, [])), Is.EqualTo(expected), "interpreted");
    Assert.That(Normal(_compiled.Method(function).Invoke(null, [])), Is.EqualTo(expected), "C#");
  }

  /// <summary>The value as the test states it: a string as it is, a number as an int.</summary>
  private static object Normal(object? value) => value is string text ? text : Convert.ToInt32(value);

  /// <summary>Equivalence: an object of strings the file writes after it is made is an object, which reads what was written.</summary>
  [Test]
  public void AnObjectOfStringsWrittenAfter_ReadsTheWrite() {
    var imported = JavaScriptFrontend.Import("w.mjs", """
      /** @returns {string} */
      export function run() { const v = { n: 'a', r: 1 }; v.n = 'bc'; return v.n + v.r; }
      """);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrInterpreter.Call(imported.Module!, "run", []), Is.EqualTo("bc1"));
  }

}
