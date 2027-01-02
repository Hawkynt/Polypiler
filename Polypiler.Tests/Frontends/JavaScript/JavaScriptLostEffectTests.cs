using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// What a program does on the way to a value its types alone decide, and an end that is undefined: an assignment that is a condition or
/// the operand of <c>Array.isArray</c> or a test of a number (#4918), an argument past the parameters (#4508), <c>typeof</c> of a function
/// written in place (#4509) and the end of a part that is <c>undefined</c>, which is the length (#4800). Each was lost without a word, or ended in
/// an internal error. Every function takes 0 to 3; the expected values are node's (22.23.3), which the end-to-end test runs on the source itself.
/// </summary>
[TestFixture]
public sealed class JavaScriptLostEffectTests {

  private const string Lists = "const S = [[3, 3], [4, 4]]; let T = [[1, 1], [2, 2]]; ";

  private const string Counter = "let c = 0; function step() { c++; return c; } function h() { c += 10; return 1; } ";

  private const string Filled = "const a = new Uint8Array(8); for (let i = 0; i < 8; ++i) a[i] = i + 1; ";

  private const string Digest = "let t = r.length * 100; for (let i = 0; i < r.length; ++i) t += r[i]; return t;";

  /// <summary>A module, and what its <c>f</c> gives for 0, 1, 2 and 3 in turn: <c>!</c> where it throws.</summary>
  private static readonly (string Name, string Source, string Expected)[] _modules = [
    // #4918, happy path: the branch the assignment decides works on what it assigned.
    ("ConditionAnd", Lists + "/** @param {int32} k */ export function f(k) { if (k > 1 && (T = S)) return T[0][0]; return 0; }", "0 0 3 3"),
    // #4918, equivalence classes: ?:, !, a loop, a local, a field, a fixed Array, a typed array, a number test.
    ("ConditionChoice", Lists + "/** @param {int32} k */ export function f(k) { const z = (T = S) ? 1 : 0; return T[0][0] * 10 + z + k; }", "31 32 33 34"),
    ("ConditionNot", Lists + "/** @param {int32} k */ export function f(k) { let n = k; if (!(T = S)) n = 5; return T[0][0] * 10 + n; }", "30 31 32 33"),
    ("ConditionLoop", Lists + "/** @param {int32} k */ export function f(k) { let n = 0; while (n < k && (T = S)) n++; return T[0][0] * 10 + n; }", "10 31 32 33"),
    ("ConditionLocal", "const S = [[3, 3], [4, 4]]; /** @param {int32} k */ export function f(k) { let T = [[1, 1], [2, 2]]; const z = (T = S) ? 1 : 0; return T[0][0] * 10 + z + k; }", "31 32 33 34"),
    ("ConditionField", "class C { constructor() { this.t = [[1, 1], [2, 2]]; } go(s) { return (this.t = s) ? 1 : 0; } } /** @param {int32} k */ export function f(k) { const c = new C(); const z = c.go([[3, 3], [4, 4]]); return c.t[0][0] * 10 + z + k; }", "31 32 33 34"),
    ("IsArrayList", Lists + "/** @param {int32} k */ export function f(k) { const z = Array.isArray(T = S) ? 1 : 0; return T[0][0] * 10 + z + k; }", "31 32 33 34"),
    ("IsArrayFixed", "const S = [3, 3]; let T = [1, 2]; /** @param {int32} k */ export function f(k) { const z = Array.isArray(T = S) ? 1 : 0; return T[0] * 10 + z + k; }", "31 32 33 34"),
    ("IsArrayTyped", "const S = new Uint8Array([3, 3]); let T = new Uint8Array([1, 2]); /** @param {int32} k */ export function f(k) { const z = Array.isArray(T = S) ? 1 : 0; return T[0] * 10 + z + k; }", "30 31 32 33"),
    ("NumberTest", "let s = 'a'; /** @param {int32} k */ export function f(k) { const z = Number.isInteger(s = 'bc') ? 1 : 0; return s.length * 10 + z + k; }", "20 21 22 23"),
    // #4918, boundary: an empty list counts as true as well.
    ("ConditionEmpty", Lists + "/** @param {int32} k */ export function f(k) { const z = (T = []) ? 1 : 0; return T.length * 10 + z + k; }", "1 2 3 4"),

    // #4508, error path: an argument that throws throws at the call, of a function, a method with and without parameters, a static one, new.
    ("SurplusThrows", Counter + "/** @param {uint8[]} a @returns {int32} */ function g(a) { return step(a.length); } /** @param {int32} n @returns {int32} */ export function f(n) { return n === 0 ? g([1, 2]) : g(null); }", "1 ! ! !"),
    ("SurplusStatement", Counter + "/** @param {uint8[]} a @returns {int32} */ function g(a) { step(a.length); return 3; } /** @param {int32} n @returns {int32} */ export function f(n) { return n === 0 ? g([1, 2]) : g(null); }", "3 ! ! !"),
    ("SurplusMethod", "class K { /** @returns {int32} */ m() { return 1; } } /** @param {uint8[]} a @returns {int32} */ function g(a) { const k = new K(); return k.m(a.length); } /** @param {int32} n @returns {int32} */ export function f(n) { return n === 0 ? g([1, 2]) : g(null); }", "1 ! ! !"),
    ("SurplusMethodOfOne", "class K { /** @param {int32} x @returns {int32} */ m(x) { return x; } } /** @param {uint8[]} a @returns {int32} */ function g(a) { const k = new K(); return k.m(4, a.length); } /** @param {int32} n @returns {int32} */ export function f(n) { return n === 0 ? g([1, 2]) : g(null); }", "4 ! ! !"),
    ("SurplusStatic", "class K { /** @returns {int32} */ static m() { return 1; } } /** @param {uint8[]} a @returns {int32} */ function g(a) { return K.m(a.length); } /** @param {int32} n @returns {int32} */ export function f(n) { return n === 0 ? g([1, 2]) : g(null); }", "1 ! ! !"),
    ("SurplusNew", "class K { constructor() { this.v = 1; } } /** @param {uint8[]} a @returns {int32} */ function g(a) { const k = new K(a.length); return k.v; } /** @param {int32} n @returns {int32} */ export function f(n) { return n === 0 ? g([1, 2]) : g(null); }", "1 ! ! !"),
    ("SurplusQuotient", Counter + "/** @param {bigint} a @param {bigint} b @returns {int32} */ function g(a, b) { return step(a / b); } /** @param {int32} n @returns {int32} */ export function f(n) { return g(4n, n === 1 ? 0n : 2n); }", "1 ! 2 3"),
    // #4508, equivalence classes: a call, an assignment, steps, in the order of the arguments, behind the object and before the function.
    ("SurplusCall", Counter + "/** @param {int32} n @returns {int32} */ export function f(n) { return step(h()); }", "11 22 33 44"),
    ("SurplusAssignment", Counter + "/** @param {int32} n @returns {int32} */ export function f(n) { return step(c = 50); }", "51 51 51 51"),
    ("SurplusOrder", Counter + "/** @param {int32} a @returns {int32} */ function two(a) { return a * 100 + c; } /** @param {int32} n @returns {int32} */ export function f(n) { return two(step(), h()); }", "111 1222 2333 3444"),
    ("SurplusSteps", "/** @param {int32} a @param {int32} b @returns {int32} */ function two(a, b) { return a * 100 + b; } /** @param {int32} n @returns {int32} */ export function f(n) { let q = n; return two(q++, q++, q++, q++) * 100 + q; }", "104 10205 20306 30407"),
    ("SurplusWritesAnArgument", "/** @param {int32} a @param {int32} b @returns {int32} */ function two(a, b) { return a * 100 + b; } /** @param {int32} n @returns {int32} */ export function f(n) { let q = n; return two(q, q + 1, q = 50) + q; }", "51 152 253 354"),
    ("SurplusReceiver", "let c = 0; class K { /** @param {int32} v */ constructor(v) { this.v = v; } /** @returns {int32} */ m() { return this.v + c; } } function mk() { c = c * 2 + 1; return new K(5); } function h() { c += 10; return 1; } /** @param {int32} n @returns {int32} */ export function f(n) { return mk().m(h()); }", "16 38 82 170"),
    ("SurplusSuperMethod", "let c = 0; function h() { c += 10; return 1; } class B { /** @returns {int32} */ m() { return c; } } class K extends B { /** @returns {int32} */ m() { return super.m(h()) + 1; } } /** @param {int32} n @returns {int32} */ export function f(n) { return new K().m(); }", "11 21 31 41"),
    // #4508, regression: an argument that does nothing stays dropped.
    ("SurplusLiteral", Counter + "/** @param {int32} n @returns {int32} */ export function f(n) { return step(7, 'x'); }", "1 2 3 4"),

    // #4509: the function is made, not run, even where its body throws.
    ("TypeofArrow", "/** @param {int32} n @returns {string} */ export function f(n) { return typeof (() => n); }", "function function function function"),
    ("TypeofFunction", "/** @param {int32} n @returns {string} */ export function f(n) { return typeof (function () { return n; }); }", "function function function function"),
    ("TypeofThrowing", "/** @param {int32} n @returns {string} */ export function f(n) { return typeof (() => { throw new Error('x'); }); }", "function function function function"),
    ("TypeofCompared", "/** @param {int32} n @returns {int32} */ export function f(n) { return typeof (() => n) === 'function' ? n : -1; }", "0 1 2 3"),

    // #4800: left out at 0 and 1, and an end of 2 and 3; of a typed array, a list and a string; a double and an int32.
    ("SliceTyped", "/** @param {Uint8Array} a @param {number} b @param {number} [e] @returns {number} */ function p(a, b, e) { const r = a.slice(b, e); " + Digest + " } /** @param {number} n @returns {number} */ export function f(n) { " + Filled + "return n < 2 ? p(a, 1) : p(a, 1, n); }", "735 735 102 205"),
    ("SliceInt32", "/** @param {Uint8Array} a @param {int32} b @param {int32} [e] @returns {number} */ function p(a, b, e) { const r = a.slice(b, e); " + Digest + " } /** @param {int32} n @returns {number} */ export function f(n) { " + Filled + "return n < 2 ? p(a, 1) : p(a, 1, n); }", "735 735 102 205"),
    ("SliceList", "/** @param {number[]} a @param {number} b @param {number} [e] @returns {number} */ function p(a, b, e) { const r = a.slice(b, e); " + Digest + " } /** @param {number} n @returns {number} */ export function f(n) { const a = []; for (let i = 0; i < 8; ++i) a.push(i + 1); return n < 2 ? p(a, 1) : p(a, 1, n); }", "735 735 102 205"),
    ("SliceString", "/** @param {string} a @param {number} [e] @returns {string} */ function p(a, e) { return a.slice(1, e); } /** @param {number} n @returns {string} */ export function f(n) { return n < 2 ? p('abcdef') : p('abcdef', n); }", "bcdef bcdef b bc"),
    ("Substring", "/** @param {string} a @param {number} [e] @returns {string} */ function p(a, e) { return a.substring(1, e); } /** @param {number} n @returns {string} */ export function f(n) { return n < 2 ? p('abcdef') : p('abcdef', n); }", "bcdef bcdef b bc"),
    ("Substr", "/** @param {string} a @param {number} [e] @returns {string} */ function p(a, e) { return a.substr(1, e); } /** @param {number} n @returns {string} */ export function f(n) { return n < 2 ? p('abcdef') : p('abcdef', n); }", "bcdef bcdef bc bcd"),
    // #4800, equivalence classes: undefined written out, and a place that holds undefined, null (0) and a number.
    ("SliceUndefined", "/** @param {number} n @returns {number} */ export function f(n) { " + Filled + "const r = a.slice(n, undefined); return r.length; }", "8 7 6 5"),
    ("SliceBoth", "/** @param {Uint8Array} a @param {number|null} [e] @returns {number} */ function p(a, e) { const r = a.slice(1, e); " + Digest + " } /** @param {number} n @returns {number} */ export function f(n) { " + Filled + "return n < 1 ? p(a) : n < 2 ? p(a, null) : p(a, n); }", "735 0 102 205"),
    // #4800, boundaries: an empty array, a begin at the length and past it, an end that is negative.
    ("SliceEmpty", "/** @param {Uint8Array} a @param {number} b @param {number} [e] @returns {number} */ function p(a, b, e) { return a.slice(b, e).length; } /** @param {number} n @returns {number} */ export function f(n) { return n < 3 ? p(new Uint8Array(2), n + 1) * 10 + p(new Uint8Array(0), n) : p(new Uint8Array(4), 1, -1); }", "10 0 0 2"),
    // #4800, regression: the count of splice that is undefined stays 0.
    ("Splice", "/** @param {number[]} a @param {number} [e] */ function p(a, e) { a.splice(1, e); return a.length; } /** @param {number} n @returns {number} */ export function f(n) { const a = [1, 2, 3, 4]; a.push(5); return n < 2 ? p(a, undefined) : p(a, n); }", "5 5 3 2")
  ];

