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
/// An integer of the other signedness passed where JSDoc states an integer type is checked into it
/// (#2384), as one of a wider type of the same signedness is (#2340); a parameter whose function starts
/// with <c>x &amp;= 31</c> sees only <c>ToInt32</c> of what it is called with, and takes any 32-bit
/// integer wrapped, and a whole double past its range as <c>ToInt32</c> makes it; one the function only adds
/// under <c>&gt;&gt;&gt; 0</c>, as <c>Add32</c> does, too. The expected values are
/// node's on the same source.
/// JSDoc integer types are taken as contracts here (<c>--jsdoc-contracts</c>); by default they are hints (#2450).
/// </summary>
[TestFixture]
public sealed class JavaScriptOtherSignednessTests {

  private const string Source = """
    /** @param {uint32} value @param {int32} positions @returns {uint32} */
    function RotL32(value, positions) { value = value >>> 0; positions &= 31; return ((value << positions) | (value >>> (32 - positions))) >>> 0; }
    /** @param {int32} a @param {int32} b @returns {uint32} */
    function And32(a, b) { return (a & b) >>> 0; }
    /** @param {uint32} count @returns {number} */
    function twice(count) { return count + count; }
    /** @param {uint8} b @returns {number} */
    function byte(b) { return b * 2; }
    export function rot(x, n) { return RotL32(x >>> 0, And32(n | 0, 0xFFFFFFFF)); }
    export function doubled(n) { return twice(n | 0); }
    export function narrowed(n) { return byte(n | 0); }
    export function masked(n) { let v = n >>> 0; v = v + v; return And32(v, 0xFF); }
    /** @param {uint32} a @param {uint32} b @returns {uint32} */
    function Add32(a, b) { return (a + b) >>> 0; }
    export function advanced(n) { return Add32(n | 0, 0x9E3779B9); }
    function sum(a, b) { return (a + b) | 0; }
    export function summed(x) { return sum(x, 0.6); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("sign.mjs", Source, contracts: true);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static object? Run(string function, object[] arguments) => IrInterpreter.Call(_imported.Module!, function, arguments);

  /// <summary>The arguments as the parameters of the function take them: an <c>n | 0</c> one is an int32.</summary>
  private static object[] Typed(string function, params int[] values) {
    var parameters = _imported.Module!.Functions.Single(candidate => candidate.Name == function).Parameters;
    return [.. values.Select((value, index) => parameters[index].Type == IrType.I32 ? value : parameters[index].Type == IrType.U32 ? (object)unchecked((uint)value) : (double)value)];
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: the uint32 And32 states into the int32 count RotL32 states,
  /// whose prologue makes it coerced only (n = -1 is 4294967295, a count of 31); an int32 into a stated uint32 and
  /// uint8 inside their range, on the edge of it.
  /// </summary>
  [TestCase("rot", 0x12345678, 8, 878082066.0)]
  [TestCase("rot", 0x12345678, -1, 152709948.0)]
  [TestCase("rot", 1, 33, 2.0)]
  [TestCase("doubled", 5, null, 10.0)]
  [TestCase("doubled", 0, null, 0.0)]
  [TestCase("narrowed", 255, null, 510.0)]
  [TestCase("masked", -1, null, 254.0)]
  [TestCase("masked", 3, null, 6.0)]
  [TestCase("masked", int.MaxValue, null, 254.0)]
  [TestCase("advanced", -1, null, 2654435768.0)]
  [TestCase("advanced", 5, null, 2654435774.0)]
  [TestCase("advanced", int.MinValue, null, 506952121.0)]
  public void AnIntegerOfTheOtherSignedness_IsCheckedIn(string function, int first, int? second, double expected) {
    var arguments = second is { } given ? Typed(function, first, given) : Typed(function, first);
    Assert.That(Convert.ToDouble(Run(function, arguments)), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(expected));
  }

  /// <summary>Equivalence: a parameter without JSDoc that a sum under <c>| 0</c> reads stays the double it is called with, fraction and all.</summary>
  [TestCase(2.5, 3.0)]
  [TestCase(-0.5, 0.0)]
  public void AnUnstatedParameterOfASum_KeepsItsFraction(double argument, double expected) {
    Assert.That(Convert.ToDouble(Run("summed", [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method("summed").Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Boundaries just outside: -1 into a stated uint32 and 256 into a stated uint8 trap where node keeps the value, the deviation js-stated-integer names.</summary>
  [TestCase("doubled", -1)]
  [TestCase("narrowed", 256)]
  public void AnIntegerOutsideTheStatedType_Traps(string function, int argument) {
    Assert.That(() => Run(function, Typed(function, argument)), Throws.InstanceOf<IrTrapException>().With.Property(nameof(IrTrapException.Trap)).EqualTo(IrTrap.IntegerOverflow));
    Assert.That(_imported.Caveats.Select(caveat => caveat.Id), Does.Contain(JavaScriptFrontend.StatedInteger));
  }

  /// <summary>Error path: a literal no value of the stated type holds stays refused.</summary>
  [Test]
  public void ALiteralPastTheStatedType_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("m.mjs", "/** @param {uint8} b @returns {number} */ function byte(b) { return b * 2; } export function f() { return byte(-1); }", contracts: true).Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("where uint8 is expected"));

}
