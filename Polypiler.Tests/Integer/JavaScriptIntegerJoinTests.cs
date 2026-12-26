using System;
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
/// The join of two integer types that no 32-bit word holds (#3643) is the whole double of their hull, never a NaN, rather
/// than a plain double: a field stated <c>int32</c> that holds the <c>u32</c> of <c>n &gt;&gt;&gt; 3</c> is a double of
/// the integers from -2^31 to 2^32 - 1, the quotient <c>Math.ceil(p.nBytes / 4)</c> of it a bounded whole double, and
/// the counter of a loop up to that quotient counts in 32 bits (#2398), as in classic-mceliece's key generation. The IR
/// type of the field stays a double. The expected values are node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptIntegerJoinTests {

  private const string Source = """
    class Sizes {
      /** @param {int32} n */
      constructor(n) {
        /** @type {int32} */
        this.nBytes = n >>> 3;
        /** @type {int32} */
        this.whole = n >>> 0;
        /** @type {int8} */
        this.small = n >>> 0;
        /** @type {int32} */
        this.third = n / 3;
        /** @type {uint8} */
        this.byte = n & 255;
      }
    }
    /** @param {int32} n @returns {number} */
    export function rows(n) {
      const p = new Sizes(n);
      const words = Math.ceil(p.nBytes / 4);
      let s = 0;
      for (let c = 0; c < words; ++c) s = (s + c) | 0;
      return s;
    }
    /** @param {int32} n @returns {number} */
    export function wide(n) {
      const p = new Sizes(n);
      const limit = Math.ceil(p.nBytes / 1);
      let s = 0;
      for (let c = 0; c < limit; ++c) {
        if (c >= 5) break;
        s = s + c;
      }
      return s;
    }
    /** @param {int32} n @returns {number} */
    export function narrow(n) {
      const p = new Sizes(n);
      const limit = Math.ceil(p.byte / 4);
      let s = 0;
      for (let c = 0; c < limit; ++c) s = s + c;
      return s;
    }
    /** @param {int32} n @returns {number} */
    export function whole(n) { return new Sizes(n).whole; }
    /** @param {int32} n @returns {number} */
    export function small(n) { return new Sizes(n).small; }
    /** @param {int32} n @returns {number} */
    export function third(n) { return Math.ceil(new Sizes(n).third / 4); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;
  private static string _csharp = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("joined.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _csharp = LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content;
    _compiled = GeneratedCSharp.Compile(_csharp, false);
  }

  private static IrType Counter(string function)
    => _imported.Module!.Functions.Single(candidate => candidate.Name == function).Locals.Single(local => local.Name == "c").Type;

  /// <summary>
  /// Happy path and equivalence classes: the counter up to the quotient of the joined field by 4 is an <c>int</c>, as is the
  /// one up to the quotient of a byte (a join inside one word, unchanged).
  /// </summary>
  [TestCase("rows")]
  [TestCase("narrow")]
  public void CounterBelowTheBoundedQuotient_IsInt32(string function)
    => Assert.That(Counter(function), Is.EqualTo(IrType.I32));

  /// <summary>Boundary: the quotient by 1 of the hull reaches 2^32 - 1, which 32 bits do not hold: that counter stays a double.</summary>
  [Test]
  public void CounterBelowTheWholeHull_StaysADouble()
    => Assert.That(Counter("wide"), Is.EqualTo(IrType.F64));

  /// <summary>The fields keep the double the hint widens them to: the join changes what is known of the values, not their type.</summary>
  [TestCase("nBytes")]
  [TestCase("whole")]
  [TestCase("small")]
  [TestCase("third")]
  public void JoinedField_StaysADouble(string field)
    => Assert.That(_csharp, Does.Contain($"public double {field};"));

  /// <summary>Happy path and boundaries of the loop bound: no word, one word, two words, many words.</summary>
  [TestCase("rows", 0, 0.0)]
  [TestCase("rows", 32, 0.0)]
  [TestCase("rows", 64, 1.0)]
  [TestCase("rows", 1000, 496.0)]
  [TestCase("rows", 4096, 8128.0)]
  [TestCase("wide", 1000, 10.0)]
  [TestCase("wide", 16, 1.0)]
  [TestCase("wide", 0, 0.0)]
  [TestCase("narrow", 1023, 2016.0)]
  [TestCase("narrow", 4, 0.0)]
  public void Loop_IsNodes(string function, int n, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [n])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [n])), Is.EqualTo(expected));
  }

  /// <summary>Boundaries of the hull: -1 gives 2^32 - 1, the least <c>int</c> 2^31, both past 32 signed bits, as node keeps them.</summary>
  [TestCase("whole", -1, 4294967295.0)]
  [TestCase("whole", int.MinValue, 2147483648.0)]
  [TestCase("whole", int.MaxValue, 2147483647.0)]
  [TestCase("small", 127, 127.0)]
  [TestCase("small", 128, 128.0)]
  [TestCase("small", -1, 4294967295.0)]
  public void JoinedValue_IsNodes(string function, int n, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [n])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [n])), Is.EqualTo(expected));
  }

  /// <summary>Error path: a quotient that has a fraction joins as the double it is, and its rounding is node's.</summary>
  [TestCase(7, 1.0)]
  [TestCase(13, 2.0)]
  [TestCase(-13, -1.0)]
  public void FractionJoined_IsNodes(int n, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "third", [n])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method("third").Invoke(null, [n])), Is.EqualTo(expected));
  }

}