  private static TestCaseData[] Modules => [.. _modules.Select(module => new TestCaseData(module.Source, module.Expected).SetArgDisplayNames(module.Name))];

  private static IrModule Import(string source) {
    var imported = JavaScriptFrontend.Import("m.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  /// <summary>Each module in C#, whose statics keep what the calls before left, as node's module does.</summary>
  [TestCaseSource(nameof(Modules))]
  public void AModule_GivesWhatNodeGives(string source, string expected) {
    var method = GeneratedCSharp.Compile(LegalizedCSharp.Emit(IrMissingSets.ToStructs(Import(source)), CSharpProfile.Default)[0].Content, false).Method("f");
    string Of(int argument) {
      try {
        return Convert.ToString(method.Invoke(null, [Convert.ChangeType(argument, method.GetParameters()[0].ParameterType)]), System.Globalization.CultureInfo.InvariantCulture)!;
      } catch (System.Reflection.TargetInvocationException) {
        return "!";
      }
    }

    Assert.That(string.Join(" ", new[] { 0, 1, 2, 3 }.Select(Of)), Is.EqualTo(expected));
  }

  /// <summary>Error paths: what is still refused is refused by name.</summary>
  [TestCase("function next() { return [[3, 3]]; } export function f(k) { return next() ? 1 : 0; }", "as a condition")]
  [TestCase("function next() { return [[3, 3]]; } export function f(k) { return Array.isArray(next()) ? 1 : 0; }", "Array.isArray of an operand with an effect")]
  [TestCase("/** @param {number} n */ export function f(n) { const a = new Uint8Array(8); return a.slice(1, null).length; }", "a position of null")]
  public void WhatIsNotEvaluated_IsRefused(string source, string message) {
    var imported = JavaScriptFrontend.Import("m.mjs", source);
    Assert.That(imported.Module, Is.Null);
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message));
  }

