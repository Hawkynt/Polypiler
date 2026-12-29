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
/// A parameter stated <c>uint64</c> or <c>int64</c> that its function tests with <c>Number.isInteger</c> or <c>Number.isSafeInteger</c>
/// is a Number (#2623): a BigInt fails the test, so the counter setter of <c>special/hotp.js</c>, which no call of the file passes
/// anything, stores Numbers into the field the constructor sets to 0. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptNumberTestedLongTests {

  private static string Source(string stated, string test) => $$"""
    export class Counter {
      constructor() { this._counter = 0; }
      /** @param {{{stated}}} value */
      set counter(value) { if (!{{test}} || value < 0) throw new Error("bad"); this._counter = value; }
      /** @returns {number} */
      get counter() { return this._counter; }
      /** @returns {number} */
      next() { return this._counter + 1; }
    }
    /** @returns {number} */
    export function f() { return new Counter().next(); }
    """;

  /// <summary>
  /// Happy path and equivalence classes: Number.isInteger and Number.isSafeInteger, uint64 and int64; the setter's parameter and the
  /// field are doubles, and node gives 1 for a counter that starts at 0.
  /// </summary>
  [TestCase("uint64", "Number.isInteger(value)")]
  [TestCase("int64", "Number.isInteger(value)")]
  [TestCase("uint64", "Number.isSafeInteger(value)")]
  public void ALongTestedAsANumber_IsANumber(string stated, string test) {
    var imported = JavaScriptFrontend.Import("hotp.mjs", Source(stated, test));
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var counter = module.Types.OfType<IrClassType>().Single(type => type.Name == "Counter");
    Assert.That(counter.Fields.Single(field => field.Name == "_counter").Type, Is.EqualTo(IrType.F64));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [])), Is.EqualTo(1.0));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [])), Is.EqualTo(1.0));
  }

  /// <summary>
  /// Error path: a setter that tests the value in another way states the BigInt, which meets the Number the field starts with in a
  /// variant (#4184); the test of the BigInt against a Number, which no variant stands between, is refused by name.
  /// </summary>
  [Test]
  public void ALongTestedOtherwise_StaysABigInt() {
    var imported = JavaScriptFrontend.Import("hotp.mjs", Source("uint64", "(value >= 0)"));
    Assert.That(imported.Diagnostics.Any(diagnostic => diagnostic.Message.Contains("'>= on bigint and number' is not supported yet", StringComparison.Ordinal)), Is.True, string.Join("; ", imported.Diagnostics));
  }
}
