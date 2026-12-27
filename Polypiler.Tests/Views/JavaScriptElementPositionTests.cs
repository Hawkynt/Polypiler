using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Views;

/// <summary>
/// A part of a typed array whose positions read an element of an array or a list (#2829), as <c>asymmetric/faest.js</c> copies
/// <c>vc.com.subarray((comBase + iDelta[i]) * p.comSize, (comBase + iDelta[i] + 1) * p.comSize)</c>. ECMA-262 clamps each position,
/// which reads it more than once; an element read again with nothing stored between reads the same element, and one past the
/// end reads undefined, which the position takes as 0, where the frontend proves the position constant. The expected values are node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JavaScriptElementPositionTests {

  private const string Source = """
    /** @param {int32} k @returns {string} */
    export function gathered(k) {
      const com = new Uint8Array([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]);
      const d = [1, 0, k];
      const out = new Uint8Array(6);
      let pos = 0;
      /** @type {int32} */
      let base = 0;
      for (let i = 0; i < d.length; ++i) {
        out.set(com.subarray((base + d[i]) * 2, (base + d[i] + 1) * 2), pos);
        base += 1;
        pos += 2;
      }
      return out.join(",");
    }
    /** @param {int32} n @returns {int32[]} */
    function listed(n) {
      /** @type {int32[]} */
      const out = new Array(n);
      for (let i = 0; i < n; ++i) out[i] = i - 1;
      return out;
    }
    /** @param {int32} k @returns {string} */
    export function ofList(k) {
      const com = new Uint8Array([1, 2, 3, 4, 5, 6]);
      const d = listed(3);
      return com.subarray(d[0] * k, d[2] * k).join(",") + "|" + com.slice(d[1], d[2] + k).join(",");
    }
    /** @param {int32} k @returns {string} */
    export function past(k) {
      const com = new Uint8Array([1, 2, 3]);
      const d = listed(2);
      return com.subarray(d[k]).join(",");
    }
    /** @param {int32} k @returns {string} */
    export function grown(k) {
      const com = new Uint8Array([1, 2, 3, 4, 5, 6]);
      const d = [];
      d.push(1);
      d.push(k);
      let text = "";
      for (let i = 0; i < 1; ++i) text += com.subarray(d[i] + 1, d[i + 1] * 2).join(",");
      return text;
    }

    """;

  private const string Called = """
    /** @param {int32} k @returns {int32} */
    function pick(k) { return k + 1; }
    /** @param {int32} k @returns {string} */
    export function called(k) { const com = new Uint8Array([1, 2, 3]); return com.subarray(pick(k), pick(k) + 1).join(","); }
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

  private static void AssertResult(string function, int argument, string expected) {
    Assert.That(IrInterpreter.Call(Module, function, [argument]), Is.EqualTo(expected), "interpreted");
    Assert.That(_compiled.Value.Method(function).Invoke(null, [argument]), Is.EqualTo(expected), "C#");
  }

  /// <summary>Happy path and boundaries: the faest loop, with the last element in range, negative, past the length and before the begin.</summary>
  [TestCase(2, "3,4,3,4,9,10")]
  [TestCase(0, "3,4,3,4,5,6")]
  [TestCase(-1, "3,4,3,4,3,4")]
  [TestCase(9, "3,4,3,4,0,0")]
  [TestCase(-9, "3,4,3,4,0,0")]
  public void PositionsReadingAnArrayElement_GiveNodesBytes(int k, string node) => AssertResult("gathered", k, node);

  /// <summary>Equivalence classes: elements of an Array a function fills, in subarray and slice; a negative position counts from the end.</summary>
  [TestCase(1, "|1,2")]
  [TestCase(2, "|1,2,3")]
  [TestCase(4, "3,4|1,2,3,4,5")]
  [TestCase(-3, "|1,2,3,4")]
  [TestCase(0, "|1")]
  public void PositionsReadingAFilledArray_GiveNodesBytes(int k, string node) => AssertResult("ofList", k, node);

  /// <summary>Equivalence class: elements of a list that grows, at a position computed in doubles that the read converts.</summary>
  [TestCase(0, "")]
  [TestCase(2, "3,4")]
  [TestCase(3, "3,4,5,6")]
  [TestCase(-1, "3,4")]
  public void PositionsReadingAGrownList_GiveNodesBytes(int k, string node) => AssertResult("grown", k, node);

  /// <summary>Boundary: an element at a variable position just inside and at the end of the list.</summary>
  [TestCase(0, "3")]
  [TestCase(1, "1,2,3")]
  public void AnElementInRange_IsThePosition(int k, string node) => AssertResult("past", k, node);

  /// <summary>
  /// Error path: past the end JavaScript reads undefined and the position is 0 (node gives "1,2,3"); at a variable position the
  /// imported read traps, as the js-oob-read note says, at the first read and not at a repeated one.
  /// </summary>
  [Test]
  public void AnElementPastTheEnd_TrapsAsTheNoteSays() {
    Assert.That(() => IrInterpreter.Call(Module, "past", [2]), Throws.InstanceOf<IrTrapException>().With.Message.Contains("index out of range"));
    Assert.That(() => _compiled.Value.Method("past").Invoke(null, [2]), Throws.InnerException.InstanceOf<IndexOutOfRangeException>().Or.InnerException.InstanceOf<ArgumentOutOfRangeException>());
  }

  /// <summary>Error path: a position that calls a function is still more than the clamp may read again.</summary>
  [Test]
  public void APositionThatCalls_IsRefused() {
    var result = JavaScriptFrontend.Import("c.mjs", Called);
    Assert.That(result.Module, Is.Null);
    Assert.That(string.Join("; ", result.Diagnostics), Does.Contain("a part of a typed array whose array or positions are more than variables"));
  }
}
