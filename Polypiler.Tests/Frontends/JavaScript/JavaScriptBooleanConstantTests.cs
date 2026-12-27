using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>A <c>const</c> of the module that is <c>true</c> or <c>false</c> is a constant of the IR (#2533). The expected values are node's.</summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptBooleanConstantTests {

  private const string Source = """
    const OFF = false;
    const ON = true;
    let flag = false;
    /** @param {int32} n @param {boolean} inv */
    function g(n, inv) { return inv ? -n : n; }
    /** @param {int32} n */
    export function f(n) { let r = g(n, OFF) * 10 + g(1, ON); if (ON) r += 1000; if (!OFF) r += 2000; return OFF ? 0 : r; }
    /** @param {int32} n */
    export function h(n) { if (n > 0) flag = true; return flag ? 1 : 0; }
    """;

  private static ImportResult _imported = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("flags.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
  }

  /// <summary>Happy path, boundaries and equivalence classes: false and true as arguments, conditions, a negation and a choice.</summary>
  [TestCase(0, 2999.0)]
  [TestCase(5, 3049.0)]
  [TestCase(-3, 2969.0)]
  public void Constants_AreWhatNodeGives(int argument, double expected) {
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "f", [argument])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Both flags are bool constants of the IR, the one a function assigns a variable of the module.</summary>
  [Test]
  public void ConstFlags_AreConstants() {
    Assert.That(_imported.Module!.Constants.Where(constant => constant.Type == IrType.Bool).Select(constant => (constant.Name, constant.Values[0])), Is.EquivalentTo(new[] { ("OFF", 0L), ("ON", 1L) }));
    Assert.That(_imported.Module!.Constants.Select(constant => constant.Name), Has.None.EqualTo("flag"));
  }
}
