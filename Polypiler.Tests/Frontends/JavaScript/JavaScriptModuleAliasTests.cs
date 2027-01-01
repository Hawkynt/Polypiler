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

  /// <summary>
  /// Error paths: what runs before the declaration of the alias and reads it throws a ReferenceError in node, though the array is
  /// there already, and is refused by the alias's name - an initializer, one that calls a function, a method or a constructor that
  /// reads it, a static field, a statement, a callback a statement runs, an override the constructor of the base class calls, and a
  /// constructor a class inherits (#3839).
  /// </summary>
  [TestCase("const L = [C[0], 5];\nconst C = B;", "L[0]")]
  [TestCase("function g() { return C[1] + 1; }\nconst X = g();\nconst C = B;", "X")]
  [TestCase("function h() { return C[1] + 1; }\nfunction g() { return h() * 2; }\nconst X = g();\nconst C = B;", "X")]
  [TestCase("class K { constructor() { this.v = C[0]; } }\nconst X = new K();\nconst C = B;", "X.v")]
  [TestCase("class K { static v = C[0]; }\nconst C = B;", "K.v")]
  [TestCase("g();\nfunction g() { C[0] = 9; }\nconst C = B;", "B[0]")]
  [TestCase("C[0] = 9;\nconst C = B;", "B[0]")]
  [TestCase("[1, 2].forEach(i => { B[i] = C[0]; });\nconst C = B;", "B[0]")]
  [TestCase("const D = B;\nD[0] = C[1];\nconst C = D;", "B[0]")]
  [TestCase("class A { constructor() { this.v = this.g(); } g() { return 1; } }\nclass K extends A { g() { return C[1]; } }\nconst X = new K();\nconst C = B;", "X.v")]
  [TestCase("class A { constructor() { this.v = this.g(); } g() { return 1; } }\nclass K extends A { constructor() { super(); } g() { return C[1]; } }\nconst X = new K();\nconst C = B;", "X.v")]
  [TestCase("class A { constructor() { this.v = C[1]; } }\nclass K extends A { }\nfunction g() { return new K(); }\nconst X = g();\nconst C = B;", "X.v")]
  public void AReadBeforeTheAliasIsDeclared_IsRefused(string top, string read)
    => Assert.That(Import($"const B = [1, 2, 3];\n{top}\n/** @returns {{number}} */\nexport function f() {{ return {read} + C[1]; }}\n").Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("'C, read before the module computes it' is not supported yet"));

  /// <summary>
  /// Boundary of the refusal (#3839): an object made right after the declaration of the alias, whose constructor calls an override
  /// that reads it, and one of the base class, which runs no override (node gives the values).
  /// </summary>
  [TestCase("K", 23)]
  [TestCase("A", 13)]
  public void AnObjectMadeAfterTheAliasItsOverrideReads_IsTranslated(string made, double node) {
    var result = Import($$"""
      const B = [1, 2, 3];
      class A { constructor() { /** @type {int32} */ this.v = this.g(); } /** @returns {int32} */ g() { return 1; } }
      class K extends A { /** @returns {int32} */ g() { return C[1]; } }
      const C = B, X = new {{made}}();
      /** @returns {number} */
      export function f() { return X.v * 10 + new K().v + B[0]; }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [])), Is.EqualTo(node));
  }

  /// <summary>
  /// Boundary of the refusal: a call before the declaration of what does not read the alias, a read right after it, and a local of
  /// the same name are no early read (node gives the values).
  /// </summary>
  [TestCase("g();\nfunction g() { B[0] = 9; }\nconst C = B;", 11)]
  [TestCase("const C = B, X = C[0];\nB[0] = g() + 6;\nfunction g() { return X; }", 9)]
  [TestCase("g([4]);\nfunction g(C) { B[0] = C[0]; }\nconst C = B;", 6)]
  public void WhatDoesNotReadTheAliasBeforeItsDeclaration_IsTranslated(string top, double node) {
    var result = Import($"const B = [1, 2, 3];\n{top}\n/** @returns {{number}} */\nexport function f() {{ return B[0] + C[1]; }}\n");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [])), Is.EqualTo(node));
  }
}
