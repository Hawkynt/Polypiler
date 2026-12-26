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
/// A stated Array nothing in the file decides - a parameter of a function or a method only callers outside reach - passed where JSDoc
/// states other elements (#3540): ml-kem's <c>ntt(poly)</c> of <c>int32[]</c>, which nothing calls, into <c>OpCodes.CopyArray</c>'s
/// <c>uint8[]</c>. The argument's stated elements are the hint, and the parameter takes them as a decided Array does (#2428).
/// The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptStatedArrayUndecidedTests {

  private const string Copy = """
    /** @param {uint8[]} arr @returns {uint8[]} */
    function C(arr) { const r = []; for (let i = 0; i < arr.length; ++i) r[i] = arr[i]; return r; }
    """;

  private static IrModule Imported(string source) {
    var result = JavaScriptFrontend.Import("undecided.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static IrType ParameterOf(IrModule module, string function) => module.Functions.Single(each => each.Name == function).Parameters[0].Type;

  /// <summary>Happy path: a method of an exported class nothing calls passes its stated <c>int32[]</c>; the copy holds the negative element.</summary>
  [Test]
  public void AMethodNothingCalls_PassesItsStatedArray() {
    var module = Imported(Copy + """
      export class K { /** @param {int32[]} p @returns {int32} */ ntt(p) { /** @type {int32[]} */ const q = C(p); return q[0] + q.length; } }
      """);
    Assert.That(ParameterOf(module, "C").Element, Is.EqualTo(IrType.I32));
    Assert.That(() => LegalizedCSharp.Emit(module, CSharpProfile.Default), Throws.Nothing);
  }

  /// <summary>Equivalence classes: an exported function nothing in the file calls, of signed and of unsigned 32-bit elements, compiles in C#.</summary>
  [TestCase("int32", "i32")]
  [TestCase("uint32", "u32")]
  public void AnExportedFunctionNothingCalls_PassesItsStatedArray(string element, string ir) {
    var module = Imported(Copy + $$"""
      /** @param {{{element}}[]} p @returns {number} */
      export function f(p) { const q = C(p); return q[0]; }
      """);
    Assert.That(ParameterOf(module, "C").Element!.ToString(), Is.EqualTo(ir));
    Assert.That(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false), Throws.Nothing);
  }

  /// <summary>Boundary: a stated array of the elements the parameter states changes nothing.</summary>
  [Test]
  public void TheSameElements_KeepTheParameter() {
    var module = Imported(Copy + """
      export class K { /** @param {uint8[]} p @returns {number} */ ntt(p) { const q = C(p); return q[0]; } }
      """);
    Assert.That(ParameterOf(module, "C").Element, Is.EqualTo(IrType.U8));
  }

  /// <summary>Equivalence class: a caller of the file decides the argument, as before.</summary>
  [Test]
  public void ADecidedArgument_IsAsBefore() {
    var module = Imported(Copy + """
      /** @param {int32[]} p @returns {number} */
      function f(p) { const q = C(p); return q[0]; }
      /** @returns {number} */
      export function run() { return f([-1, 2]); }
      """);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "run", [])), Is.EqualTo(-1.0));
  }

  /// <summary>Error path: a typed array where a stated Array of other elements is written stays refused.</summary>
  [Test]
  public void ATypedArray_WhereOtherElementsAreWritten_IsRefused() {
    var result = JavaScriptFrontend.Import("typed.mjs", """
      /** @param {int32[]} a */
      function w(a) { a[0] = -1; }
      export function run() { const t = new Uint8Array(2); w(t); return t[0]; }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Not.Empty);
  }

}
