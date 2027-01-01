using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Globals;

/// <summary>
/// Constants of the module that only the initializers of other variables of the module read (#2666), as
/// <c>stream/darkcrypt-sfinks.js</c> splits <c>const GF_TABLES = buildGfTables()</c> into its exponent and logarithm tables: they
/// are variables of the module as well, computed once in source order. What the interpreter computes and what C# compiles and
/// runs; the expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptStateReadByInitializerTests {

  private const string Steps = """
    /** @returns {uint8[][]} */
    function build() { const e = new Uint8Array(4), l = new Uint8Array(4); for (let i = 0; i < 4; i++) { e[i] = i * 3; l[i] = i + 1; } return [e, l]; }
    const GF = build();
    const EXP = GF[0];
    const LOG = GF[1];
    const A = Math.imul(3, 5);
    const B = A + 1;
    const C = B * 2;
    /** @param {number} i @returns {number} */
    export function f(i) { return EXP[i] * 100 + LOG[i] + C * 1000; }
    """;

  private static IrModule Imported() {
    var imported = JavaScriptFrontend.Import("steps.mjs", Steps, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  /// <summary>Happy path, boundary and equivalence classes: a table split in two, and a chain of three computed numbers.</summary>
  [TestCase(0.0, 32001.0)]
  [TestCase(2.0, 32603.0)]
  public void AConstantOnlyInitializersRead_IsComputedOnce(double i, double node) {
    var module = Imported();
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "f", [i])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("f").Invoke(null, [i])), Is.EqualTo(node));
  }

  /// <summary>Boundary: what the variables need is state of the module, a constant only the top level reads is not.</summary>
  [Test]
  public void AConstantNoVariableNeeds_StaysNoVariable() {
    Assert.That(Imported().Globals.Select(global => global.Name), Is.SupersetOf(new[] { "GF", "A", "B" }));
    var alone = JavaScriptFrontend.Import("steps.mjs", Steps + "const UNUSED = Math.imul(7, 7);\n", null).Module!;
    Assert.That(alone.Globals.Select(global => global.Name), Does.Not.Contain("UNUSED"));
  }
}
