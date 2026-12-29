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
/// A call through <c>super</c> of a method no class up the chain declares (#4157, stream/shrinking-generator.js's
/// <c>super.ClearData()</c>): node throws a TypeError at the call, after what comes before it has run (ECMA-262 §13.3.7,
/// §13.3.6.2), so the call is that throw. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptSuperMissingMethodTests {

  private const string Source = """
    class Base { constructor() { /** @type {int32} */ this.v = 5; } Kept() { return 7; } }
    class Derived extends Base {
      constructor() { super(); }
      ClearData() { this.v = 0; super.ClearData(); }
      Kept() { return super.Kept() + 1; }
    }
    /** @returns {int32} */
    export function run() { const d = new Derived(); try { d.ClearData(); return 1; } catch (e) { return -1; } }
    /** @returns {int32} */
    export function stored() { const d = new Derived(); try { d.ClearData(); } catch (e) { return d.v * 100 + (e instanceof TypeError ? 1 : 2); } return 9; }
    /** @returns {int32} */
    export function kept() { return new Derived().Kept(); }
    """;

  private static ImportResult _imported = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("missing.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
  }

  /// <summary>
  /// Happy path, boundary and exception: the call throws a TypeError a catch catches, the store before it is kept, and a method the
  /// base has is called through super as before.
  /// </summary>
  [TestCase("run", -1, TestName = "ACallThroughSuperOfAMissingMethod_Throws")]
  [TestCase("stored", 1, TestName = "ACallThroughSuperOfAMissingMethod_ThrowsATypeErrorAfterTheStoreBefore")]
  [TestCase("kept", 8, TestName = "ACallThroughSuperOfAMethodTheBaseHas_CallsIt")]
  public void ACallThroughSuper(string function, int expected) {
    Assert.That(Convert.ToInt32(IrInterpreter.Call(_imported.Module!, function, [])), Is.EqualTo(expected), "interpreted");
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToInt32(compiled.Method(function).Invoke(null, [])), Is.EqualTo(expected), "C#");
  }

  /// <summary>
  /// Error path: arguments node evaluates before it finds no method stay refused where they may have an effect, and so does the method
  /// read as a value or a call whose value is used.
  /// </summary>
  [TestCase("super.ClearData(this.bump());", "whose arguments may have an effect", TestName = "ArgumentsWithAnEffect_AreRefused")]
  [TestCase("this.v = super.ClearData();", "whose value is used", TestName = "TheValueOfTheCall_IsRefused")]
  [TestCase("const f = super.ClearData; f();", "reads no getter of the base class", TestName = "TheMissingMethodReadAsAValue_IsRefused")]
  public void ACallThroughSuperOfAMissingMethod_ThatIsRefused(string body, string reason) {
    var imported = JavaScriptFrontend.Import("refused.mjs", $$"""
      class Base { constructor() { /** @type {int32} */ this.v = 5; } }
      class Derived extends Base {
        constructor() { super(); }
        /** @returns {int32} */ bump() { this.v++; return this.v; }
        ClearData() { {{body}} }
      }
      /** @returns {int32} */
      export function run() { const d = new Derived(); d.ClearData(); return d.v; }
      """);
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contain(reason));
  }

  /// <summary>Equivalence: a pure argument, a constant, is no effect, and the call throws.</summary>
  [Test]
  public void APureArgument_LeavesTheCallAThrow() {
    var imported = JavaScriptFrontend.Import("pure.mjs", """
      class Base { constructor() { /** @type {int32} */ this.v = 5; } }
      class Derived extends Base { constructor() { super(); } ClearData() { this.v = 0; super.ClearData(3); } }
      /** @returns {int32} */
      export function run() { const d = new Derived(); try { d.ClearData(); return 1; } catch (e) { return d.v - 1; } }
      """);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(Convert.ToInt32(IrInterpreter.Call(imported.Module!, "run", [])), Is.EqualTo(-1));
  }

}
