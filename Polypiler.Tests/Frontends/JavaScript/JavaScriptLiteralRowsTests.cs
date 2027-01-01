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
/// A literal of Arrays another place may hold, given where a function takes rows it only reads (#3827): asymmetric/hawk.js's
/// <c>Shake([pub], n)</c>, whose rows a method takes as lists, as another call hands it a list. Each row is a copy, which
/// nobody writes, so nobody sees it is one; a row that may be null stays null. The method that reads a row is found on its
/// receiver typed in the function that calls it. A function that writes a row stays refused. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptLiteralRowsTests {

  private const string Source = """
    class Sponge {
      constructor() {
        /** @type {uint8[]} */
        this.buffer = new Uint8Array(8);
        this.position = 0;
      }
      /** @param {uint8[]} data @returns {Sponge} */
      Inject(data) {
        for (let i = 0; i < data.length; ++i) {
          this.buffer[this.position] ^= data[i];
          this.position = (this.position + 1) & 7;
        }
        return this;
      }
      /** @returns {int32} */
      Sum() { let s = 0; for (let i = 0; i < 8; i++) s = (s * 3 + this.buffer[i]) | 0; return s; }
    }
    /** @param {uint8[][]} parts @returns {int32} */
    function Shake(parts) {
      const sc = new Sponge();
      SHAKE
      return sc.Sum();
    }
    /** @param {int32} v @returns {uint8[]} */
    function Le(v) { const o = []; o.push(v & 255); o.push((v >>> 8) & 255); return o; }
    /** @param {uint8[]} pub @param {SEED} seed @returns {int32} */
    function encode(pub, seed) { return (Shake([pub]) * 1000 + Shake([seed, Le(7), pub])) | 0; }
    class Holder {
      constructor() {
        /** @type {uint8[]} */
        this.key = new Uint8Array([6, 7]);
      }
      /** @returns {int32} */
      digest() { return Shake([this.key, Le(3)]); }
    }
    /** @returns {int32} */
    export function run() { RUN }
    """;

  private const string Read = "for (let i = 0; i < parts.length; ++i) sc.Inject(parts[i]);";

  private const string Given = "return encode([1, 2, 3], new Uint8Array([4, 5]));";

  private static string Shaped(string shake, string run = Given, string seed = "uint8[]")
    => Source.Replace("SHAKE", shake, StringComparison.Ordinal).Replace("RUN", run, StringComparison.Ordinal).Replace("SEED", seed, StringComparison.Ordinal);

  [TestCase(Read, Given, "uint8[]", 4388148, TestName = "ALiteralOfArraysAnotherPlaceHolds_GivenToAReaderOfRows_IsACopyOfEach")]
  [TestCase("for (let i = 0; i < parts.length; ++i) if (i > 0) sc.Inject(parts[i]);",
    "return (encode([1, 2, 3], new Uint8Array([4, 5])) + encode([9], null)) | 0;", "uint8[]|null", 33291, TestName = "ALiteralOfArraysThatMayBeNull_GivenToAReaderOfRows_KeepsNullAsNull")]
  [TestCase(Read, Given, "uint8[]|null", 4388148, TestName = "ALiteralOfArraysThatMayBeNull_GivenToAReaderOfRows_IsACopyOfEach")]
  [TestCase(Read, "return encode([], new Uint8Array(0));", "uint8[]", 15309, TestName = "ALiteralOfEmptyArrays_GivenToAReaderOfRows_IsACopyOfEach")]
  [TestCase(Read, "return (encode([1, 2, 3], new Uint8Array([4, 5])) + new Holder().digest()) | 0;", "uint8[]", 4407102, TestName = "ALiteralOfAFieldsArray_GivenToAReaderOfRows_IsACopyOfIt")]
  public void ALiteralOfArraysAnotherPlaceHolds_GivenToAReaderOfRows_RunsAsNodeRunsIt(string shake, string run, string seed, int expected) {
    var imported = JavaScriptFrontend.Import("rows.mjs", Shaped(shake, run, seed));
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "run", [])), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("run").Invoke(null, [])), Is.EqualTo(expected));
  }

  [TestCase("for (let i = 0; i < parts.length; ++i) { parts[i][0] = 1; sc.Inject(parts[i]); }", TestName = "ALiteralOfArraysGivenToAWriterOfRows_StaysRefused")]
  [TestCase("for (let i = 0; i < parts.length; ++i) { const row = parts[i]; row[0]++; sc.Inject(row); }", TestName = "ALiteralOfArraysGivenToAStepperOfRows_StaysRefused")]
  [TestCase("for (let i = 0; i < parts.length; ++i) { sc.Inject(parts[i]); parts[i].fill(0); }", TestName = "ALiteralOfArraysGivenToAFillerOfRows_StaysRefused")]
  public void ALiteralOfArraysGivenToAFunctionThatWritesARow_StaysRefused(string shake) {
    var imported = JavaScriptFrontend.Import("rows.mjs", Shaped(shake));
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("another place may hold where a list is expected"));
  }

}
