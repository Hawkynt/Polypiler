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
/// An element written into the Array a field holds joins its elements (#2438), as one written into a variable's Array does:
/// <c>mersenne-twister.js</c> stores 32-bit words into the Array <c>OpCodes.CreateArray</c> makes, which JSDoc states as bytes.
/// A typed array keeps its elements and wraps. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptFieldElementWideningTests {

  private const string Source = """
    /**
     * @param {uint32} length
     * @param {uint8} value
     * @returns {uint8[]}
     */
    function CreateArray(length, value) { const arr = new Array(length); for (let i = 0; i < length; ++i) arr[i] = value; return arr; }
    class State {
      constructor() { /** @type {uint32[]} */ this.words = CreateArray(4, 0); /** @type {uint8[]} */ this.bytes = CreateArray(2, 7); this.typed = new Uint8Array(2); }
      run(v) { this.words[0] = (v * 69069) >>> 0; this.words[1] ^= 0xFFFFFFFF; const other = this; other.words[2] = 300; this.bytes[0] = 9; this.typed[0] = 300; return this.words[0] + this.words[1] + this.words[2] + this.bytes[0] + this.typed[0]; }
    }
    export function run(v) { return new State().run(v); }
    class Registers {
      constructor() { /** @type {uint8[][]} */ this.lfsr = new Array(2); for (let i = 0; i < 2; i++) this.lfsr[i] = CreateArray(3, 0); }
      clock(r, v) { const reg = this.lfsr[r]; reg[0] = (v * 65537) >>> 0; return reg[0] + this.lfsr[r].length; }
    }
    export function clock(v) { return new Registers().clock(1, v); }
    """;

  private static ImportResult _imported = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("widening.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: a 32-bit word stored through <c>this</c>, a compound store that gives a
  /// negative integer, a store through another variable, a byte into an Array of bytes and 300 into a typed array, which wraps.
  /// </summary>
  [TestCase(0.0, 352.0)]
  [TestCase(100000.0, 2611933056.0)]
  public void ElementWrittenIntoAFieldsArray_WidensIt(double argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "run", [argument])), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("run").Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Equivalence class of e0.js: an Array of the helper's Arrays in a field, one of which a local takes and stores a word
  /// into - the local, the field's elements and the helper's result all widen.
  /// </summary>
  [TestCase(0.0, 3.0)]
  [TestCase(70000.0, 292622707.0)]
  public void ElementOfAnArrayOfArraysWritten_WidensWhereItIsRead(double argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "clock", [argument])), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("clock").Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Equivalence classes: the Array the helper makes holds what the fields store, a typed array its own elements.</summary>
  [Test]
  public void HelperResult_TakesTheWiderElements()
    => Assert.That(_imported.Module!.Functions.Single(function => function.Name == "CreateArray").ReturnType.Element, Is.Not.EqualTo(IrType.U8));

}
