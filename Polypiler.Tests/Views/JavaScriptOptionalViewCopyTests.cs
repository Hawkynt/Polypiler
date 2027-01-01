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

  private static IrModule Import(string source = Source) {
    var result = JavaScriptFrontend.Import("m.mjs", source);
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

  /// <summary>
  /// The methods of a typed array that may be null - a part, a copy of all or of a part, a fill, of a local and of a field - work on the
  /// memory it holds: a write through the part and the fill reach the array, a write into the copy does not.
  /// </summary>
  private const string Methods = """
    class K {
      constructor() { /** @type {Uint8Array} */ this.m = null; }
      /** @param {Uint8Array} a */
      keep(a) { this.m = a.subarray(0, 3); }
    }
    /** @param {number} n @param {number} how @returns {number} */
    export function f(n, how) {
      const a = new Uint8Array(n);
      for (let i = 0; i < n; ++i) a[i] = i + 1;
      /** @type {Uint8Array} */
      let m = null;
      const k = new K();
      if (n >= 3) { m = a.subarray(1, n); k.keep(a); }
      if (how === 0) { const r = m.subarray(1); r[0] = 90; return r.length * 1000 + a[2]; }
      if (how === 1) { const r = m.slice(); r[0] = 90; return r.length * 1000 + a[1]; }
      if (how === 2) { const r = m.slice(1); return r.length * 1000 + r[0]; }
      if (how === 3) { m.fill(7); return a[0] * 100 + a[n - 1]; }
      if (how === 4) { const r = k.m.slice(-1); return r.length * 1000 + r[0]; }
      k.m.fill(9);
      return a[2] * 100 + n;
    }
    """;

  /// <summary>Happy path, boundary (n = 3, a part of two elements) and equivalence classes: each method, of a local and of a field.</summary>
  [TestCase(3.0, 0.0, 1090.0)]
  [TestCase(5.0, 0.0, 3090.0)]
  [TestCase(3.0, 1.0, 2002.0)]
  [TestCase(5.0, 2.0, 3003.0)]
  [TestCase(5.0, 3.0, 107.0)]
  [TestCase(5.0, 4.0, 1003.0)]
  [TestCase(3.0, 5.0, 903.0)]
  public void AMethodOfATypedArrayThatMayBeNull_WorksOnWhatItHolds(double n, double how, double node) {
    var module = Import(Methods);
    Assert.That(IrInterpreter.Call(module, "f", [n, how]), Is.EqualTo(node));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, [n, how]), Is.EqualTo(node), text);
  }

  /// <summary>Error path, just outside the boundary: each method traps while the place holds null, where node throws "Cannot read properties of null".</summary>
  [Test]
  public void AMethodOfNull_Traps([Values(0.0, 1.0, 2.0, 3.0, 4.0, 5.0)] double how) {
    var module = Import(Methods);
    Assert.That(() => IrInterpreter.Call(module, "f", [2.0, how]), Throws.Exception);
    Assert.That(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false).Method("f").Invoke(null, [2.0, how]), Throws.Exception);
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
