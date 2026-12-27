using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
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
/// A module <c>const</c> that <c>new</c> makes of a class of the file (#2752), as the post-quantum files keep their parameter sets:
/// <c>const ML_KEM_512 = new MLKEMParams(…)</c>. It is a variable of the module that the module's initializer makes when it loads, in
/// source order, and functions, methods, arrays and comparisons read it. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptModuleConstantObjectTests {

  private const string Source = """
    class P { constructor(n, m) { this.n = n; this.m = m; } total() { return this.n + this.m; } }
    const A = new P(3, 4);
    const B = new P(10, 20);
    const LIST = [A, B];
    export function read() { return A.n; }
    class Holder { constructor(level) { this.params = level === 1 ? A : B; } size() { return this.params.total(); } }
    export function method(level) { return new Holder(level).size(); }
    export function listed(i) { return LIST[i].m; }
    export function same() { return LIST[0] === A; }
    """;

  private static IrModule Imported(string source = Source) {
    var result = JavaScriptFrontend.Import("constants.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static string[] Errors(string source)
    => [.. JavaScriptFrontend.Import("constants.mjs", source).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message)];

  /// <summary>
  /// Happy path and equivalence classes in the interpreter and in C#: a constant read by a function, by a method of another class
  /// that holds it, as an element of a constant array, and compared with itself.
  /// </summary>
  [TestCase("read", 0.0, 3.0)]
  [TestCase("method", 1.0, 7.0)]
  [TestCase("method", 2.0, 30.0)]
  [TestCase("listed", 0.0, 4.0)]
  [TestCase("listed", 1.0, 20.0)]
  [TestCase("same", 0.0, 1.0)]
  public void TheInterpreterAndCSharp_ComputeWhatNodeComputes(string function, double argument, double expected) {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    object[] arguments = module.Functions.Single(candidate => candidate.Name == function).Parameters.Count == 0 ? [] : [argument];
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, function, arguments)), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(expected));
  }

  /// <summary>Python, Perl and Rust write the module.</summary>
  [Test]
  public void PythonPerlAndRust_WriteTheModule() {
    var module = Imported();
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
    Assert.That(PerlEmitter.Check(IrBlockValues.Lower(module, IrBlockValueForms.Lambda)), Is.Empty);
    Assert.That(RustEmitter.Check(module, RustProfile.Default), Is.Empty);
  }

  /// <summary>Equivalence class: the constant is a variable of the module, null until the module's initializer makes it.</summary>
  [Test]
  public void TheConstant_IsAGlobalTheInitializerMakes()
    => Assert.That(Imported().Globals.Single(global => global.Name == "A").Initializer, Is.InstanceOf<IrNull>());

  /// <summary>
  /// Error paths and boundaries, where JavaScript throws: an assignment to the constant, a read before the module makes it, and an
  /// object of a class the module declares after the constant; each is refused by name.
  /// </summary>
  [TestCase("class P { constructor(n) { this.n = n; } }\nconst A = new P(1);\nexport function f() { A = new P(2); return A.n; }", "an assignment to the constant A")]
  [TestCase("class P { constructor(n) { this.n = n; } }\nconst X = early();\nconst A = new P(3);\nfunction early() { return A.n; }\nexport function f() { return X; }",
    "an initializer that calls early, which reads or writes a variable of the module")]
  [TestCase("const A = new P(3);\nclass P { constructor(n) { this.n = n; } }\nexport function f() { return A.n; }", "new P, a class the module declares after A")]
  public void WhereJavaScriptThrows_TheConstantIsRefusedByName(string source, string refusal)
    => Assert.That(Errors(source), Has.Some.Contains(refusal));

}
