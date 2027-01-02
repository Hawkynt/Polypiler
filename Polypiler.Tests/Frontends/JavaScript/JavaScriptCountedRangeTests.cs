using System;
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
/// The counter of a loop read in the arithmetic of whole doubles is the range of the values it takes (#3356): Keccak's pi table of
/// Cipher's asymmetric/cross.js, <c>y + 5 * ((2 * x + 3 * y) % 5)</c> of two counters below 5, is a table of the <c>int32</c> JSDoc
/// states, so <c>2 * PI[i]</c> reads an integer. A product that may pass the 32 bits, a fraction, or a table no JSDoc states stays one
/// of doubles. The expected values are node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptCountedRangeTests {

  private const string Source = """
    function piTarget() {
      /** @type {int32[]} */
      const t = new Array(25);
      for (let x = 0; x < 5; ++x)
        for (let y = 0; y < 5; ++y)
          t[x + 5 * y] = y + 5 * ((2 * x + 3 * y) % 5);
      return t;
    }
    const PI = piTarget();
    export function pi(i) { return 2 * PI[i]; }
    function edge() {
      /** @type {int32[]} */
      const t = new Array(3);
      for (let x = 536870909; x < 536870912; ++x) t[x - 536870909] = 2 * x;
      return t;
    }
    export function edged(i) { return edge()[i]; }
    function past() {
      /** @type {int32[]} */
      const t = new Array(3);
      for (let x = 1073741821; x < 1073741824; ++x) t[x - 1073741821] = 2 * x;
      return t;
    }
    export function passed(i) { return past()[i]; }
    function halves() {
      /** @type {int32[]} */
      const t = new Array(4);
      for (let x = 0; x < 4; ++x) t[x] = x / 2;
      return t;
    }
    export function halved(i) { return halves()[i]; }
    function plain() {
      const t = new Array(4);
      for (let x = 0; x < 4; ++x) t[x] = 3 * x;
      return t;
    }
    export function plained(i) { return plain()[i]; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("ranges.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static IrType Table(string function) => _imported.Module!.Functions.Single(candidate => candidate.Name == function).Locals.Single(local => local.Name == "t").Type.Element!;

  private static object[] Typed(string function, int value) => [_imported.Module!.Functions.Single(candidate => candidate.Name == function).Parameters[0].Type.IsInteger ? (object)value : (double)value];

  private static void Same(string function, int argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, Typed(function, argument))), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, Typed(function, argument))), Is.EqualTo(expected));
  }

  /// <summary>Happy path and the boundary just inside: the pi table, and 2 * x of a counter up to 2^29, whose product stays below 2^31.</summary>
  [TestCase("pi", "piTarget", 0, 0.0)]
  [TestCase("pi", "piTarget", 1, 20.0)]
  [TestCase("pi", "piTarget", 7, 22.0)]
  [TestCase("pi", "piTarget", 24, 8.0)]
  [TestCase("edged", "edge", 0, 1073741818.0)]
  [TestCase("edged", "edge", 2, 1073741822.0)]
  public void ATableOfCountedProducts_HoldsInt32(string function, string filled, int argument, double expected) {
    Assert.That(Table(filled), Is.EqualTo(IrType.I32));
    Same(function, argument, expected);
  }

  /// <summary>
  /// The boundary just outside and the other classes: 2 * x of a counter up to 2^30, whose product may reach 2^31; a fraction; a table no
  /// JSDoc states. Each stays a table of doubles.
  /// </summary>
  [TestCase("passed", "past", 0, 2147483642.0)]
  [TestCase("passed", "past", 2, 2147483646.0)]
  [TestCase("halved", "halves", 3, 1.5)]
  [TestCase("plained", "plain", 3, 9.0)]
  public void AnyOtherTable_HoldsDoubles(string function, string filled, int argument, double expected) {
    Assert.That(Table(filled), Is.EqualTo(IrType.F64));
    Same(function, argument, expected);
  }

}
