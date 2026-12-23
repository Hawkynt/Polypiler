using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// <c>join</c> of Arrays of numbers, truth values and BigInts (#2804), ECMA-262 §23.1.3.18: each element written as ToString
/// writes it, <c>undefined</c> and <c>null</c> as the empty string, the separator between them. The expected values are node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JavaScriptNumberJoinTests {

  private const string Source = """
    /** @param {int32} n @returns {string} */
    export function bits(n) {
      /** @type {int32[]} */
      const s = [];
      for (let i = 0; i < n; i++) s.push(i & 1);
      return s.join('');
    }
    /** @returns {string} */
    export function primes() { return [7, 17, 23].join(', '); }
    /** @returns {string} */
    export function doubles() { return [1.5, -0, 1e21, NaN, -Infinity, 0.1].join(); }
    /** @returns {string} */
    export function flags() { return [true, false].join(" & "); }
    /** @returns {string} */
    export function bigs() { return [12345678901234567890n, -1n, 0n].join("/"); }
    /** @param {Uint8Array} b @returns {string} */
    export function bytes(b) { return b.join("-"); }
    /** @param {boolean} present @returns {string} */
    export function optional(present) {
      /** @type {string|null} */
      const x = present ? "b" : null;
      /** @type {(string|null)[]} */
      const a = [];
      a.push("a");
      a.push(x);
      a.push("c");
      return a.join("-");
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

  /// <summary>The scenario and the boundaries of the length: no element, one, several.</summary>
  [TestCase(0, "")]
  [TestCase(1, "0")]
  [TestCase(4, "0101")]
  public void Bits_JoinedWithNothing(int count, string expected) => AssertOutcome("bits", [count], expected);

  /// <summary>Equivalence classes of the elements and the separator: integers with a separator of several characters, doubles with the default.</summary>
  [TestCase("primes", "7, 17, 23")]
  [TestCase("doubles", "1.5,0,1e+21,NaN,-Infinity,0.1")]
  [TestCase("flags", "true & false")]
  [TestCase("bigs", "12345678901234567890/-1/0")]
  public void Elements_WrittenAsToStringWritesThem(string function, string expected) => AssertOutcome(function, [], expected);

  /// <summary>A typed array is joined as its numbers.</summary>
  [Test]
  public void ATypedArray_JoinsItsNumbers() => AssertOutcome("bytes", [new byte[] { 0, 255, 16 }], "0-255-16 | [0,255,16]");

  /// <summary>An element that may be null is written as the empty string where it is, as itself where it is not.</summary>
  [TestCase(false, "a--c")]
  [TestCase(true, "a-b-c")]
  public void Null_IsWrittenAsNothing(bool present, string expected)
    // The interpreter holds an array of strings as string[], which its null reference does not fit: the C# translation is compared.
    => Assert.That(PrototypeFixture.InvokedOutcome(_compiled.Value.Method("optional"), new PrototypeCall("optional", [present])), Is.EqualTo(expected));

  /// <summary>Error path: a null that an Array of numbers holds as a number would be written as that number; the join is refused.</summary>
  [Test]
  public void ANullTheArrayHoldsAsANumber_IsRefused() {
    var imported = JavaScriptFrontend.Import("m.mjs", "/** @param {number|null} x @returns {string} */\nexport function f(x) {\n  /** @type {(number|null)[]} */\n  const a = [1, x];\n  return a.join('-');\n}");
    Assert.That(imported.Diagnostics, Has.Some.Matches<Polypiler.Core.Diagnostic>(diagnostic => diagnostic.Message.Contains("of which the array holds no absent value")));
  }

  /// <summary>Error path: a separator that is a number is refused, as JavaScript would convert it to text first.</summary>
  [Test]
  public void ANumberAsTheSeparator_IsRefused() {
    var imported = JavaScriptFrontend.Import("m.mjs", "/** @param {int32} i @returns {string} */\nexport function f(i) { return [1, 2].join(i); }");
    Assert.That(imported.Diagnostics, Has.Some.Matches<Polypiler.Core.Diagnostic>(diagnostic => diagnostic.Message.Contains("the separator of join")));
  }
}
