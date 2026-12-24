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
/// BigInts that meet Numbers (#2755): an arithmetic or bitwise operator on a BigInt and a numeric literal throws node's TypeError
/// after both operands are evaluated, never a silent mix; a Number the types only infer stays refused. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptBigIntMeetingTests {

  private const string Source = """
    /** @param {uint64} value */
    function low(value) { return value & 0xFFFFFFFF; }
    export function thrown() { try { return low(5n); } catch (e) { return -1; } }
    let calls = 0;
    function big() { calls++; return 2n; }
    export function ordered() { calls = 0; try { return big() * 3; } catch (e) { return calls; } }
    export function left() { try { return 1 - big(); } catch (e) { return -2; } }
    export function uncaught() { return low(7n); }
    /** @param {uint64} v */
    function split(v) { const lo = v & 0xFFFFFFFF; const hi = Math.floor(v / 0x100000000); return hi * 2 + lo; }
    export function floored() { try { return split(9n); } catch (e) { return -3; } }
    """;

  private static IrModule Imported(string source = Source) {
    var result = JavaScriptFrontend.Import("bigints.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>
  /// Error paths and equivalence classes of a mix: a BigInt on the left and a literal on the right, a literal on the left, a mix read
  /// as a number by Math.floor, and an operator whose operand runs before the throw. Each is caught as node catches its TypeError.
  /// </summary>
  [TestCase("thrown", new object[0], -1.0)]
  [TestCase("ordered", new object[0], 1.0)]
  [TestCase("left", new object[0], -2.0)]
  [TestCase("floored", new object[0], -3.0)]
  public void ABigIntAndANumber_ThrowATypeError(string function, object[] arguments, double expected) {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, function, arguments)), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(expected));
  }

  /// <summary>The TypeError carries node's message.</summary>
  [Test]
  public void TheTypeError_HasNodesMessage()
    => Assert.That(() => IrInterpreter.Call(Imported(), "uncaught", []), Throws.Exception.With.Message.Contains("Cannot mix BigInt and other types, use explicit conversions"));

  /// <summary>Python and Perl write the module, and Rust writes it without the catches, which it refuses around code that may trap.</summary>
  [Test]
  public void EveryTarget_WritesTheModule() {
    var module = Imported();
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
    Assert.That(PerlEmitter.Check(IrBlockValues.Lower(module, IrBlockValueForms.Lambda)), Is.Empty);
    // Without the catches nothing passes split a BigInt, which is then undecided and refused beside a Number literal: it goes as well.
    var plain = Imported(string.Join("\n", Source.Split('\n').Where(line => !line.Contains("catch") && !line.Contains("split(") && !line.Contains("{uint64} v */"))));
    Assert.That(RustEmitter.Check(RustEmitter.Legalize(plain, () => PrecomputedImplementations.Module, RustProfile.Default), RustProfile.Default), Is.Empty);
  }

  /// <summary>Error path: a Number the types infer beside a BigInt stays refused by name: it may be a BigInt after all.</summary>
  [Test]
  public void AnInferredNumberBesideABigInt_StaysRefused() {
    var result = JavaScriptFrontend.Import("bigints.mjs", "/** @param {number} a */ export function f(a) { const b = 2n * a; return 0; }");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("* on bigint and number"));
  }

  /// <summary>Error path: a comparison of a BigInt and a Number, which JavaScript defines, stays refused by name.</summary>
  [Test]
  public void AComparisonOfABigIntAndANumber_StaysRefused() {
    var result = JavaScriptFrontend.Import("bigints.mjs", "/** @param {number} a */ export function f(a) { return 1n < a; }");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("< on bigint and number"));
  }
}
