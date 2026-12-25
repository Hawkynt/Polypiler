using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A branch a <c>typeof</c> test of a value of known type never takes says nothing of the types (#2875), as it lowers to nothing
/// (#2373): the number branch of a <c>Feed(data)</c> whose data is a byte array pushes no array onto the buffer. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptTypeofGuardTests {

  private const string Source = """
    class Inst {
      constructor() { this.inputBuffer = []; }
      /** @param {uint8[]} data */
      Feed(data) {
        if (data === null || data === undefined) return;
        if (typeof data === 'string') { for (let i = 0; i < data.length; ++i) this.inputBuffer.push(data.charCodeAt(i) & 0xFF); return; }
        if (typeof data === 'number') { this.inputBuffer.push(data); return; }
        for (let i = 0; i < data.length; ++i) this.inputBuffer.push(data[i]);
      }
      Result() { const b = this.inputBuffer.slice(0, 2); return b[0] + b[1]; }
    }
    export function typed() { const x = new Inst(); x.Feed(new Uint8Array([3, 4])); x.Feed(new Uint8Array([5])); return x.Result(); }
    export function both() { const x = new Inst(); x.Feed([3, 4]); x.Feed(new Uint8Array([5])); return x.Result(); }
    /** @param {number} n */
    export function live(n) { const a = []; if (typeof n === 'number') a.push(n); else a.push([n]); return a.length * 10 + a[0]; }
    /** @param {uint8[]} d */
    function notObject(d) { const a = []; if (typeof d !== 'object') a.push(d); else for (const x of d) a.push(x); return a.reduce((s, x) => s + x, 0); }
    export function viaNot() { return notObject(new Uint8Array([1, 2, 3])); }
    /** @param {string} s */
    function swapped(s) { const a = []; if ('string' == typeof s) a.push(s.length); else a.push([s]); return a[0]; }
    export function viaSwapped() { return swapped("abcd"); }
    /** @param {uint8[]} d */
    function negated(d) { const a = []; if (!(typeof d === 'number')) a.push(d[0]); else a.push([d]); return a[0]; }
    export function viaNegated() { return negated(new Uint8Array([9])); }
    """;

  private static IrModule Imported(string source = Source) {
    var result = JavaScriptFrontend.Import("guard.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>
  /// The dead number branch of a byte-array <c>Feed</c>, fed typed arrays only or an Array and a typed array, both <c>object</c> to
  /// <c>typeof</c>; a live <c>number</c> test beside a dead one; <c>!==</c>, <c>==</c> with the literal first, and <c>!( … )</c>.
  /// </summary>
  [TestCase("typed", 7.0)]
  [TestCase("both", 7.0)]
  [TestCase("viaNot", 6.0)]
  [TestCase("viaSwapped", 4.0)]
  [TestCase("viaNegated", 9.0)]
  public void ABranchTheTypeNeverTakes_SaysNothingOfTheTypes(string function, double expected) {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, function, [])), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(compiled.Method(function).Invoke(null, [])), Is.EqualTo(expected));
  }

  /// <summary>Boundary: a branch the type takes keeps what it does, node's 13.</summary>
  [Test]
  public void ABranchTheTypeTakes_IsKept() {
    var module = Imported();
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "live", [3.0])), Is.EqualTo(13.0));
  }

  /// <summary>Python, Perl and Rust write the module.</summary>
  [Test]
  public void EveryTarget_WritesTheModule() {
    var module = Imported();
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
    Assert.That(PerlEmitter.Check(IrBlockValues.Lower(module, IrBlockValueForms.Lambda)), Is.Empty);
    Assert.That(RustEmitter.Check(RustEmitter.Legalize(module, () => PrecomputedImplementations.Module, RustProfile.Default), RustProfile.Default), Is.Empty);
  }

  /// <summary>Error path: a value that may be a number as well takes the branch, whose push of it still meets the numbers by name.</summary>
  [Test]
  public void ABranchAValueOfEitherKindTakes_StillDecidesTheElements() {
    var result = JavaScriptFrontend.Import("guard.mjs", """
      function feed(d) { const a = []; if (typeof d === 'number') a.push(d); else a.push([d]); return a[0]; }
      export function f() { return feed(1) + feed(2); }
      export function g() { return feed("x"); }
      """);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("hold both"));
  }

  /// <summary>Error path: a number passed where the byte array is stated is refused by name, never pushed.</summary>
  [Test]
  public void ANumberWhereTheByteArrayIsStated_IsRefusedByName() {
    var result = JavaScriptFrontend.Import("guard.mjs", Source + "export function g() { const x = new Inst(); x.Feed(new Uint8Array([3, 4])); x.Feed(5); return x.Result(); }\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("where uint8[] is expected"));
  }
}
