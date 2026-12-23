using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Integer;

/// <summary>
/// The Array of a field that a helper stating <c>@returns {uint8[]}</c> makes, and that whole doubles past a byte are stored into
/// (#2514): the state of a subtract-with-borrow generator. A stated integer is a hint, so the Array holds the doubles JavaScript
/// stores rather than trapping at the first word; whole doubles of the stated range keep it, and a contract still checks them.
/// The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptWideFieldArrayTests {

  private const string Source = """
    /**
     * @param {uint32} length
     * @param {uint8} value
     * @returns {uint8[]}
     */
    function createArray(length, value) {
      const arr = new Array(length);
      for (let i = 0; i < length; ++i) arr[i] = value;
      return arr;
    }
    /**
     * @param {uint32} length
     * @param {uint8} value
     * @returns {uint8[]}
     */
    function cw(length, value) {
      const arr = new Array(length);
      for (let i = 0; i < length; ++i) arr[i] = value;
      return arr;
    }
    /**
     * @param {uint32} length
     * @param {uint8} value
     * @returns {uint8[]}
     */
    function cwhole(length, value) {
      const arr = new Array(length);
      for (let i = 0; i < length; ++i) arr[i] = value;
      return arr;
    }
    /**
     * @param {uint32} length
     * @param {uint8} value
     * @returns {uint8[]}
     */
    function cword(length, value) {
      const arr = new Array(length);
      for (let i = 0; i < length; ++i) arr[i] = value;
      return arr;
    }
    /**
     * @param {uint32} length
     * @param {uint8} value
     * @returns {uint8[]}
     */
    function cbyte(length, value) {
      const arr = new Array(length);
      for (let i = 0; i < length; ++i) arr[i] = value;
      return arr;
    }
    export class Swb {
      constructor(s) {
        /** @type {int32[]} */
        this._state = createArray(4, 0);
        this._carry = 0;
        for (let i = 0; i < 4; ++i) this._state[i] = (s * (i + 1000)) >>> 0;
      }
      next() {
        let temp = this._state[1] - this._state[2] - this._carry;
        if (temp < 0) { temp += 16777216; this._carry = 1; } else { this._carry = 0; }
        temp = temp & 0xFFFFFF;
        this._state[0] = temp;
        return temp;
      }
    }
    export class Setter {
      constructor() { this._w = cw(2, 0); }
      /** @param {int32} v */
      set word(v) { let d = v - this._w[1]; this._w[0] = d; }
      get first() { return this._w[0]; }
    }
    export class OnlyWhole {
      constructor() { this._w = cwhole(2, 0); }
      put(v) { const d = (v | 0) * 3 - this._w[1]; this._w[0] = d; return this._w[0]; }
    }
    export class OnlyWord {
      constructor() { this._w = cword(2, 0); }
      put(v) { this._w[0] = v >>> 0; return this._w[0]; }
    }
    export class InRange {
      constructor() { this._w = cbyte(2, 7); }
      put() { const d = this._w[1] + 0; this._w[0] = d; return this._w[0]; }
    }
    export class Typed {
      constructor() { this._w = new Uint8Array(2); }
      put(v) { const d = (v | 0) * 3 - this._w[1]; this._w[0] = d; return this._w[0]; }
    }
    /** @param {int32} n */
    export function swb(n) { const g = new Swb(n); return g.next() + g._state[3]; }
    /** @param {int32} n */
    export function setter(n) { const s = new Setter(); s.word = n; return s.first; }
    /** @param {int32} n */
    export function onlyWhole(n) { return new OnlyWhole().put(n); }
    /** @param {int32} n */
    export function onlyWord(n) { return new OnlyWord().put(n); }
    /** @param {int32} n */
    export function typed(n) { return new Typed().put(n); }
    export function inRange() { return new InRange().put(); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;
  private static string _text = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("state.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _text = LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content;
    _compiled = GeneratedCSharp.Compile(_text, false);
  }

  /// <summary>Happy path and equivalence classes: words and a whole double stored in the constructor and a method, a difference in a setter, a product alone.</summary>
  [TestCase("swb", 70000, 86917216.0)]
  [TestCase("swb", 1, 16778218.0)]
  [TestCase("swb", -5, 4294962286.0)]
  [TestCase("swb", 300, 17077816.0)]
  [TestCase("setter", 70000, 70000.0)]
  [TestCase("setter", -5, -5.0)]
  [TestCase("onlyWhole", 300, 900.0)]
  [TestCase("onlyWhole", -5, -15.0)]
  [TestCase("onlyWord", -5, 4294967291.0)]
  [TestCase("onlyWord", 70000, 70000.0)]
  public void Stores_KeepWhatJavaScriptStores(string function, int argument, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Equivalence classes: whole doubles past a byte make an Array of doubles, words alone one of words.</summary>
  [TestCase("Swb", "double[] _state")]
  [TestCase("Setter", "double[] _w")]
  [TestCase("OnlyWhole", "double[] _w")]
  [TestCase("OnlyWord", "uint[] _w")]
  public void Field_HoldsWhatIsStored(string type, string field)
    => Assert.That(_text[_text.IndexOf($"class {type} ", System.StringComparison.Ordinal)..], Does.Contain(field));

  /// <summary>Boundary: whole doubles inside the stated range keep the stated bytes.</summary>
  [Test]
  public void WholeDoublesOfTheRange_KeepTheBytes() {
    Assert.That(_text[_text.IndexOf("class InRange ", System.StringComparison.Ordinal)..], Does.Contain("byte[] _w"));
    Assert.That(System.Convert.ToDouble(_compiled.Method("inRange").Invoke(null, [])), Is.EqualTo(7.0));
  }

  /// <summary>Error path: a typed array still wraps what is stored, as JavaScript's does.</summary>
  [TestCase(70000, 80.0)]
  [TestCase(-5, 241.0)]
  [TestCase(300, 132.0)]
  public void TypedArray_Wraps(int argument, double expected) {
    Assert.That(_text[_text.IndexOf("class Typed ", System.StringComparison.Ordinal)..], Does.Contain("byte[] _w"));
    Assert.That(System.Convert.ToDouble(_compiled.Method("typed").Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Boundary: with JSDoc integer types as contracts the stated bytes stay, and a word past them is checked.</summary>
  [Test]
  public void Contract_ChecksTheBytes() {
    var result = JavaScriptFrontend.Import("state.mjs", Source, contracts: true);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    var text = LegalizedCSharp.Emit(result.Module!, CSharpProfile.Default)[0].Content;
    Assert.That(text[text.IndexOf("class OnlyWhole ", System.StringComparison.Ordinal)..], Does.Contain("byte[] _w"));
  }
}
