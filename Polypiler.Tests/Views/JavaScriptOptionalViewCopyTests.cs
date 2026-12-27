using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Views;

/// <summary>
/// A copy of a typed array that may be null (#3842), as <c>asymmetric/faest.js</c> opens a signed message: <c>let message = null</c>,
/// <c>message = sm.subarray(…)</c>, <c>return Array.from(message)</c>. The copy is of the memory the variable holds, which traps where
/// it holds none, as node throws a TypeError; the import used to stop with an internal compiler error. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptOptionalViewCopyTests {

  private const string Source = """
    /** @param {Uint8Array} sm @returns {uint8[]} */
    function open(sm) {
      /** @type {Uint8Array} */
      let message = null;
      if (sm.length >= 2) message = sm.subarray(1, sm.length - 1);
      return Array.from(message);
    }
    /** @param {Uint8Array} sm @returns {uint8[]} */
    function spread(sm) {
      /** @type {Uint8Array} */
      let message = null;
      if (sm.length >= 2) message = sm.subarray(0, sm.length);
      return [...message];
    }
    class K {
      constructor() { /** @type {Uint8Array} */ this.m = null; }
      /** @param {Uint8Array} sm */
      keep(sm) { this.m = sm.subarray(0, 2); }
      /** @returns {uint8[]} */
      out() { return Array.from(this.m); }
    }
    /** @param {number} n @returns {number} */
    export function f(n) {
      const a = new Uint8Array(n);
      for (let i = 0; i < n; ++i) a[i] = i + 1;
      const r = open(a), s = spread(a);
      const k = new K(); k.keep(a);
      const o = k.out();
      return r.length * 1000 + (r.length > 0 ? r[0] : 0) * 100 + s.length * 10 + o[1];
    }
    /** @returns {number} */
    export function g() { return open(new Uint8Array(1)).length; }
    """;

  private static IrModule Import() {
    var result = JavaScriptFrontend.Import("m.mjs", Source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == Polypiler.Core.DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: Array.from of a local and of a field, a spread of a local; the part of none of
  /// the array (n = 2: an empty copy) and of some of it.
  /// </summary>
  [TestCase(2.0, 22.0)]
  [TestCase(4.0, 2242.0)]
  public void ACopyOfATypedArrayThatMayBeNull_IsOfWhatItHolds(double n, double node) {
    var module = Import();
    Assert.That(IrInterpreter.Call(module, "f", [n]), Is.EqualTo(node));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, [n]), Is.EqualTo(node), text);
  }

  /// <summary>Error path: a copy of the variable while it holds null traps, where node throws "object null is not iterable".</summary>
  [Test]
  public void ACopyOfNull_Traps() {
    var module = Import();
    Assert.That(() => IrInterpreter.Call(module, "g", []), Throws.Exception);
    Assert.That(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false).Method("g").Invoke(null, []), Throws.Exception);
  }

  /// <summary>Error path: the verifier refuses a view operation of an operand that may be null, as of a view with no element, and never throws.</summary>
  [Test]
  public void AViewOperandThatMayBeNull_IsIllTyped() {
    var held = new IrLocal("m", IrType.Optional(IrType.Memory(IrType.U8)));
    var elementless = new IrLocal("e", IrType.Span(null!));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Void, [held, elementless], [], new IrBlock([
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewToArray, IrType.Array(IrType.U8), [new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), [new IrLocalRef(held)])])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [new IrLocalRef(elementless)]))]))]);
    var messages = IrVerifier.Verify(module).Select(diagnostic => diagnostic.Message).ToList();
    Assert.That(messages, Has.Some.Contains("ViewOf"), string.Join("; ", messages));
    Assert.That(messages, Has.Some.Contains("ViewLength"), string.Join("; ", messages));
  }

}
