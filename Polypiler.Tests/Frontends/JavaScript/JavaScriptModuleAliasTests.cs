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
/// A const of the module that names a const array of it declared before it is that array (#3810): the
/// <c>const GF256_BYTE_MUL = GF256_MUL</c> of asymmetric/rainbow.js, which a field then holds. Two names of one array: a write
/// through either is seen through the other. Before, a read of the alias was refused by its name. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptModuleAliasTests {

  private const string Source = """
    const A = new Uint8Array(4);
    const B = new Uint8Array(8);
    const C = B;
    const D = C;
    const L = [1, 2, 3];
    const M = L;
    for (let i = 0; i < 8; ++i) B[i] = i * 3;
    class T { /** @param {boolean} p */ constructor(p) { this.t = p ? A : C; } get(i) { return this.t[i]; } }
    /** @param {int32} k @returns {number} result */
    export function f(k) {
      D[0] = 50;
      M.push(k);
      L[0] = 7;
      return new T(false).get(k) + new T(true).get(1) + B[0] * 1000 + M[0] * 100000 + L.length * 10000000 + C.length;
    }
    """;

  private static ImportResult Import(string source) => JavaScriptFrontend.Import("alias.mjs", source);

  private static IrModule Imported() {
    var result = Import(Source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: an alias of a typed array held by a field and read directly, a chain of two
  /// aliases written through, and an alias of a plain Array pushed into, in the interpreter and in C#.
  /// </summary>
  [TestCase(2, 40750014.0)]
  [TestCase(0, 40750058.0)]
  public void AnAliasOfAModuleArray_IsThatArray(int k, double node) {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [k])), Is.EqualTo(node));
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [k])), Is.EqualTo(node));
  }

  /// <summary>
  /// Python and Perl write the module; Rust writes the aliases read and written directly. A global array a field holds is one Rust
  /// refuses whatever its name ('a global array used as a whole'), with or without an alias.
  /// </summary>
  [Test]
  public void EveryTarget_WritesTheModule() {
    var module = Imported();
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
    Assert.That(PerlEmitter.Check(IrBlockValues.Lower(module, IrBlockValueForms.Lambda)), Is.Empty);
    var direct = Import("""
      const B = new Uint8Array(8);
      const C = B;
      const D = C;
      /** @param {int32} k @returns {number} result */
      export function f(k) { for (let i = 0; i < 8; ++i) B[i] = i * 3; D[0] = 50; return C[k] + B[0] * 1000 + C.length; }
      """).Module!;
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(direct, "f", [2])), Is.EqualTo(50014));
    Assert.That(RustEmitter.Check(RustEmitter.Legalize(direct, () => PrecomputedImplementations.Module, RustProfile.Default), RustProfile.Default), Is.Empty);
  }

  /// <summary>
  /// Equivalence class: a let the module assigns again is a variable of its own that starts with the array, as before, and an
  /// assignment to it changes neither array (node gives 5).
  /// </summary>
  [Test]
  public void ALetAssignedAgain_IsAVariableOfItsOwn() {
    var result = Import("""
      const A = new Uint8Array(4);
      const B = new Uint8Array(8);
      let C = B;
      /** @param {int32} k @returns {number} result */
      export function f(k) { C = A; return C.length + B.length / 8 + k - 1; }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [1])), Is.EqualTo(5));
  }
}
