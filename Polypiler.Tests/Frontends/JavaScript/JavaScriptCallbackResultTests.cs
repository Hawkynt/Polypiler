using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// The result of a method that hands its last step to a callback, <c>return finalize(…)</c> of <c>BlockAbsorber.Finish</c> (#2809): the
/// rows its callers' places hold as lists reach the function each value of the callback may be, as they reach a function the
/// file calls directly, so <c>hash/cshake.js</c> absorbs its padded blocks. The expected values are node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JavaScriptCallbackResultTests {

  private const string Source = """
    class Absorber {
      constructor() {
        /** @type {byte[]} */
        this._held = new Array(4).fill(0);
        /** @type {int} */
        this._pending = 0;
      }
      /** @param {uint8[]} data */
      Absorb(data) { for (let i = 0; i < data.length && this._pending < 4; i++) this._held[this._pending++] = data[i]; }
      /**
       * @template T
       * @param {function(byte[], int):T} finalize
       * @returns {T}
       */
      Finish(finalize) { return finalize(this._held.slice(0, this._pending), this._pending); }
    }
    /** @param {byte[]} held @param {int} pending @returns {byte[][]} */
    function Pad(held, pending) {
      /** @type {byte[][]} */
      const blocks = [];
      /** @type {byte[]} */
      let block = new Array(4).fill(0);
      for (let i = 0; i < pending; i++) block[i] = held[i];
      if (pending === 4) { blocks.push(block); block = new Array(4).fill(0); pending = 0; }
      block[pending] = 0x1f;
      blocks.push(block);
      return blocks;
    }
    /** @param {uint8[]} block @returns {int32} */
    function digest(block) { let s = 0; for (let i = 0; i < block.length; i++) s = (s * 7 + block[i]) | 0; return s; }
    /** @param {int32} count @param {int32} how @returns {int32} */
    export function run(count, how) {
      /** @type {uint8[]} */
      const first = [];
      first.push(9);
      let s = digest(first);
      const a = new Absorber();
      /** @type {uint8[]} */
      const data = [];
      for (let i = 0; i < count; i++) data.push(i + 1);
      a.Absorb(data);
      /** @type {uint8[][]} */
      const padded = how === 0 ? a.Finish((held, pending) => Pad(held, pending))
        : how === 1 ? a.Finish(function (held, pending) { return Pad(held, pending); })
        : a.Finish(Pad);
      for (const block of padded) s = (s * 31 + digest(block)) | 0;
      return s * 10 + padded.length;
    }

    """;

  private static readonly Lazy<ImportResult> _imported = new(() => JavaScriptFrontend.Import("m.mjs", Source));

  private static IrModule Module {
    get {
      Assert.That(_imported.Value.Module, Is.Not.Null, string.Join("; ", _imported.Value.Diagnostics));
      Assert.That(IrVerifier.Verify(_imported.Value.Module!), Is.Empty);
      return _imported.Value.Module!;
    }
  }

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(Module, CSharpProfile.Default)[0].Content, false));

  private static void AssertOutcome(string function, object[] arguments, string expected) {
    Assert.That(PrototypeFixture.InterpretedOutcome(Module, new PrototypeCall(function, arguments)), Is.EqualTo(expected), "interpreted");
    Assert.That(PrototypeFixture.InvokedOutcome(_compiled.Value.Method(function), new PrototypeCall(function, arguments)), Is.EqualTo(expected), "C#");
  }

  /// <summary>
  /// The scenario and its boundaries - nothing absorbed, one byte, three, a full block that pads into a second one - for each kind of
  /// callback: an arrow, a function expression and a function of the file.
  /// </summary>
  [TestCase(0, 0, "109121")]
  [TestCase(1, 0, "21411")]
  [TestCase(3, 0, "7721")]
  [TestCase(4, 0, "337282")]
  [TestCase(3, 1, "7721")]
  [TestCase(4, 1, "337282")]
  [TestCase(0, 2, "109121")]
  [TestCase(4, 2, "337282")]
  public void PaddedRows_ReachTheCallback(int count, int how, string expected) => AssertOutcome("run", [count, how], expected);

  /// <summary>Error path: callbacks of one value that return rows and a number meet as both, which is refused by name.</summary>
  [Test]
  public void CallbacksOfRowsAndOfANumber_AreRefused() {
    var imported = JavaScriptFrontend.Import("m.mjs", "/**\n * @template T\n * @param {function(int):T} f\n * @returns {T}\n */\nfunction apply(f) { return f(3); }\n/** @returns {int32} */\nexport function mixed() {\n  /** @type {int32[][]} */\n  const rows = [];\n  rows.push([1]);\n  const r = apply((k) => [[k]]);\n  r.push([2]);\n  const n = apply((k) => k + 1);\n  return r.length + n;\n}");
    Assert.That(imported.Diagnostics, Has.Some.Matches<Diagnostic>(diagnostic => diagnostic.Message.Contains("holds both a list of float64[] and number")));
  }
}
