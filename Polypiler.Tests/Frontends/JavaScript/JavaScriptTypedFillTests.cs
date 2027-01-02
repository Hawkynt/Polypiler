using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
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
/// <c>fill</c> of a typed array converts its value as a store of an element does (#4965, ECMA-262 §23.2.3.9), evaluates it before its
/// positions, and a method of an array that is null throws before its arguments run, whatever it would copy or fill (#4897). The
/// expected values are node's (22.23.3), which the end-to-end test runs on the source itself.
/// </summary>
[TestFixture]
public sealed class JavaScriptTypedFillTests {

  private const string Source = """
    let ran = 0;
    /** @param {int32} v @returns {int32} */
    function late(v) { ran = ran + 1; return v; }
    /** @returns {int32} */
    export function hasRun() { const r = ran; ran = 0; return r; }
    class Box {
      constructor() { /** @type {Uint8Array} */ this.a = null; }
      /** @param {int32} v */
      wipe(v) { this.a.fill(v + 250); }
    }
    /** @param {Uint8Array} a @param {int32} v */
    function into(a, v) { a.fill(v); }
    /** @param {int32} n @returns {float64} */
    export function u8(n) { const a = new Uint8Array(4); a.fill(n + 250); return a[3]; }
    /** @param {int32} n @returns {float64} */
    export function i8(n) { const a = new Int8Array(4); a.fill(n + 125); return a[0]; }
    /** @param {int32} n @returns {float64} */
    export function u16(n) { const a = new Uint16Array(4); a.fill(n + 65533); return a[0]; }
    /** @param {int32} n @returns {float64} */
    export function i16(n) { const a = new Int16Array(4); a.fill(n * 32767); return a[0]; }
    /** @param {int32} n @returns {float64} */
    export function u32(n) { const a = new Uint32Array(4); a.fill(n - 3); return a[0]; }
    /** @param {int32} n @returns {float64} */
    export function i32(n) { const a = new Int32Array(4); a.fill(n + 2147483645); return a[0]; }
    /** @param {int32} n @returns {float64} */
    export function f32(n) { const a = new Float32Array(4); a.fill(n / 3); return a[0]; }
    /** @param {int32} n @returns {float64} */
    export function f64(n) { const a = new Float64Array(4); a.fill(n / 3); return a[0]; }
    /** @param {int32} n @returns {float64} */
    export function u64(n) { const a = new BigUint64Array(2); a.fill(BigInt(n) - 2n); return Number(a[0] & 0xFFFFFFFFn); }
    /** @param {int32} n @returns {float64} */
    export function fraction(n) { const a = new Uint8Array(4); a.fill(n / 2); return a[0]; }
    /** @param {int32} n @returns {float64} */
    export function infinite(n) { const a = new Int32Array(4); a.fill(n / 0); return a[0]; }
    /** @param {int32} n @returns {float64} */
    export function constant(n) { const a = new Uint8Array(4); a.fill(256 + 7); return a[0] + n; }
    /** @param {int32} n @returns {float64} */
    export function negative(n) { const a = new Uint8Array(4); a.fill(-1); return a[0] + n; }
    /** @param {int32} n @returns {float64} */
    export function truth(n) { const a = new Uint8Array(4); a.fill(n > 1); return a[0]; }
    /** @param {int32} n @returns {float64} */
    export function outside(n) { const b = new Uint16Array([300, 511]); const a = new Uint8Array(4); a[1] = 7; a.fill(b[n]); return a[1]; }
    /** @param {int32} n @returns {float64} */
    export function part(n) { const a = new Uint8Array(4); a.fill(n + 250, 1, 3); return a[0] * 1000000 + a[2] * 1000 + a[3]; }
    /** @param {int32} n @returns {float64} */
    export function view(n) { const a = new Uint8Array(4); a.subarray(1).fill(n + 250); return a[0] * 1000 + a[3]; }
    /** @param {int32} n @returns {float64} */
    export function parameter(n) { const a = new Uint8Array(4); into(a, n + 250); return a[0]; }
    /** @param {int32} n @returns {float64} */
    export function value(n) { const a = new Uint8Array(4).fill(n + 250); return a[0]; }
    /** @param {int32} n @returns {float64} */
    export function plain(n) { const a = new Array(4).fill(n + 250); return a[0]; }
    /** @param {int32} n @returns {float64} */
    export function stated(n) { /** @type {uint8[]} */ const a = new Array(4); a.fill(n & 255); return a[0]; }
    /** @param {int32} n @returns {float64} */
    export function valueFirst(n) { const a = new Uint8Array(4); let i = n & 1; a.fill(++i, i); return a[0] * 1000 + a[1] * 100 + a[2] * 10 + a[3]; }
    /** @param {int32} n @returns {float64} */
    export function field(n) { const s = new Box(); if (n > 0) s.a = new Uint8Array(3); s.wipe(n); return n; }
    /** @param {int32} n @returns {float64} */
    export function fillNull(n) { /** @type {Uint8Array} */ let m = null; if (n > 0) m = new Uint8Array(3); m.fill(late(5)); return n; }
    /** @param {int32} n @returns {float64} */
    export function fillNullPart(n) { /** @type {Uint8Array} */ let m = null; if (n > 0) m = new Uint8Array(3); m.fill(late(5), 1); return m[1]; }
    /** @param {int32} n @returns {float64} */
    export function fillNullValue(n) { /** @type {Uint8Array} */ let m = null; if (n > 0) m = new Uint8Array(3); const q = m.fill(late(5)); return q[1]; }
    /** @param {int32} n @returns {float64} */
    export function setNull(n) { /** @type {Uint8Array} */ let m = null; if (n > 0) m = new Uint8Array(3); m.set(new Uint8Array([late(9)]), 1); return m[1]; }
    /** @param {int32} n @returns {float64} */
    export function setNullEmpty(n) { /** @type {Uint8Array} */ let m = null; if (n > 0) m = new Uint8Array(3); m.set(new Uint8Array(0)); return n; }
    /** @param {int32} n @returns {float64} */
    export function setFromNull(n) { /** @type {Uint8Array} */ let m = null; if (n > 0) m = new Uint8Array(3); const a = new Uint8Array(4); a.set(m, late(1)); return n; }
    /** @param {int32} n @returns {float64} */
    export function sliceNull(n) { /** @type {Uint8Array} */ let m = null; if (n > 0) m = new Uint8Array(3); const q = m.slice(); return q.length; }
    /** @param {int32} n @returns {float64} */
    export function sliceNullPart(n) { /** @type {Uint8Array} */ let m = null; if (n > 0) m = new Uint8Array(3); const q = m.slice(late(1)); return q.length; }
    /** @param {int32} n @returns {float64} */
    export function subarrayNull(n) { /** @type {Uint8Array} */ let m = null; if (n > 0) m = new Uint8Array(3); const q = m.subarray(); return q.length; }
    """;

