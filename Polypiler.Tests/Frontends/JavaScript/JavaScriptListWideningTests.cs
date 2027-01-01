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
/// An Array or a list whose JSDoc states narrower numbers than reach it holds those (#2428): JavaScript stores any Number in
/// an Array, so the stated elements are a hint the values overrule (ADR 0300), and the array is one array wherever it goes -
/// the variable, the field, the parameter or the result it is read from widens with it. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptListWideningTests {

  private const string Source = """
    class Base {
      /** @returns {uint8[]} */
      Result() { /** @type {uint8[]} */ const out = []; out.push(1); out.push(200); return out; }
    }
    class Words extends Base {
      Result() { const out = []; out.push(1.5); out.push(70000); return out; }
    }
    /** @param {Base} b */
    function sum(b) { const r = b.Result(); return r[0] + r[1]; }
    export function overrides(n) { return sum(new Base()) * 1000000 + sum(new Words()) + n; }
    /** @param {uint8[]} out */
    function put(out, v) { out.push(v); }
    export function pushed(n) { /** @type {uint8[]} */ const a = []; a.push(1); put(a, n / 2); return a.length * 1000 + a[1]; }
    /** @param {uint8[]} b */
    function setAt(b, v) { b[0] = v; }
    export function stored(n) { /** @type {uint8[]} */ const a = []; a.push(7); setAt(a, n); return a[0]; }
    /** @param {uint8[]} bytes */
    function copied(bytes) { const d = bytes.slice(); d.push(0.5); return d; }
    export function copy(n) { /** @type {uint8[]} */ const a = []; a.push(7); a.push(8); const d = copied(a); return d[0] + d[2] + a.length + n; }
    /** @param {uint8[]} b */
    function first(b) { return b[0] + b.length; }
    export function wider(n) { const a = []; a.push(n / 4); return first(a); }
    class Holder {
      constructor() { /** @type {uint8[]} */ this.buf = []; this.buf.push(9); }
      /** @returns {number} */
      read(n) { let r = []; r.push(n / 8); const before = r[0]; r = this.buf; r.push(n / 8); return before + this.buf[1] + r.length; }
    }
    export function field(n) { return new Holder().read(n); }
    function made() { /** @type {uint8[]} */ const a = []; a.push(3); return a; }
    export function result(n) { let r = []; r.push(n / 8); r = made(); r.push(0.25); return r[0] + r[1]; }
    /** @param {uint8[]} b */
    function setArray(b, v) { b[1] = v; }
    export function array(n) { /** @type {uint8[]} */ const a = [1, 2]; setArray(a, n / 2); return a[0] + a[1]; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("widening.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: an override returning bytes in a slot with one returning doubles, a
  /// stated byte parameter that is pushed a double and one that is stored one, a fresh copy of a byte list where doubles are
  /// expected, a list of doubles passed where JSDoc states bytes, a field, a function result and an Array that a list of
  /// doubles or a double reaches; 0, 1 and the byte boundary 511/512 halved to 255.5 and 256.
  /// </summary>
  [TestCase("overrides", 0.0, 201070001.5)]
  [TestCase("overrides", 512.0, 201070513.5)]
  [TestCase("pushed", 0.0, 2000.0)]
  [TestCase("pushed", 511.0, 2255.5)]
  [TestCase("pushed", 512.0, 2256.0)]
  [TestCase("stored", 1.0, 1.0)]
  [TestCase("stored", 512.0, 512.0)]
  [TestCase("copy", 0.0, 9.5)]
  [TestCase("copy", 1.0, 10.5)]
  [TestCase("wider", 1.0, 1.25)]
  [TestCase("wider", 512.0, 129.0)]
  [TestCase("field", 1.0, 2.25)]
  [TestCase("field", 512.0, 130.0)]
  [TestCase("result", 0.0, 3.25)]
  [TestCase("array", 1.0, 1.5)]
  [TestCase("array", 511.0, 256.5)]
  public void NarrowerStatedArrays_HoldTheNumbersThatReachThem(string function, double argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Equivalence class: a byte list that only meets bytes stays one.</summary>
  [Test]
  public void ByteListMeetingOnlyBytes_StaysOne() {
    var imported = JavaScriptFrontend.Import("bytes.mjs", "/** @param {uint8[]} b */\nfunction first(b) { return b[0]; }\nexport function f(n) { /** @type {uint8[]} */ const a = []; a.push(200); return first(a) + n; }");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty);
    Assert.That(imported.Module!.Functions.Single(function => function.Name == "first").Parameters[0].Type, Is.EqualTo(IrType.List(IrType.U8)));
  }

  /// <summary>
  /// Equivalence class: a byte list that is held in a list of lists of doubles and changed afterwards is that list of
  /// doubles where it is made, so the change is seen through the list that holds it (#2431); node returns 5.
  /// </summary>
  [Test]
  public void HeldByteListInListOfDoubleLists_IsThatList() {
    var imported = JavaScriptFrontend.Import("held.mjs", """
      /** @returns {uint8[]} */
      function bytes() { /** @type {uint8[]} */ const b = []; b.push(1); return b; }
      export function g(n) { const blocks = []; const w = []; w.push(n / 2); blocks.push(w); const b = bytes(); blocks.push(b); b.push(5); return blocks[1][1]; }
      """);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrInterpreter.Call(imported.Module!, "g", [3.0]), Is.EqualTo(5.0));
  }

}
