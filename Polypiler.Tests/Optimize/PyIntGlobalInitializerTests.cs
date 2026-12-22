using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Specialize;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// O0062 narrows the result of a function every return of which it proves bounded and widens it back at the calls it rewrites,
/// those in functions (#2629). A function the initializer of a global calls keeps its result, as <c>block/hpc.js</c>'s tables call
/// <c>ToQWord</c>: the pass does not rewrite initializers, and the module stays well typed. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class PyIntGlobalInitializerTests {

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("tables.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    return imported.Module!;
  }

  private const string Mask = """
    /** @param {BigInt} v @returns {uint64} */
    function q(v) { return (v % 1000n) + 1n; }

    """;

  /// <summary>Happy path and boundary: a table of calls of a global, with a value past 2^64 taken modulo 1000 and stepped; node gives 6 and 428.</summary>
  [TestCase(0, 6.0)]
  [TestCase(1, 428.0)]
  public void AFunctionAGlobalCalls_KeepsItsResult(int index, double node) {
    var module = Imported(Mask + "/** @type {uint64[]} */\nconst P = [q(5n), q((1n << 70n) | 3n)];\n/** @param {number} i @returns {number} */\nexport function g(i) { return Number(P[i]); }\n");
    var specialized = PyIntSpecialization.Run(module).Module;
    Assert.That(IrVerifier.Verify(specialized), Is.Empty);
    Assert.That(specialized.Functions.Single(function => function.Name == "q").ReturnType, Is.EqualTo(IrType.BigInt));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(specialized, "g", [(double)index])), Is.EqualTo(node));
  }

  /// <summary>Equivalence class: a function only functions call is still narrowed, and its calls widened back; node gives 428.</summary>
  [Test]
  public void AFunctionOnlyFunctionsCall_IsNarrowed() {
    var module = Imported(Mask + "/** @returns {number} */\nexport function g() { return Number(q((1n << 70n) | 3n)); }\n");
    var specialized = PyIntSpecialization.Run(module).Module;
    Assert.That(IrVerifier.Verify(specialized), Is.Empty);
    Assert.That(specialized.Functions.Single(function => function.Name == "q").ReturnType, Is.EqualTo(IrType.I32));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(specialized, "g", [])), Is.EqualTo(428.0));
  }
}
