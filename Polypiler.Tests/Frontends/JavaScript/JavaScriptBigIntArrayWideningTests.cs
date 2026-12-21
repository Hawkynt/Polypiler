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
/// A new array of BigInts that hold 64 bits where a field states <c>BigInt[]</c> (#2575), as <c>hash/blake2.js</c> and
/// <c>kdf/argon2.js</c> start their chaining value with <c>IV.slice()</c>: the copy is one of BigInts of any magnitude, each
/// element converted, where it was refused with 'uint64[] where bigint[] is expected'. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptBigIntArrayWideningTests {

  private const string Source = """
    /** @type {BigInt[]} */
    const IV = [BigInt('0x6a09e667f3bcc908'), BigInt('0xbb67ae8584caa73b')];
    /** @type {BigInt[]} */
    const EDGE = [BigInt('0xffffffffffffffff'), BigInt('0x0')];
    /**
     * @param {BigInt[]} h
     * @param {BigInt} t
     * @returns {void}
     */
    function compress(h, t) {
      h[0] = BigInt.asUintN(64, h[0] ^ t);
      h[1] = BigInt.asUintN(64, h[1] + h[0]);
    }
    class Hasher {
      constructor() {
        /** @type {BigInt[]} */
        this.h = IV.slice();
        /** @type {BigInt} */
        this.counter = BigInt(0);
      }
      update(n) { this.counter += BigInt(n); compress(this.h, this.counter); }
      digest() { return this.h.map(x => Number(x & 0xffn)); }
    }
    class Grown {
      constructor() {
        /** @type {BigInt[]} */
        this.h = EDGE.slice();
      }
      /** @param {number} n */
      add(n) { this.h.push(this.h[0] * BigInt(n)); return this.h.length; }
    }
    export function f(n) { const s = new Hasher(); s.update(n); s.update(3); return s.digest()[0] * 1000 + s.digest()[1]; }
    export function g(n) { const s = new Grown(); s.add(n); return Number(s.h[2] % 1000003n) + s.h.length; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("blake.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path and equivalence classes: the array a compression updates in place (an array) and one that grows by a push past
  /// 64 bits (a list); boundaries: the largest 64-bit word times none, one and three.
  /// </summary>
  [TestCase("f", 1.0, 13081.0)]
  [TestCase("f", 1000.0, 11038.0)]
  [TestCase("g", 0.0, 3.0)]
  [TestCase("g", 1.0, 350689.0)]
  [TestCase("g", 3.0, 52058.0)]
  public void SixtyFourBitWords_AreBigIntsOfTheField(string function, double argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>The field holds BigInts of any magnitude, which the copy converts the words into.</summary>
  [Test]
  public void TheField_IsOfBigInts()
    => Assert.That(_imported.Module!.Types.OfType<IrClassType>().Single(type => type.Name == "Hasher").Fields.Single(field => field.Name == "h").Type.Element!.IsBigInt, Is.True);

  /// <summary>
  /// Equivalence class and boundary: a choice of the copy and null is the choice of the widened copy and null; the copy then
  /// takes a BigInt past 64 bits, as node's does (7116134815), and the null is the absent array (-1).
  /// </summary>
  [TestCase(1.0, 7116134815.0)]
  [TestCase(0.0, -1.0)]
  public void ChoiceOfTheCopyAndNull_IsWidened(double argument, double expected) {
    var imported = JavaScriptFrontend.Import("choice.mjs", """
      /** @type {BigInt[]} */
      const IV = [BigInt('0x6a09e667f3bcc908'), BigInt('0x1')];
      class H {
        /** @param {number} n */
        constructor(n) {
          /** @type {BigInt[]|null} */
          this.h = n > 0 ? IV.slice() : null;
        }
      }
      export function f(n) { const s = new H(n); if (s.h === null) return -1; s.h[1] = s.h[0] << 70n; return Number(s.h[1] >> 100n); }
      """);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", [argument])), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("f").Invoke(null, [argument])), Is.EqualTo(expected));
  }

}
