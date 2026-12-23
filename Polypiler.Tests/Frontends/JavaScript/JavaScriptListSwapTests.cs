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
/// A destructuring of an array literal of lists (#2758): <c>[a, b] = [b, a]</c> of two lists made an array of the IR and read its
/// elements as those of a list, which the verifier refused. A literal on the right now makes no array: each element is evaluated in
/// order into a temporary before any name is assigned, as JavaScript makes the array first. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptListSwapTests {

  private const string Source = """
    export function swapped() { let a = [1, 2]; a.push(3); let b = [4]; b.push(5); [a, b] = [b, a]; return a[0] * 10 + b[0] + a.length * 100; }
    export function arrays() { let a = [1, 2]; let b = [4, 5]; [a, b] = [b, a]; return a[0] * 10 + b[0]; }
    export function declared() { let p = ["a"]; p.push("b"); let q = ["c"]; q.push("d"); let a = [p]; a.push(p); let b = [q]; const [x, y] = [b, a]; [p, q] = [q, p]; return x[0][1] + y.length + p[0]; }
    export function rotated() { let a = [1]; a.push(2); let b = [3]; b.push(4); let c = [5]; c.push(6); [a, b, c] = [b, c, a]; return a[0] * 100 + b[0] * 10 + c[0]; }
    export function itself() { let a = [1]; a.push(2); [a, a] = [a, a]; return a.length; }
    """;

  private static IrModule Imported(string source = Source) {
    var result = JavaScriptFrontend.Import("swap.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes in the interpreter and in C#: two lists swapped, two arrays, a declaration and an
  /// assignment of lists of strings, three lists rotated, a list swapped with itself.
  /// </summary>
  [TestCase("swapped", 241.0)]
  [TestCase("arrays", 41.0)]
  [TestCase("declared", "d2c")]
  [TestCase("rotated", 351.0)]
  [TestCase("itself", 2.0)]
  public void TheInterpreterAndCSharp_ComputeWhatNodeComputes(string function, object expected) {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(IrInterpreter.Call(module, function, []), Is.EqualTo(expected));
    Assert.That(compiled.Method(function).Invoke(null, []), Is.EqualTo(expected));
  }

  /// <summary>Python and Perl write every function; Rust the swap of arrays and the declaration.</summary>
  [Test]
  public void PythonPerlAndRust_WriteTheModule() {
    var module = Imported();
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
    Assert.That(PerlEmitter.Check(module), Is.Empty);
    Assert.That(RustEmitter.Check(Imported(string.Join("\n", Source.Split('\n').Where(line => line.Contains("arrays()") || line.Contains("declared()")))), RustProfile.Default), Is.Empty);
  }

  /// <summary>Error path: Rust, whose moves keep one owner per list, refuses the swap of two lists by name, never by an ill-typed module.</summary>
  [Test]
  public void Rust_RefusesTheSwapOfListsByName()
    => Assert.That(RustEmitter.Check(Imported(Source.Split('\n')[0]), RustProfile.Default).Select(problem => problem.Message),
      Has.Some.Contains("a collection held by two variables"));

  /// <summary>Error path: a literal of lists of two kinds has no type of the IR and stays refused by name.</summary>
  [Test]
  public void ListsOfTwoKinds_AreRefusedByName() {
    var result = JavaScriptFrontend.Import("swap.mjs", "export function f() { const p = [1]; p.push(2); const q = [\"x\"]; q.push(\"y\"); let a = [p]; a.push(p); let b = [q]; b.push(q); const [x, y] = [b, a]; return y.length; }");
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.None.EqualTo("PLY0100"));
  }

  /// <summary>Boundary: a pattern longer than the literal reads the array as before, which a list is refused past its end.</summary>
  [Test]
  public void APatternLongerThanTheLiteral_ReadsTheArray() {
    var result = JavaScriptFrontend.Import("swap.mjs", "export function f() { let a = [1]; a.push(2); let b = [3]; b.push(4); let c = a; [a, b, c] = [b, a]; return a[0]; }");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.None.EqualTo("PLY0100"));
  }

}
