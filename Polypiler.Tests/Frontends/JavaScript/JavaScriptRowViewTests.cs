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
/// Views in an array literal passed where JSDoc states an array of typed arrays that the function reads in place (#3131): the
/// rows' elements and lengths, written by no one, so each view is passed as a copy nobody can tell from it (#2839), as
/// asymmetric/cross.js's <c>CsprngInit(p, [seed], …)</c> passes views. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptRowViewTests {

  private const string Source = """
    /** @param {uint8[][]} parts @returns {int32} */
    function total(parts) {
      let s = 0;
      for (let i = 0; i < parts.length; ++i) {
        s = s * 10 + parts[i].length;
        for (let j = 0; j < parts[i].length; ++j) s += parts[i][j];
      }
      return s;
    }
    /** @param {int32} n @returns {uint8[]} */
    function made(n) { const d = new Uint8Array(n); for (let i = 0; i < n; ++i) d[i] = i + 1; return d; }
    /** @param {int32} n @param {int32} from @returns {int32} */
    export function one(n, from) { const d = made(n); return total([d.subarray(from)]); }
    /** @param {int32} n @returns {int32} */
    export function mixed(n) { const d = made(n); return total([d, d.subarray(n > 1 ? 1 : 0, n)]); }
    /** @param {int32} n @returns {int32} */
    export function whole(n) { return total([made(n)]); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("rows.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static double Call(string function, params object[] arguments) {
    var interpreted = Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, arguments));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(interpreted), "C#");
    return interpreted;
  }

  /// <summary>Happy path and boundaries: a view of all of it, an empty one, one past its start; arrays of none, one and three elements.</summary>
  [TestCase(0, 0, 0)]
  [TestCase(1, 0, 2)]
  [TestCase(1, 1, 0)]
  [TestCase(3, 0, 9)]
  [TestCase(3, 1, 7)]
  [TestCase(3, 3, 0)]
  public void AViewReadInPlace(int n, int from, int node) => Assert.That(Call("one", n, from), Is.EqualTo(node));

  /// <summary>Equivalence: a typed array beside a view in the literal, and a typed array alone in another call.</summary>
  [TestCase("mixed", 0, 0)]
  [TestCase("mixed", 1, 22)]
  [TestCase("mixed", 3, 97)]
  [TestCase("whole", 0, 0)]
  [TestCase("whole", 3, 9)]
  public void ATypedArrayBesideAView(string function, int n, int node) => Assert.That(Call(function, n), Is.EqualTo(node));

  /// <summary>Error paths: a function that writes an element of a row, or steps one, would write the copy, not the view: refused.</summary>
  [TestCase("parts[0][0] = 9;")]
  [TestCase("parts[0][0]++;")]
  public void ARowWritten_IsRefused(string write) {
    var source = "/** @param {uint8[][]} parts @returns {int32} */ function total(parts) { " + write + " return parts[0].length; }\n"
      + "/** @param {int32} n @returns {int32} */ export function one(n) { const d = new Uint8Array(n + 1); return total([d.subarray(1)]); }";
    Assert.That(JavaScriptFrontend.Import("rows.mjs", source).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Not.Empty);
  }

  /// <summary>
  /// Equivalence: rows a plain Array made by pushes reaches as well are lists, and a typed array or a view another place holds enters
  /// such a row as the list of its elements, a copy the reader cannot tell from it - asymmetric/hawk.js's
  /// <c>Shake([hm, seed, Le32(attempt), fresh], …)</c>; none, one and three rounds.
  /// </summary>
  [TestCase(0, 0)]
  [TestCase(1, 282848)]
  [TestCase(6, 594716)]
  public void TypedArraysAmongListRows(int n, int node) {
    const string source = """
      class Sponge {
        constructor() { this.s = 0; }
        /** @param {uint8[]} data */
        Inject(data) { for (let i = 0; i < data.length; ++i) this.s = (this.s * 31 + data[i]) % 1000003; }
      }
      /** @param {uint8[][]} parts @returns {int32} */
      function Shake(parts) { const sc = new Sponge(); for (let i = 0; i < parts.length; ++i) sc.Inject(parts[i]); return sc.s; }
      /** @param {int32} v @returns {uint8[]} */
      function Digest(v) { const out = new Uint8Array(2); out[0] = v & 255; out[1] = (v >>> 8) & 255; return out; }
      /** @param {int32} v @returns {uint8[]} */
      function Le32(v) { const o = []; for (let i = 0; i < 4; ++i) o.push((v >>> (8 * i)) & 255); return o; }
      /** @param {uint8[]} seed @param {int32} n @returns {int32} */
      function sign(seed, n) {
        const hm = Digest(Shake([seed]));
        let r = 0;
        for (let attempt = 0; attempt < n; attempt += 2) r = (r + Shake([hm, seed, Le32(attempt)]) + Shake([hm, seed.subarray(1)])) % 1000003;
        return r;
      }
      /** @param {int32} n @returns {int32} */
      export function run(n) { const seed = new Uint8Array(4); for (let i = 0; i < 4; ++i) seed[i] = i * 7 + n; return sign(seed, n); }
      """;
    var imported = JavaScriptFrontend.Import("listed.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "run", [n])), Is.EqualTo(node));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("run").Invoke(null, [n])), Is.EqualTo(node), "C#");
  }

  private const string Made = "/** @param {int32} n @returns {uint8[]} */ function made(n) { const d = new Uint8Array(n); for (let i = 0; i < n; ++i) d[i] = i + 1; return d; }\n";

  private static ImportResult Rows(string source) => JavaScriptFrontend.Import("rows.mjs", Made + source);

  /// <summary>
  /// Error paths: where the array a row views is written while the function runs - through another argument, a name of it, a field, a
  /// variable of the module, a function declared beside it or a later argument - or read after the call by a closure, node reads the
  /// new value and the copy would hold the old one, so the call is refused.
  /// </summary>
  [TestCase("function t(p, o) { o[1] = 99; return p[0][0]; }", "return t([d.subarray(1)], d);", TestName = "ARowWrittenElsewhere_IsRefused(argument)")]
  [TestCase("function t(p, o) { o[1] = 99; const r = p[0]; return r[0]; }", "return t([d.subarray(1)], d);", TestName = "ARowWrittenElsewhere_IsRefused(argument, row held)")]
  [TestCase("function t(p, o) { o[1] = 99; return p[0][0]; }", "const e = d; const v = d.subarray(1); return t([v], e);", TestName = "ARowWrittenElsewhere_IsRefused(names)")]
  [TestCase("function t(p, o) { o[0] = 99; return p[0][0]; }", "return t([d.subarray(1)], d.subarray(1));", TestName = "ARowWrittenElsewhere_IsRefused(view)")]
  [TestCase("/** @param {uint8[]} o */ function z(o) { o[1] = 99; }\nfunction t(p, o) { z(o); return p[0][0]; }", "return t([d.subarray(1)], d);", TestName = "ARowWrittenElsewhere_IsRefused(handed on)")]
  [TestCase("/** @param {uint8[]} o @returns {int32} */ function z(o) { o[1] = 99; return 1; }\n/** @param {uint8[][]} p @param {int32} k @returns {int32} */ function t(p, k) { return p[0][0] + k; }", "return t([d.subarray(1)], z(d));", TestName = "ARowWrittenElsewhere_IsRefused(later argument)")]
  [TestCase("const G = new Uint8Array(4);\n/** @param {uint8[][]} p @returns {int32} */ function t(p) { G[1] = 99; return p[0][0]; }", "return t([G.subarray(1)]) + d[0];", TestName = "ARowWrittenElsewhere_IsRefused(module variable)")]
  [TestCase("class K { constructor() { this.b = new Uint8Array(4); }\n/** @param {uint8[][]} p @returns {int32} */ t(p) { this.b[1] = 99; return p[0][0]; }\n/** @returns {int32} */ go() { return this.t([this.b.subarray(1)]); } }", "const k = new K(); return k.go() + d[0];", TestName = "ARowWrittenElsewhere_IsRefused(field)")]
  [TestCase("class K { constructor() { this.b = new Uint8Array(4); }\n/** @param {uint8[][]} p @returns {int32} */ t(p) { this.b[1] = 99; return p[0][0]; }\n/** @returns {int32} */ go() { const h = this.b; return this.t([h.subarray(1)]); } }", "const k = new K(); return k.go() + d[0];", TestName = "ARowWrittenElsewhere_IsRefused(name of a field)")]
  [TestCase("class K { constructor() { this.b = new Uint8Array(4); }\n/** @param {uint8[][]} p @returns {int32} */ t(p) { this.b[1] = 99; return p[0][0]; } }", "const k = new K(); k.b = d; return k.t([d.subarray(1)]);", TestName = "ARowWrittenElsewhere_IsRefused(kept in a field)")]
  [TestCase("class K { constructor() { this.b = new Uint8Array(4); }\n/** @param {uint8[][]} p @returns {int32} */ t(p) { this.b[1] = 99; return p[0][0]; }\n/** @param {boolean} c @returns {int32} */ go(c) { let h = this.b; return this.t([h.subarray(1)]); } }", "const k = new K(); return k.go(true) + d[0];", TestName = "ARowWrittenElsewhere_IsRefused(let of a field)")]
  [TestCase("class K { constructor() { this.b = new Uint8Array(4); }\n/** @param {uint8[][]} p @returns {int32} */ t(p) { this.b[1] = 99; return p[0][0]; }\n/** @param {boolean} c @returns {int32} */ go(c) { let h = new Uint8Array(4); if (c) h = this.b; return this.t([h.subarray(1)]); } }", "const k = new K(); return k.go(true) + d[0];", TestName = "ARowWrittenElsewhere_IsRefused(let assigned a field)")]
  [TestCase("class K { constructor() { this.b = new Uint8Array(4); }\n/** @param {uint8[][]} p @returns {int32} */ t(p) { this.b[1] = 99; return p[0][0]; }\n/** @param {boolean} c @returns {int32} */ go(c) { const h = c ? this.b : new Uint8Array(4); return this.t([h.subarray(1)]); } }", "const k = new K(); return k.go(true) + d[0];", TestName = "ARowWrittenElsewhere_IsRefused(choice of a field)")]
  [TestCase("function t(p, o) { o[1] = 99; return p[0][0]; }", "return t([d.subarray(1)], new Uint8Array(d.buffer));", TestName = "ARowWrittenElsewhere_IsRefused(typed array over the buffer)")]
  [TestCase("function t(p, o) { o[1] = 99; return p[0][0]; }", "const o = new Uint8Array(d.buffer); return t([d.subarray(1)], o);", TestName = "ARowWrittenElsewhere_IsRefused(name of a typed array over the buffer)")]
  [TestCase("function t(p, o) { o[1] = 99; return p[0][0]; }", "let e = new Uint8Array(4); if (n > 2) e = d; return t([d.subarray(1)], e);", TestName = "ARowWrittenElsewhere_IsRefused(let assigned the array)")]
  [TestCase("/** @param {uint8[]} o @returns {uint8[]} */ function id(o) { return o; }\nfunction t(p, o) { o[1] = 99; return p[0][0]; }", "const e = id(d); return t([d.subarray(1)], e);", TestName = "ARowWrittenElsewhere_IsRefused(result of a call)")]
  [TestCase("class K { constructor() { this.b = new Uint8Array(4); this.b[1] = 7; }\n/** @param {uint8[][]} p @returns {int32} */ t(p) { this.b[1] = 99; return p[0][0]; } }", "const k = new K(); let h = d; if (n > 0) h = k.b; return k.t([h.subarray(1)]);", TestName = "ARowWrittenElsewhere_IsRefused(field of the receiver)")]
  [TestCase("class K {\n/** @param {uint8[][]} p @param {uint8[]} o */ constructor(p, o) { o[1] = 99; this.r = p[0][0]; } }", "const k = new K([d.subarray(1)], d); return k.r;", TestName = "ARowWrittenElsewhere_IsRefused(constructor)")]
  [TestCase("/** @param {uint8[][]} p */ function t(p) { return () => p[0][0]; }", "const g = t([d.subarray(1)]); d[1] = 91; return g();", TestName = "ARowWrittenElsewhere_IsRefused(closure)")]
  [TestCase("class K { constructor() { this.b = new Uint8Array(4); }\n/** @param {uint8[]} s */ keep(s) { this.b = s.subarray(0, 3); } }\n/** @param {uint8[][]} p @param {K} k @returns {int32} */ function t(p, k) { k.b[1] = 99; return p[0][0]; }", "const k = new K(); k.keep(d); return t([d.subarray(1)], k);", TestName = "ARowWrittenElsewhere_IsRefused(kept by a method)")]
  [TestCase("/** @param {uint8[][]} p @param {Uint8Array[]} r @returns {int32} */ function t(p, r) { r[0][1] = 99; return p[0][0]; }", "const r = [d, new Uint8Array(4)]; return t([d.subarray(1)], r);", TestName = "ARowWrittenElsewhere_IsRefused(held by a list)")]
  [TestCase("/** @param {uint8[][]} p */ function* t(p) { for (let i = 0; i < 2; ++i) yield p[0][i]; }", "let s = 0; for (const x of t([d.subarray(1)])) { s = s * 10 + x; d[2] = 9; } return s;", TestName = "ARowWrittenElsewhere_IsRefused(generator)")]
  [TestCase("/** @param {uint8[][]} p @param {uint8[]} o @returns {int32} */ function t(p, o) { o[1] = 99; return p[0][0]; }\nconst A = new Uint8Array([1, 2, 3, 4]);\nconst T = t([A.subarray(1)], A);", "return T + d[0];", TestName = "ARowWrittenElsewhere_IsRefused(initializer of the module)")]
  public void ARowWrittenElsewhere_IsRefused(string callee, string body) {
    if (!callee.Contains("@param {uint8[][]}"))
      callee = callee.Replace("function t(p, o)", "/** @param {uint8[][]} p @param {uint8[]} o @returns {int32} */ function t(p, o)");
    var imported = Rows(callee + "\n/** @param {int32} n @returns {int32} */ export function f(n) { const d = made(n); " + body + " }");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Code), Has.Some.EqualTo("PLY1102"));
  }

  /// <summary>Equivalence: a field of an object the caller alone has, as asymmetric/cross.js's <c>seeds = rebuilt.seeds</c>, no function reaches.</summary>
  [Test]
  public void AFieldOfAnObjectTheCallDoesNotName() {
    var imported = Rows("class K { constructor() { this.b = new Uint8Array(4); this.b[1] = 7; } }\n/** @returns {K} */ function rebuild() { return new K(); }\n"
      + "/** @param {uint8[][]} p @returns {int32} */ function t(p) { return p[0][0] * 10 + p[1].length; }\n"
      + "/** @param {int32} n @returns {int32} */ export function f(n) { const d = made(n); let h = d; if (n > 4) { const k = rebuild(); h = k.b; } return t([h.subarray(1), d]); }");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(new[] { 4, 5 }.Select(n => Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", [n]))), Is.EqualTo(new double[] { 24, 75 }));
  }

  /// <summary>Equivalence: an array of its own the function writes beside the rows, and one it only reads, change no row: node's values.</summary>
  [TestCase("o[1] = 99; return p[0][0] + o[1];", "const o = new Uint8Array(4); return t([d.subarray(1)], o);", 101)]
  [TestCase("return p[0][0] * 10 + o[1];", "return t([d.subarray(1)], d);", 22)]
  public void AnotherArrayBesideTheRows(string callee, string body, int node) {
    var imported = Rows("/** @param {uint8[][]} p @param {uint8[]} o @returns {int32} */ function t(p, o) { " + callee + " }\n"
      + "/** @param {int32} n @returns {int32} */ export function f(n) { const d = made(n); " + body + " }");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", [4])), Is.EqualTo(node));
  }

  private const string Holder = "class K { constructor() { this.b = new Uint8Array([4, 5, 6]); this.c = new Uint8Array(3); }\n/** @param {uint8[][]} p @returns {int32} */ t(p) { this.c[1] = 99; return p[0][0] * 10 + p[0].length; }\n"
    + "/** @returns {int32} */ go() { return this.t([this.b.subarray(1)]); } }\n";

  /// <summary>
  /// Equivalence: an array a field or a variable of the module holds, which nothing the call runs writes: the rows are copies under the rule of a view passed alone (#2675), node's values.
  /// </summary>
  [TestCase(Holder, "const k = new K(); return k.go() + d[0];", 53)]
  [TestCase("const G = new Uint8Array([4, 5, 6]);\n/** @param {uint8[][]} p @returns {int32} */ function t(p) { return p[0][0] * 10 + p[0].length; }", "return t([G.subarray(1)]) + d[0];", 53)]
  public void AnArrayNothingTheCallRunsWrites(string declared, string body, int node) {
    var imported = Rows(declared + "\n/** @param {int32} n @returns {int32} */ export function f(n) { const d = made(n); " + body + " }");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", [4])), Is.EqualTo(node));
  }

}
