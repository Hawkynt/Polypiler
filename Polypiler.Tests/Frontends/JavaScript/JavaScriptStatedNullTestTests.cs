using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A stated parameter its own function compares with <c>null</c> or <c>undefined</c> (#2818), as <c>Feed(data)</c> of
/// <c>hash/tuplehash.js</c> starts with <c>if (data === null || data === undefined) return;</c>: a JSDoc type is a hint, so the
/// parameter admits null, which the IR takes undefined as, and the test is not folded away. A parameter the function does not
/// test keeps its stated type. The expected values are node's (22.23.3); a null argument stands for both null and undefined.
/// </summary>
[TestFixture]
public sealed class JavaScriptStatedNullTestTests {

  private const string Source = """
    class Tuple {
      constructor() { this.n = 0; this.fed = 0; }
      /** @param {uint8[]} data */
      Feed(data) {
        if (data === null || data === undefined) return;
        this.fed++;
        for (let i = 0; i < data.length; i++) this.n += data[i];
      }
    }
    /** @param {uint8[]} a @returns {number} */
    export function strict(a) { const t = new Tuple(); t.Feed(a); return t.fed * 1000 + t.n; }
    /** @param {uint8[]} data @returns {int32} */
    export function loose(data) { if (data == null) return -1; return data.length; }
    /** @param {uint8[]} data @returns {int32} */
    export function defined(data) { if (data !== undefined) return data.length; return -1; }
    /** @param {uint8[]} data @returns {int32} */
    export function reversed(data) { return null === data ? -1 : data.length; }
    /** @param {string} s @returns {string} */
    export function text(s) { return s === null ? "none" : s.toUpperCase(); }
    /** @param {uint8[]} data @returns {int32} */
    export function untested(data) { return data.length; }
    /** @param {int32} k @returns {int32} */
    export function count(k) { return k === undefined ? -1 : k + 1; }
    /** @param {uint8[]} bytes @returns {int32} */
    function copied(bytes) { if (bytes !== null && bytes !== undefined) return bytes.length; return -1; }
    /** @param {int32} k @returns {int32} */
    export function both(k) { return k === 0 ? copied() : k === 1 ? copied(null) : copied([1, 2]); }
    const Ops = {
      /** @param {uint32} length @param {uint8} value @returns {uint8[]} */
      Fill: function(length, value) { value = value !== undefined ? value : 0; const arr = new Array(length); for (let i = 0; i < length; ++i) arr[i] = value; return arr; }
    };
    /** @param {int32} v @returns {int32} */
    export function filled(v) { const a = Ops.Fill(2, v); a.push(3); return a[0] + a[1] + a[2] + a.length * 1000; }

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

  private static object? Bytes(int[]? values) => values?.Select(value => (byte)value).ToArray();

  private static void AssertResult(string function, object? argument, object expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(Module, function, [argument!])), Is.EqualTo(Convert.ToDouble(expected)), "interpreted");
    Assert.That(Convert.ToDouble(_compiled.Value.Method(function).Invoke(null, [argument])), Is.EqualTo(Convert.ToDouble(expected)), "C#");
  }

  /// <summary>Happy path and boundaries: Feed(null) and Feed(undefined) feed nothing, an empty array is an element, bytes are summed.</summary>
  [TestCase(null, 0)]
  [TestCase(new int[0], 1000)]
  [TestCase(new[] { 1, 2, 250 }, 1253)]
  public void AStrictTestOfAMethod_AdmitsNull(int[]? data, int node) => AssertResult("strict", Bytes(data), node);

  /// <summary>Equivalence classes: == null, !== undefined and null === data, each with null, an empty array and bytes.</summary>
  [TestCase("loose", null, -1)]
  [TestCase("loose", new int[0], 0)]
  [TestCase("loose", new[] { 1, 2, 250 }, 3)]
  [TestCase("defined", null, -1)]
  [TestCase("defined", new int[0], 0)]
  [TestCase("defined", new[] { 1, 2, 250 }, 3)]
  [TestCase("reversed", null, -1)]
  [TestCase("reversed", new int[0], 0)]
  [TestCase("reversed", new[] { 1, 2, 250 }, 3)]
  public void EveryComparisonWithAnAbsentValue_AdmitsNull(string function, int[]? data, int node) => AssertResult(function, Bytes(data), node);

  /// <summary>Equivalence class: a stated string compared with null.</summary>
  [TestCase(null, "none")]
  [TestCase("ab", "AB")]
  public void AStatedString_AdmitsNull(string? text, string node) {
    Assert.That(IrInterpreter.Call(Module, "text", [text!]), Is.EqualTo(node), "interpreted");
    Assert.That(_compiled.Value.Method("text").Invoke(null, [text]), Is.EqualTo(node), "C#");
  }

  /// <summary>Equivalence class: a stated number, which holds no null of its own, takes one where its function tests for undefined.</summary>
  [TestCase(null, -1)]
  [TestCase(4, 5)]
  public void AStatedNumber_AdmitsNull(int? k, int node) {
    // The interpreter holds a missing number as a value of its own, which a call from outside cannot pass: C# takes the null.
    Assert.That(Module.Functions.Single(function => function.Name == "count").Parameters[0].Type.IsOptional, Is.True);
    Assert.That(Convert.ToDouble(_compiled.Value.Method("count").Invoke(null, [k])), Is.EqualTo(node), "C#");
  }

  /// <summary>Boundary: calls of the file leave the argument out and pass null, which the strict tests both see as the null it holds, as cshake's copyBytes does.</summary>
  [TestCase(0, -1)]
  [TestCase(1, -1)]
  [TestCase(2, 2)]
  public void ACallerPassingBothAbsentValues_IsTakenAsNull(int k, int node) => AssertResult("both", k, node);

  /// <summary>
  /// Equivalence class: a stated number the function replaces where it is absent, as OpCodes.CreateArray does with
  /// value = value !== undefined ? value : 0, takes no null from the test, so the Array it fills, which grows, holds numbers.
  /// </summary>
  [TestCase(5, 3013)]
  [TestCase(0, 3003)]
  public void AParameterTheFunctionDefaults_KeepsItsType(int v, int node) {
    AssertResult("filled", v, node);
  }

  /// <summary>Error path: a parameter its function does not test is read as it is, and null fails there as in node (a TypeError).</summary>
  [Test]
  public void AnUntestedParameter_FailsOnNull()
    => Assert.That(() => IrInterpreter.Call(Module, "untested", [null!]), Throws.InstanceOf<IrTrapException>());
}
