using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Collections;

/// <summary>
/// <c>hash/md.js</c> under <c>mac/hmac.js</c> (#2611): <c>OpCodes.ClearArray</c>, which writes the array it is handed, gets a copy per
/// element type its calls pass - bytes for one class, words for another - rather than one list of words neither class holds; and a
/// parameter that is only tested (<c>!data</c>, <c>data == null</c>) and copied (<c>new Uint8Array(data)</c>, <c>Array.from(data)</c>)
/// only reads, so a list and a typed array passed to it are one list. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptWrittenArrayCopiesTests {

  private const string Cleared = """
    const O = {
      /** @template T @param {T[]} arr */
      ClearArray: function (arr) { for (let i = 0; i < arr.length; ++i) arr[i] = 0; },
      Xor8: function (a, b) { return (a ^ b) & 0xff; }
    };
    class S {
      constructor() { this._init = [0x6a09e667, 0xbb67ae85]; this._h = []; }
      run(x) { this._h = this._init.slice(); this._h[0] = (this._h[0] + x) >>> 0; const r = this._h[0] + this._h[1]; O.ClearArray(this._h); return r + this._h[0]; }
    }
    class M {
      /** @param {uint8[]} key @returns {number} */
      mac(key) { let k = key.slice(); while (k.length < 4) k.push(0); const inner = new Array(4); for (let i = 0; i < 4; i++) inner[i] = O.Xor8(k[i], 0x36); const t = inner[0] + inner[3]; O.ClearArray(k); O.ClearArray(inner); return t + k[0]; }
    }
    /** @param {uint32} x @returns {number} */
    export function f(x) { return new S().run(x) + new M().mac([1, 2]); }
    """;

  private const string Halved = """
    const O = { Halve: function (arr) { for (let i = 0; i < arr.length; ++i) arr[i] = arr[i] / 2; } };
    /** @param {number} x @returns {number} */
    export function f(x) { const b = [1, 3]; b.push(x & 0xff); const w = [70000, x >>> 0]; O.Halve(b); O.Halve(w); return b[0] + b[1] + b[2] + w[0] + w[1]; }
    """;

  private const string Fed = """
    export class H {
      constructor() { this.total = 0; }
      /** @param {uint8[]} data @returns {void} */
      Feed(data) { if (!data || data.length === 0) return; const input = new Uint8Array(data); this.total += input.length + input[0]; }
      /** @param {uint8[]} data @returns {void} */
      Add(data) { if (data == null) return; const input = Array.from(data); this.total += input.length * 10; }
      /** @returns {number} */
      Result() { const padding = new Uint8Array(3); padding[0] = 0x80; this.Feed(padding); this.Add(padding); this.Add(null); return this.total; }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { const h = new H(); const l = []; for (let i = 0; i < n; i++) l.push(i + 255); h.Feed(l); h.Add(l); return h.Result(); }
    """;

  private const string NeverNull = """
    export class H {
      constructor() { this.total = 0; }
      /** @param {uint8[]} data @returns {void} */
      Add(data) { if (data == null) return; this.total += data.length; }
    }
    /** @param {number} n @returns {number} */
    export function f(n) { const h = new H(); const l = []; for (let i = 0; i < n; i++) l.push(i); h.Add(l); return h.total; }
    """;

  private static IrModule Imported(string source, string[]? exports) {
    var imported = JavaScriptFrontend.Import("md.mjs", source, exports);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static double Run(IrModule module, string function, params object[] arguments) {
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    var expected = System.Convert.ToDouble(IrInterpreter.Call(module, function, arguments));
    Assert.That(System.Convert.ToDouble(compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(expected));
    return expected;
  }

  /// <summary>
  /// Happy path and the boundary of the word the field holds (its largest value, one past it wrapping to 0): a copy for the list of bytes, one
  /// for the Array of bytes and one for the list of words, as sha256.js's state and hmac-sha256.js's keys; node's numbers.
  /// </summary>
  [TestCase(0u, 4923168089.0)]
  [TestCase(1u, 4923168090.0)]
  [TestCase(0x95f61998u, 7439101681.0)]
  [TestCase(0x95f61999u, 3144134386.0)]
  public void AWrittenArrayParameter_HasACopyPerElementType(uint x, double node) {
    var module = Imported(Cleared, ["f"]);
    var copies = module.Functions.Where(function => function.Name.StartsWith("ClearArray", StringComparison.Ordinal)).Select(function => function.Parameters[0].Type.ToString()).Order().ToList();
    Assert.That(copies, Is.EqualTo(new[] { "list<u8>", "list<u32>", "u8[]" }.Order()));
    Assert.That(Run(module, "f", x), Is.EqualTo(node));
  }

  /// <summary>
  /// Equivalence class: a function that stores wider numbers than enter its parameter, halves, makes the arrays it is handed hold
  /// those: one copy of doubles, which both callers' arrays become; node's numbers.
  /// </summary>
  [TestCase(0.0, 35002.0)]
  [TestCase(1.0, 35003.0)]
  [TestCase(255.0, 35257.0)]
  public void AParameterWrittenWithWiderNumbers_KeepsOneType(double x, double node) {
    var module = Imported(Halved, ["f"]);
    Assert.That(module.Functions.Where(function => function.Name.StartsWith("Halve", StringComparison.Ordinal)).Select(function => function.Parameters[0].Type.ToString()), Is.EqualTo(new[] { "list<f64>" }));
    Assert.That(Run(module, "f", x), Is.EqualTo(node));
  }

  /// <summary>Equivalence class: an exported function keeps one type per parameter, the list of words both calls pass.</summary>
  [Test]
  public void AnExportedWrittenArrayParameter_KeepsOneType()
    => Assert.That(Imported(Cleared, null).Functions.Count(function => function.Name.StartsWith("ClearArray", StringComparison.Ordinal)), Is.EqualTo(1));

  /// <summary>
  /// Happy path and boundaries (no element, one, three past a byte) and equivalence classes (!data with a typed array made of it,
  /// data == null with Array.from of it): a list and a typed array meet as one list; node's numbers.
  /// </summary>
  [TestCase(0, 161.0)]
  [TestCase(1, 427.0)]
  [TestCase(3, 449.0)]
  public void AParameterTestedAndCopied_TakesAListAndATypedArray(int count, double expected) {
    var module = Imported(Fed, null);
    var given = module.Functions.Single(function => function.Name == "f").Parameters[0].Type.IsInteger ? (object)count : (double)count;
    Assert.That(Run(module, "f", given), Is.EqualTo(expected));
  }

  /// <summary>Error path: a parameter handed on is no read, and a list and a typed array that reach it stay refused.</summary>
  [Test]
  public void AParameterHandedOn_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("md.mjs", Fed.Replace("const input = new Uint8Array(data);", "const input = new Uint8Array(data); keep(data);", StringComparison.Ordinal)
        .Replace("export class H {", "/** @param {uint8[]} a */ function keep(a) { return a; }\n    export class H {", StringComparison.Ordinal))
      .Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Not.Empty);


  /// <summary>
  /// Expected to fail until #2624: a list nothing absent reaches is never null in the IR, so <c>data == null</c> is the constant false,
  /// and the C# backend writes <c>if (false)</c>, which the compiler warns of (CS0162). Turn this round once the branch is dropped.
  /// </summary>
  [Test]
  public void ANeverNullListTestedForNull_WarnsCS0162() {
    var module = Imported(NeverNull, null);
    Assert.That(IrInterpreter.Call(module, "f", [3.0]), Is.EqualTo(3.0));
    Assert.That(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false), Throws.InvalidOperationException.With.Message.Contains("CS0162"));
  }
}
