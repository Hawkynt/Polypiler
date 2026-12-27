using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A branch that the truth of an array and <c>typeof</c> of its <c>length</c> rule out says nothing of the types and is left out
/// (#2912), as one a <c>typeof</c> of the value itself rules out is (#2373, #2875): the last branch of the <c>Feed(data)</c> of
/// asymmetric/rsa.js, elgamal.js, luc.js and rabin-williams.js, which pushes <c>data</c> itself. The types that decide are those the
/// inference gives the parameter - the join of what the callers of the file pass, or for an entry point nobody of the file calls the
/// type it is translated with, which its signature enforces - never the JSDoc read as a guarantee: a caller that passes null keeps
/// the branch. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptFeedGuardTests {

  private const string Feed = """
    export class Rsa {
      constructor() { /** @type {uint8[]} */ this.inputBuffer = []; }
      STATED
      Feed(data) {
        if (typeof data === 'string') {
          /** @type {string} */
          const text = data;
          for (let i = 0; i < text.length; ++i) this.inputBuffer.push(text.charCodeAt(i) % 256);
        } else if (data && typeof data.length === 'number') {
          for (let i = 0; i < data.length; ++i) this.inputBuffer.push(data[i]);
        } else {
          LAST
        }
      }
      /** @returns {number} */
      Result() { let s = 0; for (const b of this.inputBuffer) s = s * 3 + b; this.inputBuffer = []; return s; }
    }
    /** @returns {number} */
    export function run() { const r = new Rsa(); CALLS return r.Result(); }
    """;

  private const string Forms = """
    export class Rsa {
      constructor() { /** @type {uint8[]} */ this.inputBuffer = []; }
      /** @param {uint8[]} data */
      Or(data) { if (!data || typeof data.length !== 'number') this.inputBuffer.push(data); else for (const b of data) this.inputBuffer.push(b); }
      /** @param {uint8[]} data */
      Truth(data) { if (data) { for (const b of data) this.inputBuffer.push(b); } else this.inputBuffer.push(data); }
      /** @param {uint8[]} data */
      Length(data) { if (typeof data.length === 'number') { for (const b of data) this.inputBuffer.push(b); } else this.inputBuffer.push(data); }
      /** @returns {number} */
      Result() { let s = 0; for (const b of this.inputBuffer) s = s * 3 + b; this.inputBuffer = []; return s; }
    }
    /** @returns {number} */
    export function viaOr() { const r = new Rsa(); r.Or([1, 2]); r.Or(new Uint8Array([3])); return r.Result(); }
    /** @returns {number} */
    export function viaTruth() { const r = new Rsa(); r.Truth([1, 2]); return r.Result(); }
    /** @returns {number} */
    export function viaLength() { const r = new Rsa(); r.Length(new Uint8Array([4, 5])); return r.Result(); }
    """;

  private const string Stated = "/** @param {uint8[]} data */";

  private const string PushData = "this.inputBuffer.push(data);";

  private const string Both = "r.Feed([1, 2, 3]); r.Feed(new Uint8Array([4, 5]));";

  private static string Source(string stated = Stated, string last = PushData, string calls = Both)
    => Feed.Replace("STATED", stated).Replace("LAST", last).Replace("CALLS", calls);

  private static ImportResult Import(string source) => JavaScriptFrontend.Import("rsa.mjs", source);

  private static IrModule Imported(string source) {
    var imported = Import(source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static string CSharp(IrModule module) => LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;

  private static void AssertRuns(IrModule module, string function, double node) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, function, [])), Is.EqualTo(node));
    Assert.That(Convert.ToDouble(GeneratedCSharp.Compile(CSharp(module), false).Method(function).Invoke(null, [])), Is.EqualTo(node));
  }

  /// <summary>Happy path: an Array and a typed array fed to the byte-array <c>Feed</c>, whose last branch is left out (node gives 179).</summary>
  [Test]
  public void TheLastBranchOfAByteArrayFeed_IsLeftOut() {
    var module = Imported(Source());
    AssertRuns(module, "run", 179);
    Assert.That(CSharp(module), Does.Not.Contain("Add(data)"));
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
  }

  /// <summary>
  /// Equivalence classes and boundaries: <c>||</c> of the negated tests under <c>!</c> (node gives 18), the truth of the array
  /// alone (5) and <c>typeof</c> of its length alone (17).
  /// </summary>
  [TestCase("viaOr", 18.0)]
  [TestCase("viaTruth", 5.0)]
  [TestCase("viaLength", 17.0)]
  public void TheTruthOrTheLengthAlone_DecidesToo(string function, double node) => AssertRuns(Imported(Forms), function, node);

  /// <summary>
  /// Error path: a caller of the file that passes null makes the truth of the parameter undecided, stated <c>uint8[]</c> or not, so
  /// the last branch stays and is lowered (node gives 309, the 255 pushed for null).
  /// </summary>
  [TestCase(Stated)]
  [TestCase("")]
  public void ACallerThatPassesNull_KeepsTheBranch(string stated) {
    var module = Imported(Source(stated, "this.inputBuffer.push(255);", "r.Feed([1, 2, 3]); r.Feed(null);"));
    AssertRuns(module, "run", 309);
    Assert.That(CSharp(module), Does.Contain("255"));
  }

  /// <summary>
  /// Error paths: a caller of the file that passes a number or a string keeps the branch as well; what it pushes is refused by
  /// name as before, and so is a branch that pushes null into the buffer of numbers.
  /// </summary>
  [TestCase("", PushData, "r.Feed([1, 2, 3]); r.Feed(7);", "'b' holds both int32[] and number")]
  [TestCase("", PushData, "r.Feed([1, 2, 3]); r.Feed('AB');", "'b' holds both int32[] and string")]
  [TestCase("", "this.inputBuffer.push(255);", "r.Feed([1, 2, 3]); r.Feed(7);", "a call of Rsa.Feed, which cannot be imported")]
  [TestCase(Stated, PushData, "r.Feed([1, 2, 3]); r.Feed(null);", "'uint8[] where float64 is expected'")]
  public void ACallerThatPassesAnotherKind_KeepsTheBranch(string stated, string last, string calls, string refusal) {
    var imported = Import(Source(stated, last, calls));
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(refusal), string.Join("; ", imported.Diagnostics));
  }

  private const string Cache = """
    class Box { constructor(v) { /** @type {int32} */ this.v = v; } }
    const CACHE = [new Box(7)];
    /** @param {int32} k */
    export function local(k) { const cached = CACHE[k]; if (cached) return cached.v; const box = new Box(k); CACHE.push(box); return box.v + 100; }
    /** @param {Box} cached @param {int32} k */
    function written(cached, k) { cached = CACHE[k]; if (cached) return cached.v; return k + 200; }
    export function viaWritten() { return written(new Box(1), 0); }
    """;

  /// <summary>
  /// Error path (classic-mceliece.js, <c>GetField</c>): the truth of a local that an element of an Array gives, and of a parameter
  /// the function writes, is not decided by the type: an element JavaScript reads past the end is undefined, which the type of the
  /// elements does not say, so the branch behind the test stays (node gives 7 for an element there).
  /// </summary>
  [TestCase("local", "100")]
  [TestCase("viaWritten", "200")]
  public void TheTruthOfALocalOrOfAWrittenParameter_KeepsTheBranch(string function, string behind) {
    var module = Imported(Cache);
    Assert.That(CSharp(module), Does.Contain(behind));
    var argument = function == "local" ? new object[] { 0 } : [];
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, function, argument)), Is.EqualTo(7));
  }

  /// <summary>
  /// Boundary: null handed from outside to the entry point, which its C# signature does not take, is no input that succeeds - the
  /// branch left out is not run as if it were: the C# throws at the length of the array before it pushes anything.
  /// </summary>
  [Test]
  public void NullFromOutside_ThrowsBeforeItPushes() {
    var compiled = GeneratedCSharp.Compile(CSharp(Imported(Source(calls: "r.Feed([1, 2, 3]);"))), false);
    var type = compiled.Type("Rsa");
    var instance = Activator.CreateInstance(type)!;
    var thrown = Assert.Throws<TargetInvocationException>(() => type.GetMethod("Feed")!.Invoke(instance, [null]));
    Assert.That(thrown!.InnerException, Is.InstanceOf<NullReferenceException>());
    Assert.That(Convert.ToDouble(type.GetMethod("Result")!.Invoke(instance, [])), Is.EqualTo(0));
  }

}
