using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Collections;

/// <summary>
/// <c>push</c> with spread arguments and <c>a.push.apply(a, b)</c> on a list (#2342), as the Cipher block
/// instances collect their output: the arguments are evaluated left to right into one array (ECMA-262
/// §13.3.8.1, ArgumentListEvaluation), whose elements are then appended in order. The expected values
/// are node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptPushSpreadTests {

  private const string Source = """
    function two() { return [1, 2]; }
    function three() { return [3, 4, 5]; }
    /** @param {boolean} flag @returns {number} */
    function picked(flag) { const out = []; out.push(...(flag ? two() : three())); let s = 0; for (const x of out) s = s * 10 + x; return s; }
    class Holder {
      constructor() { this.items = []; }
      /** @param {number[]} more */
      add(more) { this.items.push.apply(this.items, more); }
    }
    export function returnedTrue() { return picked(true); }
    export function returnedFalse() { return picked(false); }
    export function mixed() { const a = [1, 2]; const out = []; out.push(0, ...a, 9); let s = 0; for (const x of out) s = s * 10 + x; return s; }
    export function fixedArray() { const a = new Array(3); a[0] = 7; a[1] = 8; a[2] = 9; const out = [6]; out.push(...a); let s = 0; for (const x of out) s = s * 10 + x; return s; }
    export function list() { const a = [1]; a.push(2); const out = [0]; out.push(...a, ...a); let s = 0; for (const x of out) s = s * 10 + x; return s; }
    export function typed() { const a = new Uint8Array([250, 251]); const out = [1]; out.push(...a); let s = 0; for (const x of out) s = s * 1000 + x; return s; }
    export function empty() { const out = [1]; out.push(...[]); return out.length; }
    export function self() { const a = [1, 2]; a.push(5); a.push(...a); let s = 0; for (const x of a) s = s * 10 + x; return s; }
    export function applied() { const out = [4]; out.push(5); out.push.apply(out, [6, 7]); let s = 0; for (const x of out) s = s * 10 + x; return s; }
    export function field() { const h = new Holder(); h.add([1, 2]); h.add([3]); let s = 0; for (const x of h.items) s = s * 10 + x; return s; }
    """;

  private static IrModule Import(string source) {
    var result = JavaScriptFrontend.Import("m.mjs", source);
    Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>
  /// Happy path, equivalence classes and boundaries: a spread of a returned array, mixed with values, of
  /// an Array, a list and a typed array, an empty one, the list itself, and <c>push.apply</c> on a name
  /// and on a field of <c>this</c>; the interpreter and the compiled C# give what node gives.
  /// </summary>
  [TestCase("returnedTrue", "12")]
  [TestCase("returnedFalse", "345")]
  [TestCase("mixed", "129")]
  [TestCase("fixedArray", "6789")]
  [TestCase("list", "1212")]
  [TestCase("typed", "1250251")]
  [TestCase("empty", "1")]
  [TestCase("self", "125125")]
  [TestCase("applied", "4567")]
  [TestCase("field", "123")]
  public void Push_AppendsWhatNodeAppends(string function, string expected) {
    var module = Import(Source);
    Assert.That(Convert.ToString(IrInterpreter.Call(module, function, []), System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(expected));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(Convert.ToString(GeneratedCSharp.Compile(text, false).Method(function).Invoke(null, []), System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(expected), text);
  }

  /// <summary>Exception: two spread arguments of another call (one spread last gives the parameters, #2507), <c>apply</c> on another receiver and a spread of a string are refused by name.</summary>
  [TestCase("function g(x) { return x; } export function f() { const a = [1]; return g(...a, ...a); }", "'a spread argument' is not supported yet")]
  [TestCase("export function f() { const a = [1]; const b = [2]; a.push(3); a.push.apply(b, a); return a.length; }", "a call of a.push.apply")]
  [TestCase("export function f() { const a = [1]; a.push(2); a.push.apply(a[0], a); return a.length; }", "a call of a.push.apply")]
  [TestCase("class H { constructor() { this.p = []; this.q = []; } m() { this.p.push(1); this.p.push.apply(this.q, [2]); return this.p.length; } } export function f() { return new H().m(); }", "a call of this.p.push.apply")]
  [TestCase("export function f() { const a = [\"x\"]; a.push(...\"yz\"); return a.length; }", "a spread of string")]
  public void Construct_IsRefused(string source, string refusal) {
    var result = JavaScriptFrontend.Import("m.mjs", source);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(refusal));
  }

}
