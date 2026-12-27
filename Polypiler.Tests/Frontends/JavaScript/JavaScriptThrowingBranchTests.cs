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
/// A branch that never runs to its end because it throws assigns nothing the read behind the <c>if</c> needs (#2621), as
/// <c>special/totp.js</c> picks its hash name in an <c>if … else if …</c> whose last <c>else</c> throws. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptThrowingBranchTests {

  private const string Source = """
    /** @param {number} n @returns {number} */
    export function chain(n) { let s; if (n === 1) { s = 2; } else if (n === 2) { s = 3; } else { const m = "no " + n; throw new Error(m); } return s * 10; }
    /** @param {number} n @returns {number} */
    export function inner(n) { let s; if (n > 0) { s = n; } else { if (n === 0) throw new Error("zero"); else throw new Error("below"); } return s + 1; }
    /** @param {number} n @returns {number} */
    export function mixed(n) { let s; if (n > 5) { return -1; } else if (n > 0) { s = n * 2; } else { throw new Error("x"); } return s; }
    """;

  private static IrModule _module = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    var imported = JavaScriptFrontend.Import("throwing.mjs", Source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    _module = imported.Module!;
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_module, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path and equivalence classes: a throw after another statement of the block, an inner if whose branches both throw, and a
  /// return in one branch beside a throw in another; node's values on each path that assigns.
  /// </summary>
  [TestCase("chain", 1.0, 20.0)]
  [TestCase("chain", 2.0, 30.0)]
  [TestCase("inner", 1.0, 2.0)]
  [TestCase("inner", 6.0, 7.0)]
  [TestCase("mixed", 1.0, 2.0)]
  [TestCase("mixed", 3.0, 6.0)]
  [TestCase("mixed", 6.0, -1.0)]
  public void AReadBehindAThrowingBranch_IsAssigned(string function, double n, double node) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_module, function, [n])), Is.EqualTo(node));
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, [n])), Is.EqualTo(node));
  }

  /// <summary>Boundaries: the paths that throw, where node throws, never read the variable.</summary>
  [TestCase("chain", 3.0)]
  [TestCase("chain", 0.0)]
  [TestCase("inner", 0.0)]
  [TestCase("inner", -1.0)]
  [TestCase("mixed", 0.0)]
  public void APathThatThrows_Throws(string function, double n) {
    Assert.That(() => IrInterpreter.Call(_module, function, [n]), Throws.Exception);
    Assert.That(() => _compiled.Method(function).Invoke(null, [n]), Throws.Exception);
  }

  /// <summary>Error paths: a last branch that is missing, or that throws on one of its paths only, may reach the read unassigned.</summary>
  [TestCase("let s; if (n === 1) { s = 2; } else if (n === 2) { s = 3; } return s;")]
  [TestCase("let s; if (n === 1) { s = 2; } else { if (n === 0) throw new Error(\"zero\"); } return s;")]
  public void ABranchThatMayRunToItsEnd_IsRefused(string body) {
    var imported = JavaScriptFrontend.Import("open.mjs", $"/** @param {{number}} n @returns {{number}} */\nexport function f(n) {{ {body} }}\n");
    Assert.That(imported.Diagnostics.Any(diagnostic => diagnostic.Message.Contains("'s' may be read before it is assigned", StringComparison.Ordinal)), Is.True, string.Join("; ", imported.Diagnostics));
  }
}
