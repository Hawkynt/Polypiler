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
/// <c>slice</c> of a typed array at positions that are more than variables (#2480): the array and the positions evaluated once
/// into locals, the array first. The expected texts are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptSliceSpillTests {

  private const string Source = """
    const RATE = 4;
    const SIZE = 8;
    const TABLE = new Uint8Array([9, 8, 7, 6, 5, 4]);
    function show(u) { let s = ""; for (let i = 0; i < u.length; i++) s += (i ? "," : "") + u[i]; return s; }
    class Box { constructor() { this.state = new Uint8Array([1, 2, 3, 4, 5, 6, 7, 8]); } tail() { return this.state.slice(SIZE - RATE, SIZE); } }
    export function block(offset) { const ad = new Uint8Array([10, 11, 12, 13, 14, 15, 16, 17, 18]); return show(ad.slice(offset, offset + RATE)); }
    export function field() { return show(new Box().tail()); }
    export function stepped() { const a = new Uint8Array([1, 2, 3, 4, 5]); let i = 1; const p = a.slice(i++, i + 2); return show(p) + "|" + i; }
    export function table() { return show(TABLE.slice(1, 3)) + "|" + show(TABLE.slice(-2)); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("slice.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>Happy path and boundaries: a module constant in the end, from the start, the middle, past the end and before it.</summary>
  [TestCase(0.0, "10,11,12,13")]
  [TestCase(3.0, "13,14,15,16")]
  [TestCase(7.0, "17,18")]
  [TestCase(-3.0, "")]
  public void Block_IsWhatNodeCopies(double offset, string expected) {
    Assert.That(IrInterpreter.Call(_imported.Module!, "block", [offset]), Is.EqualTo(expected));
    Assert.That(_compiled.Method("block").Invoke(null, [offset]), Is.EqualTo(expected));
  }

  /// <summary>Equivalence classes: a field of <c>this</c>, a position with an effect, which runs once, and a table of the module with one and two positions.</summary>
  [TestCase("field", "5,6,7,8")]
  [TestCase("stepped", "2,3,4|2")]
  [TestCase("table", "8,7|5,4")]
  public void Part_IsWhatNodeCopies(string function, string expected) {
    Assert.That(IrInterpreter.Call(_imported.Module!, function, []), Is.EqualTo(expected));
    Assert.That(_compiled.Method(function).Invoke(null, []), Is.EqualTo(expected));
  }

  /// <summary>Error path: a view of such a part is no value a block computes, and stays refused.</summary>
  [Test]
  public void Subarray_IsRefused() {
    var result = JavaScriptFrontend.Import("view.mjs", "export function f() { const a = new Uint8Array(4); let i = 0; return a.subarray(i++, 2).length; }");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("a part of a typed array whose array or positions are more than variables, constants and arithmetic of them"));
  }

}
