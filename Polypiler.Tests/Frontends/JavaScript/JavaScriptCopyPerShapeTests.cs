using System;
using System.Collections.Generic;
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
/// A function that only reads an Array parameter, called with a stated typed array and with Arrays of other numbers, is copied once
/// per shape of the argument and each copy is named after its shape (#2849): ed25519's <c>sha512Hash</c> hashes its secret key,
/// a <c>uint8[]</c>, and the Arrays <c>concat</c> builds. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptCopyPerShapeTests {

  private const string Source = """
    function weigh(data) { let t = 0; for (let i = 0; i < data.length; i++) t = (t * 31 + data[i]) % 1000003; return t; }
    /** @param {uint8[]} key @param {number[]} msg @returns {number} */
    export function sign(key, msg) { const prefix = [200, 2, 3]; return weigh(key) * 7 + weigh(prefix.concat(msg)); }
    /** @param {number} x @returns {number} */
    export function halves(x) { return weigh([x, 2.5]); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = Imported(Source);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>One copy per shape, each named after the array it takes, none numbered.</summary>
  [Test]
  public void EachShape_HasItsNamedCopy() {
    var weighs = _imported.Module!.Functions.Where(function => function.Name.StartsWith("weigh", StringComparison.Ordinal)).ToDictionary(function => function.Name, function => function.Parameters[0].Type);
    Assert.That(weighs, Is.EquivalentTo(new[] { KeyValuePair.Create("weigh<u8[]>", IrType.Array(IrType.U8)), KeyValuePair.Create("weigh<f64[]>", IrType.Array(IrType.F64)) }));
    Assert.That(_imported.Module!.Functions.Select(function => function.Name), Has.None.Contains("_2"));
  }

  /// <summary>Happy path, boundaries and equivalence classes: empty, one and three bytes up to 255, and doubles of either sign.</summary>
  [TestCase(new byte[0], new double[0], 192265.0)]
  [TestCase(new byte[] { 255 }, new double[] { 4 }, 961989.0)]
  [TestCase(new byte[] { 255, 1, 9 }, new double[] { 4, 5 }, 2481907.0)]
  [TestCase(new byte[] { 0, 0 }, new double[] { 70000, -2 }, 936105.0)]
  public void Sign_HashesBothShapes(byte[] key, double[] message, double expected)
    => Assert.That(Convert.ToDouble(_compiled.Method("sign").Invoke(null, [key, message])), Is.EqualTo(expected));

  [TestCase(0.0, 2.5)]
  [TestCase(1.0, 33.5)]
  [TestCase(-3.25, -98.25)]
  public void Halves_TakesTheDoubleCopy(double x, double expected)
    => Assert.That(Convert.ToDouble(_compiled.Method("halves").Invoke(null, [x])), Is.EqualTo(expected));

  /// <summary>Boundary: callers of one shape only share the function, which keeps its name.</summary>
  [Test]
  public void OneShape_IsNotCopied() {
    var imported = Imported(Source.Replace("weigh(key) * 7", "weigh([key.length, 0.5]) * 7", StringComparison.Ordinal));
    Assert.That(imported.Module!.Functions.Where(function => function.Name.StartsWith("weigh", StringComparison.Ordinal)).Select(function => function.Name), Is.EqualTo(new[] { "weigh" }));
  }

  /// <summary>Equivalence class: plain Arrays of integers and of doubles alone are one shape, the doubles, as before.</summary>
  [Test]
  public void PlainArraysAlone_ShareTheWiderFunction() {
    var imported = Imported(Source.Replace("weigh(key) * 7", "weigh([1, 2]) * 7", StringComparison.Ordinal));
    var weighs = imported.Module!.Functions.Where(function => function.Name.StartsWith("weigh", StringComparison.Ordinal)).ToList();
    Assert.That(weighs.Select(function => (function.Name, function.Parameters[0].Type)), Is.EqualTo(new[] { ("weigh", IrType.Array(IrType.F64)) }));
  }

  /// <summary>An exported function keeps its signature and the calls of its shape; the calls of another shape take a copy (#2849).</summary>
  [Test]
  public void ExportedFunction_KeepsItsSignature() {
    var imported = Imported(Source.Replace("function weigh(data)", "export function weigh(data)", StringComparison.Ordinal));
    var weighs = imported.Module!.Functions.Where(function => function.Name.StartsWith("weigh", StringComparison.Ordinal)).ToDictionary(function => function.Name, function => function.Parameters[0].Type);
    Assert.That(weighs, Is.EquivalentTo(new[] { KeyValuePair.Create("weigh", IrType.Array(IrType.F64)), KeyValuePair.Create("weigh<u8[]>", IrType.Array(IrType.U8)) }));
  }

  /// <summary>Equivalence class: calls of Arrays of integers keep an exported function, and the typed array takes a copy.</summary>
  [Test]
  public void ExportedFunction_IntegerCallsKeepIt() {
    var source = Source.Replace("function weigh(data)", "export function weigh(data)", StringComparison.Ordinal)
      .Replace("weigh(prefix.concat(msg))", "weigh([1, 2])", StringComparison.Ordinal).Replace("weigh([x, 2.5])", "weigh([1, 3])", StringComparison.Ordinal);
    var imported = Imported(source);
    Assert.That(imported.Module!.Functions.Where(function => function.Name.StartsWith("weigh", StringComparison.Ordinal)).Select(function => function.Name), Is.EquivalentTo(new[] { "weigh", "weigh<u8[]>" }));
  }

  private const string Twins = """
    class Sink { /** @param {uint8[]} d @returns {number} */ take(d) { let s = 0; for (let i = 0; i < d.length; i++) s = s * 3 + d[i]; return s; } }
    /** @param {uint8[]} data @returns {number} */
    export function hash(data) { return new Sink().take(data); }
    /** @param {uint8[]} key @param {number[]} msg @returns {number} */
    export function run(key, msg) { return hash(key) + hash([1].concat(msg)) * 1000; }
    """;

  /// <summary>
  /// A copy that comes out with the signature of the function it copies is that function: its calls call the function, and no two
  /// functions of one name and one signature are left (#2849). The expected values are node's.
  /// </summary>
  [TestCase(new byte[0], new double[0], 1000.0)]
  [TestCase(new byte[] { 2, 3 }, new double[] { 0.5 }, 3509.0)]
  [TestCase(new byte[] { 255 }, new double[] { 4, -1 }, 20255.0)]
  public void TwinCopy_IsTheFunction(byte[] key, double[] message, double expected) {
    var imported = Imported(Twins);
    var hashes = imported.Module!.Functions.Where(function => function.Name.StartsWith("hash", StringComparison.Ordinal)).ToList();
    Assert.That(hashes.Select(function => string.Join(",", function.Parameters.Select(parameter => parameter.Type))), Is.Unique);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("run").Invoke(null, [key, message])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Copies of one signature whose bodies make an object of a class of the file are compared with the module's types (#2849): an
  /// Array's and a typed array's, which Array.isArray tells apart, stay two, and node's 1 comes out.
  /// </summary>
  [Test]
  public void CopiesOfOneSignature_WithAClass_StayTwo() {
    var imported = Imported("class Box { /** @returns {number} */ one() { return 1; } }\n"
      + "/** @param {uint8[]} d @returns {number} */ function f(d) { const b = new Box(); return Array.isArray(d) ? b.one() : 0; }\n"
      + "/** @returns {number} */ export function g() { return f([1]) + f(new Uint8Array(1)); }\n");
    Assert.That(IrInterpreter.Call(imported.Module!, "g", []), Is.EqualTo(1));
  }

  private static ImportResult Imported(string source) {
    var imported = JavaScriptFrontend.Import("shape.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported;
  }

}
