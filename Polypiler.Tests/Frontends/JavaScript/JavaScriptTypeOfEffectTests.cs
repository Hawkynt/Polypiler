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
/// <c>typeof</c> of an operand with an effect evaluates it once and names the kind of what it gives (#3033; ECMA-262 §13.5.3), as
/// asymmetric/cross.js's <c>KeySetup</c> asks <c>typeof keyData.length !== 'number'</c>. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptTypeOfEffectTests {

  private const string Source = """
    let calls = 0;
    function f(x) { calls++; return x * 2; }
    function g(x) { calls++; if (x > 0) return 'y'; }
    function boom(x) { if (x > 5) throw new Error('boom'); return x; }
    class C { m() { calls++; return true; } }
    /** @param {number[]} keyData @returns {number} */
    function check(keyData) { if (typeof keyData.length !== 'number') return -1; return keyData.length; }
    /** @param {int32} k @returns {string} */
    export function run(k) {
      calls = 0;
      const list = [];
      for (let i = 0; i < k; i++) list.push(i);
      let i = 0;
      const parts = [typeof f(k), typeof g(k), typeof new C().m(), typeof new C(), typeof (i++), typeof boom(k), String(check(list)), String(i), String(calls)];
      return parts.join(',');
    }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("effects.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: a call, a call whose result may be undefined (absent at 0, present at 2), a
  /// method call, <c>new</c>, a step and a list's length, each operand evaluated once - three calls and one step.
  /// </summary>
  [TestCase(0, "number,undefined,boolean,object,number,number,0,1,3")]
  [TestCase(2, "number,string,boolean,object,number,number,2,1,3")]
  public void TypeOfAnOperandWithAnEffect_EvaluatesItOnce(int k, string expected) {
    Assert.That(IrInterpreter.Call(_imported.Module!, "run", [k]), Is.EqualTo(expected), "interpreter");
    Assert.That(_compiled.Method("run").Invoke(null, [k]), Is.EqualTo(expected), "C#");
  }

  /// <summary>Error path: an operand that throws throws out of typeof, as node's 'boom'.</summary>
  [Test]
  public void TypeOfAnOperandThatThrows_Throws() {
    Assert.That(() => IrInterpreter.Call(_imported.Module!, "run", [6]), Throws.Exception, "interpreter");
    Assert.That(() => _compiled.Method("run").Invoke(null, [6]), Throws.Exception.With.InnerException.Message.EqualTo("boom"), "C#");
  }

}