  private static readonly int[] _arguments = [-3, 0, 1, 2, 3, 5, 6, 300];

  private static readonly Lazy<ImportResult> _imported = new(() => JavaScriptFrontend.Import("m.mjs", Source));

  private static IrModule Module {
    get {
      Assert.That(_imported.Value.Module, Is.Not.Null, string.Join("; ", _imported.Value.Diagnostics));
      Assert.That(IrVerifier.Verify(_imported.Value.Module!), Is.Empty);
      return _imported.Value.Module!;
    }
  }

  private static string Emitted => LegalizedCSharp.Emit(Module, CSharpProfile.Default)[0].Content;

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.Compile(Emitted, false));

  private static readonly System.Threading.Lock _running = new();

  /// <summary>
  /// The value of a function at every argument, or that it threw, each with how often <c>late</c> ran, as the script of node prints it. The
  /// count is a variable of the module, which one test at a time reads.
  /// </summary>
  private static string CSharp(string function) {
    lock (_running)
      return string.Join(" ", _arguments.Select(n => {
        string result;
        try {
          result = Convert.ToDouble(_compiled.Value.Method(function).Invoke(null, [n])).ToString("R", CultureInfo.InvariantCulture);
        } catch (TargetInvocationException) {
          result = "throw";
        }

        return result + "/" + _compiled.Value.Method("hasRun").Invoke(null, []);
      }));
  }

  /// <summary>Happy path, boundaries and classes: the values around the ends of every element type, a fraction, no number, a Boolean, a read past the end.</summary>
  [TestCase("u8", "247/0 250/0 251/0 252/0 253/0 255/0 0/0 38/0")]
  [TestCase("i8", "122/0 125/0 126/0 127/0 -128/0 -126/0 -125/0 -87/0")]
  [TestCase("u16", "65530/0 65533/0 65534/0 65535/0 0/0 2/0 3/0 297/0")]
  [TestCase("i16", "-32765/0 0/0 32767/0 -2/0 32765/0 32763/0 -6/0 -300/0")]
  [TestCase("u32", "4294967290/0 4294967293/0 4294967294/0 4294967295/0 0/0 2/0 3/0 297/0")]
  [TestCase("i32", "2147483642/0 2147483645/0 2147483646/0 2147483647/0 -2147483648/0 -2147483646/0 -2147483645/0 -2147483351/0")]
  [TestCase("f32", "-1/0 0/0 0.3333333432674408/0 0.6666666865348816/0 1/0 1.6666666269302368/0 2/0 100/0")]
  [TestCase("f64", "-1/0 0/0 0.3333333333333333/0 0.6666666666666666/0 1/0 1.6666666666666667/0 2/0 100/0")]
  [TestCase("u64", "4294967291/0 4294967294/0 4294967295/0 0/0 1/0 3/0 4/0 298/0")]
  [TestCase("fraction", "255/0 0/0 0/0 1/0 1/0 2/0 3/0 150/0")]
  [TestCase("infinite", "0/0 0/0 0/0 0/0 0/0 0/0 0/0 0/0")]
  [TestCase("constant", "4/0 7/0 8/0 9/0 10/0 12/0 13/0 307/0")]
  [TestCase("negative", "252/0 255/0 256/0 257/0 258/0 260/0 261/0 555/0")]
  [TestCase("truth", "0/0 0/0 0/0 1/0 1/0 1/0 1/0 1/0")]
  [TestCase("outside", "0/0 44/0 255/0 0/0 0/0 0/0 0/0 0/0")]
  [TestCase("part", "247000/0 250000/0 251000/0 252000/0 253000/0 255000/0 0/0 38000/0")]
  [TestCase("view", "247/0 250/0 251/0 252/0 253/0 255/0 0/0 38/0")]
  [TestCase("parameter", "247/0 250/0 251/0 252/0 253/0 255/0 0/0 38/0")]
  [TestCase("value", "247/0 250/0 251/0 252/0 253/0 255/0 0/0 38/0")]
  [TestCase("plain", "247/0 250/0 251/0 252/0 253/0 255/0 256/0 550/0")]
  [TestCase("stated", "253/0 0/0 1/0 2/0 3/0 5/0 6/0 44/0")]
  public void Fill_ConvertsItsValueAsAStoreDoes(string function, string expected) => Assert.That(CSharp(function), Is.EqualTo(expected), Emitted);

  /// <summary>Boundary: the value is evaluated before the positions, which read what it writes.</summary>
  [Test]
  public void Fill_EvaluatesItsValueBeforeItsPositions() => Assert.That(CSharp("valueFirst"), Is.EqualTo("22/0 111/0 22/0 111/0 22/0 22/0 111/0 111/0"), Emitted);

  /// <summary>Error path: a method of an array that is null throws before its arguments run, also where there is nothing to copy or fill.</summary>
  [TestCase("field", "throw/0 throw/0 1/0 2/0 3/0 5/0 6/0 300/0")]
  [TestCase("fillNull", "throw/0 throw/0 1/1 2/1 3/1 5/1 6/1 300/1")]
  [TestCase("fillNullPart", "throw/0 throw/0 5/1 5/1 5/1 5/1 5/1 5/1")]
  [TestCase("fillNullValue", "throw/0 throw/0 5/1 5/1 5/1 5/1 5/1 5/1")]
  [TestCase("setNull", "throw/0 throw/0 9/1 9/1 9/1 9/1 9/1 9/1")]
  [TestCase("setNullEmpty", "throw/0 throw/0 1/0 2/0 3/0 5/0 6/0 300/0")]
  [TestCase("sliceNull", "throw/0 throw/0 3/0 3/0 3/0 3/0 3/0 3/0")]
  [TestCase("sliceNullPart", "throw/0 throw/0 2/1 2/1 2/1 2/1 2/1 2/1")]
  [TestCase("subarrayNull", "throw/0 throw/0 3/0 3/0 3/0 3/0 3/0 3/0")]
  public void AMethodOfANullArray_ThrowsBeforeItsArgumentsRun(string function, string expected) => Assert.That(CSharp(function), Is.EqualTo(expected), Emitted);

  /// <summary>Error path: <c>set</c> from null throws once its arguments have run, as they do in node before it looks at them.</summary>
  [Test]
  public void SetFromANullArray_ThrowsBehindItsArguments() => Assert.That(CSharp("setFromNull"), Is.EqualTo("throw/1 throw/1 1/1 2/1 3/1 5/1 6/1 300/1"), Emitted);

  /// <summary>Every function of the source the tests above call.</summary>
  private static string[] Functions => [.. typeof(JavaScriptTypedFillTests).GetMethods()
    .SelectMany(method => method.GetCustomAttributes<TestCaseAttribute>())
    .Select(test => (string)test.Arguments[0]!), "valueFirst", "setFromNull"];

  /// <summary>Oracle: node computes of the translation to JavaScript what it computes of the source, and C# the same.</summary>
  [Test, Category("EndToEnd")]
  public void TheTranslation_ComputesWhatNodeComputes() {
    var script = $$"""

      for (const f of [{{string.Join(", ", Functions)}}]) console.log([{{string.Join(", ", _arguments)}}].map(n => { let t; try { t = String(f(n)); } catch (e) { t = "throw"; } return t + "/" + hasRun(); }).join(" "));
      """;
    var expected = Node(Source + script);
    Assert.That(expected.Split('\n'), Has.Length.EqualTo(Functions.Length));
    Assert.That(Node(LegalizedJavaScript.Emit(Module, JavaScriptProfile.Default).Single().Content + script), Is.EqualTo(expected));
    Assert.That(string.Join("\n", Functions.Select(CSharp)), Is.EqualTo(expected));
  }

  private static string Node(string script) {
    var file = Path.Combine(TestContext.CurrentContext.WorkDirectory, "typed-fill-" + Guid.NewGuid().ToString("N") + ".mjs");
    File.WriteAllText(file, script);
    try {
      using var process = Process.Start(new ProcessStartInfo("node", [file]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error);
      return output.ReplaceLineEndings("\n").TrimEnd('\n');
    } finally {
      File.Delete(file);
    }
  }
}