  /// <summary>The oracle: node runs every source and its JavaScript translation, and both give the expected values.</summary>
  [Test, Category("EndToEnd")]
  public void Node_GivesTheExpectedValues_OfTheSourceAndTheTranslation() {
    var folder = Directory.CreateTempSubdirectory("polypiler-lost-").FullName;
    try {
      foreach (var (name, source, _) in _modules) {
        File.WriteAllText(Path.Combine(folder, name + ".src.mjs"), source);
        File.WriteAllText(Path.Combine(folder, name + ".out.mjs"), LegalizedJavaScript.Emit(Import(source), JavaScriptProfile.Default)[0].Content);
      }

      File.WriteAllText(Path.Combine(folder, "run.mjs"), $$"""
        for (const name of [{{string.Join(", ", _modules.Select(module => $"'{module.Name}'"))}}])
          for (const kind of ['src', 'out']) {
            const { f } = await import(`./${name}.${kind}.mjs`);
            console.log(name + ' ' + kind + ' ' + [0, 1, 2, 3].map(n => { try { return String(f(n)); } catch { return '!'; } }).join(' '));
          }
        """);
      using var node = Process.Start(new ProcessStartInfo("node", [Path.Combine(folder, "run.mjs")]) { RedirectStandardOutput = true })!;
      var lines = node.StandardOutput.ReadToEnd().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
      node.WaitForExit();
      Assert.That(lines, Is.EqualTo(_modules.SelectMany(module => new[] { $"{module.Name} src {module.Expected}", $"{module.Name} out {module.Expected}" })));
    } finally {
      Directory.Delete(folder, true);
    }
  }

}
