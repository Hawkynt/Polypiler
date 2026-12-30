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
/// An initializer may call a function that reads or writes variables of the module declared before it (#2652), as
/// <c>block/kalyna.js</c> builds its T-tables from <c>SB</c> and <c>MDS</c>: the module evaluates its declarations in source order
/// (ECMA-262 §16.2), and the module's initializer assigns the variable there (#2641). One that reaches the variable itself or one
/// declared after it stays refused, where JavaScript throws a ReferenceError. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptInitializerCallTests {

  private const string Tables = """
    let SB = [3, 1, 4, 1];
    /** @returns {number[]} */
    function build() { const t = []; for (let i = 0; i < SB.length; i++) t.push(SB[i] * 2 + 1); return t; }
    function twice() { return build(); }
    const T = twice();
    /** @param {number} i @returns {number} */
    export function f(i) { return T[i] * 10 + T.length; }
    """;

  private const string Counted = """
    let calls = 0;
    /** @returns {number} */
    function h() { calls = calls + 1; return calls * 7; }
    const K = h();
    const W = 'w' + h();
    /** @param {number} i @returns {number} */
    export function f(i) { return K * 1000 + W.length * 100 + calls * 10 + i; }
    """;

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("calls.mjs", source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static double Run(IrModule module, double i) {
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    var expected = System.Convert.ToDouble(IrInterpreter.Call(module, "f", [i]));
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [i])), Is.EqualTo(expected));
    return expected;
  }

  /// <summary>Happy path: a list built through two calls from an earlier table is given its value when the module loads.</summary>
  [TestCase(0.0, 74.0)]
  [TestCase(2.0, 94.0)]
  [TestCase(3.0, 34.0)]
  public void AListBuiltFromAnEarlierTable_IsAssignedWhenTheModuleLoads(double i, double node) {
    var module = Imported(Tables);
    Assert.That(module.Functions.Single(function => function.Name == module.Initializer).Body.Statements.OfType<IrGlobalAssign>().Select(assign => assign.Global.Name), Is.EqualTo(new[] { "T" }));
    Assert.That(Run(module, i), Is.EqualTo(node));
  }

  /// <summary>Equivalence classes and boundary: a number and a string whose calls read and write the same earlier variable, which keeps both writes.</summary>
  [TestCase(0.0, 7320.0)]
  [TestCase(5.0, 7325.0)]
  public void CallsThatWriteAnEarlierVariable_RunInSourceOrder(double i, double node)
    => Assert.That(Run(Imported(Counted), i), Is.EqualTo(node));

  /// <summary>Error path: a call that reads the variable it initializes stays refused.</summary>
  [Test]
  public void ACallThatReadsTheVariableItself_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("calls.mjs", "/** @returns {number} */\nfunction own() { return X + 1; }\nconst X = own();\nexport function f() { return X; }\n", null)
      .Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("an initializer that calls own, which reads or writes a variable of the module"));

  /// <summary>Error path: GlobalsReached refuses no module.</summary>
  [Test]
  public void GlobalsReached_RefusesNoModule()
    => Assert.That(() => IrVerifier.GlobalsReached(null!), Throws.ArgumentNullException);
}
