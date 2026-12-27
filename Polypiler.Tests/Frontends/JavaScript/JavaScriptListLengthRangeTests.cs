using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// <c>a.length = n</c> of an Array that changes its length (#2806), as ECMA-262 §10.4.2.4 sets it: a shorter length removes the
/// elements from <c>n</c> on, an equal one changes nothing, one that is no integer from 0 to 2^32 - 1 throws a RangeError. The
/// expected values are node's (22.23.3), but for a longer length, which leaves holes in JavaScript: a list of numbers takes zeros
/// there (#2738, caveat js-oob-read), and a list of records, which has no such value, throws the RangeError of a store past the end
/// of a list (#2732).
/// </summary>
[TestFixture]
public sealed class JavaScriptListLengthRangeTests {

  private const string Source = """
    /** @param {number} n @returns {string} */
    export function cut(n) {
      /** @type {int32[]} */
      const q = [];
      for (let i = 0; i < 4; i++) q.push(i + 1);
      try {
        q.length = n;
      } catch (e) {
        return "RangeError";
      }
      let s = "";
      for (let i = 0; i < q.length; i++) s += q[i];
      return q.length + ":" + s;
    }
    /** @param {int32} n @returns {string} */
    export function words(n) {
      /** @type {string[]} */
      const w = [];
      w.push("a");
      w.push("b");
      w.length = n;
      return w.length + "|" + w.join("");
    }
    class Queue {
      constructor() {
        /** @type {int32[]} */
        this.items = [5, 6, 7];
      }
    }
    /** @param {int32} k @returns {int32} */
    export function field(k) {
      const o = new Queue();
      o.items.push(8);
      o.items.length = o.items.length - k;
      return o.items.length * 10 + o.items[0];
    }
    /** @param {int32} n @returns {string} */
    export function points(n) {
      const p = [{ x: 1 }];
      p.push({ x: 2 });
      try {
        p.length = n;
      } catch (e) {
        return "RangeError";
      }
      return p.length + ":" + p[p.length - 1].x;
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

  /// <summary>The boundaries of a truncation: to nothing, to one, just inside, at the length.</summary>
  [TestCase(0d, "0:")]
  [TestCase(1d, "1:1")]
  [TestCase(3d, "3:123")]
  [TestCase(4d, "4:1234")]
  public void ATruncation_RemovesTheElementsFromTheLengthOn(double length, string expected) => AssertOutcome("cut", [length], expected);

  /// <summary>Error paths: a negative length, a fraction, a NaN and 2^32 throw the RangeError node throws, which a catch catches.</summary>
  [TestCase(-1d)]
  [TestCase(1.5d)]
  [TestCase(double.NaN)]
  [TestCase(4294967296d)]
  public void AnInvalidLength_ThrowsARangeError(double length) => AssertOutcome("cut", [length], "RangeError");

  /// <summary>Just outside: a longer length of a list of numbers adds a zero where node leaves a hole ("5:1234undefined", caveat js-oob-read).</summary>
  [Test]
  public void ALongerLength_AddsZeros() => AssertOutcome("cut", [5d], "5:12340");

  /// <summary>A longer length of a list of records, which have no value for a hole, throws as a store past the end of a list does.</summary>
  [TestCase(1, "1:1")]
  [TestCase(2, "2:2")]
  [TestCase(3, "RangeError")]
  public void ALongerLengthOfRecords_ThrowsAsAStorePastTheEnd(int length, string expected) => AssertOutcome("points", [length], expected);

  /// <summary>Equivalence classes: a list of strings, and a field set to its own length less a count.</summary>
  [TestCase("words", 0, "0|")]
  [TestCase("words", 1, "1|a")]
  [TestCase("words", 2, "2|ab")]
  [TestCase("field", 0, "45")]
  [TestCase("field", 1, "35")]
  [TestCase("field", 3, "15")]
  public void ListsOfEveryKind_AreTruncated(string function, int argument, string expected) => AssertOutcome(function, [argument], expected);
}
