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
/// Prefix <c>++</c> and <c>--</c> of an array element inside an expression (#2679), as <c>compression/suffix-tree.js</c> counts
/// with <c>++counts[c]</c>: the value is the old element plus or minus one as a Number (ECMA-262 §13.4.4), whatever a typed array
/// wraps the store to. What the interpreter computes and what C# compiles and runs; the expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptPrefixElementStepTests {

  private const string Steps = """
    /** @param {number} v @returns {number} */
    export function f(v) {
      const b = new Uint8Array(2); b[0] = v;
      const a = [v, 1.5];
      const x = ++b[0];
      const y = --a[1];
      const z = ++a[0] * 2;
      return x * 1000000 + b[0] * 1000 + y * 100 + z + a[0];
    }
    """;

  /// <summary>Happy path, boundaries and equivalence classes: a typed array that wraps on the store and one that does not, an Array, ++ and --.</summary>
  [TestCase(255.0, 256000818.0)]
  [TestCase(3.0, 4004062.0)]
  public void APrefixStepOfAnElement_YieldsTheNumberOneAway(double v, double node) {
    var imported = JavaScriptFrontend.Import("steps.mjs", Steps, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "f", [v])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("f").Invoke(null, [v])), Is.EqualTo(node));
  }

  /// <summary>Error path: a prefix step of an element of BigInts inside an expression stays refused by name.</summary>
  [Test]
  public void APrefixStepOfABigIntElement_StaysRefused()
    => Assert.That(JavaScriptFrontend.Import("steps.mjs", "/** @returns {string} */\nexport function g() { const b = new BigInt64Array(2); const x = ++b[0]; return x.toString(); }\n", null)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("a prefix ++ or -- on an element of BigInts inside an expression"));
}
