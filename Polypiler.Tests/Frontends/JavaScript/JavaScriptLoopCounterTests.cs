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
/// The counter of a <c>for</c> loop is a 32-bit integer (#2398) when it starts at one, its test bounds it by
/// one - also a parameter that the calls type later (#3248) - and nothing but the update steps it - by one, or by <c>+=</c> or <c>-=</c> of a positive integer literal (#3196): the
/// test holds before every step, so the step cannot leave the range, and a table filled with the counter is one of integers,
/// not of doubles. The expected values are
/// node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptLoopCounterTests {

  private const string Source = """
    export function sum(n) { let s = 0; for (let i = 0; i < (n | 0); i++) s += i; return s; }
    export function down(n) { let s = 0; for (let i = 10; i >= 0; i--) s = s * 2 + i; return s + n; }
    export function prefix(n) { let s = 0; for (let i = n | 0; i > 0; --i) s += i; return s; }
    export function below(n) { let c = 0; for (let i = 2147483640; i <= 2147483646; i++) c += i - 2147483640; return c + n; }
    export function extreme(n) { let c = 0; for (let i = 2147483645; i <= 2147483647; i++) { c++; if (c > n) break; } return c; }
    export function written(n) { let s = 0; for (let i = 0; i < 10; i++) { s += i; if (s > n) i += 2; } return s; }
    export function closed(n) { let c = 0; for (let i = 0; i < 5; i++) { const f = () => { i = 10; }; if (n > 0) f(); c++; } return c; }
    export function fraction(n) { let c = 0; for (let i = 0; i < 2.5; i++) c++; return c + n; }
    export function against(n) { let c = 0; for (let i = 0; i > (n | 0); i++) c++; return c + n; }
    export function half(n) { let c = 0; for (let i = 0.5; i < 3; i++) c++; return c + n; }
    export function huge(n) { let c = 0; for (let i = 3000000000; i < 3000000002; i++) c++; return c + n; }
    export function twice(n) { let c = 0; for (var i = 0; i < 3; i++) c++; for (var i = 0; i < 2; i++) c++; return c + n; }
    export function bottom(n) { let c = 0; for (let i = -2147483646; i >= -2147483648; i--) { c++; if (c > n) break; } return c; }
    export function pair(n) { let c = 0; for (let i = 0, j = 5; i < 3; i++) c += j; return c + n; }
    export function destructured(n) { let c = 0; for (let i = 0; i < 5; i++) { c++; if (n > 0) [i] = [9]; } return c; }
    export function other(n) { let j = 0; for (let i = 0; j < 3; i++) j++; return j + n; }
    export function table(n) { const t = []; for (let i = 0; i < 4; i++) t.push(i); return t[n & 3] * 3; }
    export function fives(n) { let s = 0; for (let i = 0; i < 25; i += 5) s += i; return s + n; }
    export function downBy(n) { let s = 0; for (let i = 20; i >= 0; i -= 3) s += i; return s + n; }
    export function edgeBy(n) { let c = 0; for (let i = 2147483640; i <= 2147483645; i += 2) c += i - 2147483640; return c + n; }
    export function pastBy(n) { let c = 0; for (let i = 2147483640; i <= 2147483646; i += 2) c += i - 2147483640; return c + n; }
    export function halfBy(n) { let c = 0; for (let i = 0; i < 3; i += 0.5) c++; return c + n; }
    export function byN(n) { let c = 0; for (let i = 0; i < 10; i += (n | 0) + 1) c++; return c; }
    export function lanes(n) { const t = new Array(50).fill(0); for (let x = 0; x < 5; ++x) for (let y = 0; y < 25; y += 5) { const i = 2 * (x + y); t[i] = x + y; t[i + 1] = x; } return t[n] + t[n + 1]; }
    export function wrapped(n) { const t = new Array(50).fill(0); for (let y = 0; y < 25; y += 5) { const i = 2 * ((y + 5) % 25); t[i] = y; } return t[n]; }
    export function belowBy(n) { let c = 0; for (let i = 2147483640; i < 2147483646; i += 2) c += i - 2147483640; return c + n; }
    export function pastBelowBy(n) { let c = 0; for (let i = 2147483640; i < 2147483647; i += 2) c += i - 2147483640; return c + n; }
    export function aboveBy(n) { let c = 0; for (let i = -2147483640; i > -2147483647; i -= 2) c++; return c + n; }
    export function pastAboveBy(n) { let c = 0; for (let i = -2147483640; i > -2147483648; i -= 2) c++; return c + n; }
    export function negativeBy(n) { let c = 0; for (let i = 0; i < 9; i += -3) { c++; if (c > n) break; } return c; }
    export function againstBy(n) { let c = 0; for (let i = 10; i > 0; i += 3) { c++; if (c > n) break; } return c; }
    export function bigBy(n) { let c = 0; for (let i = 0n; i < 10n; i += 3n) c++; return c + n; }
    function countTo(m) { let s = 0; for (let i = 0; i < m; i++) s += i; return s; }
    export function late(n) { return countTo(n & 255); }
    function spanOf(a, b) { let c = 0; for (let i = 0; i < a - b; i++) c++; return c; }
    export function span(n) { return spanOf((n & 15) + 3, 3); }
    function upTo(a) { let c = 0; for (let i = 0; i <= a + 1; i++) c++; return c; }
    export function inclusive(n) { return upTo(n & 7); }
    function edgeTo(a) { let c = 0; for (let i = 2147483640; i <= a; i++) c++; return c; }
    export function edge(n) { return n > 0 ? edgeTo(2147483645) : edgeTo(2147483646); }
    function pastTo(a) { let c = 0; for (let i = 2147483640; i <= a; i++) { c++; if (c > 20) break; } return c; }
    export function past(n) { return n > 0 ? pastTo(2147483646) : pastTo(2147483647); }
    export function open(m) { let c = 0; for (let i = 0; i < m; i++) c++; return c; }
    function fracTo(a) { let c = 0; for (let i = 0; i < a; i++) c++; return c; }
    export function frac(n) { return fracTo(n + 0.5); }
    function wideOf(a, b) { let c = 0; for (let i = 2147483640; i < a - b; i++) c++; return c; }
    export function wide(n) { return wideOf(n | 0, -10); }
    function aboveOf(a) { let c = 0; for (let i = 2147483640; i <= a + 1; i++) c++; return c; }
    export function above(n) { return aboveOf(n | 0); }
    function never(a) { let c = 0; for (let i = 0; i < a; i++) c++; return c; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("counters.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static IrFunction Function(string name) => _imported.Module!.Functions.Single(function => function.Name == name);

  /// <summary>The argument as the parameter takes it.</summary>
  private static object[] Typed(string function, int value) => [Function(function).Parameters[0].Type == IrType.I32 ? (object)value : (double)value];

  /// <summary>
  /// Happy path, boundaries and equivalence classes: a counter up to an int32 bound, none and several
  /// passes; one down to zero inclusive; a prefix step down from a parameter; an inclusive bound one below
  /// the largest int32. Each counter is an int32, and the C# translation computes what node does.
  /// </summary>
  [TestCase("sum", 0, 0.0)]
  [TestCase("sum", 5, 10.0)]
  [TestCase("down", 1, 18435.0)]
  [TestCase("prefix", 0, 0.0)]
  [TestCase("prefix", 4, 10.0)]
  [TestCase("below", 0, 21.0)]
  [TestCase("fives", 0, 50.0)]
  [TestCase("fives", 3, 53.0)]
  [TestCase("downBy", 0, 77.0)]
  [TestCase("edgeBy", 0, 6.0)]
  [TestCase("belowBy", 0, 6.0)]
  [TestCase("aboveBy", 0, 4.0)]
  public void TheCounterOfABoundedLoop_IsAnInt32(string function, int argument, double expected) {
    Assert.That(Function(function).Locals.Single(local => local.Name == "i").Type, Is.EqualTo(IrType.I32));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, Typed(function, argument))), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, Typed(function, argument))), Is.EqualTo(expected));
  }

  /// <summary>
  /// The boundary just outside and the other classes stay doubles: an inclusive bound at the largest int32,
  /// or at the smallest one counting down, whose last step leaves the range; a counter the body writes - by
  /// an assignment, a destructuring, a closure in it or a second declaration of the var; a start
  /// or a bound that is a fraction or outside 32 bits; a test against the direction of the step, of another
  /// variable, or a loop that declares two.
  /// </summary>
  [TestCase("extreme", 1, 2.0)]
  [TestCase("extreme", 5, 3.0)]
  [TestCase("written", 3, 21.0)]
  [TestCase("written", 100, 45.0)]
  [TestCase("closed", 0, 5.0)]
  [TestCase("closed", 1, 1.0)]
  [TestCase("fraction", 0, 3.0)]
  [TestCase("against", 2, 2.0)]
  [TestCase("half", 0, 3.0)]
  [TestCase("huge", 0, 2.0)]
  [TestCase("twice", 0, 5.0)]
  [TestCase("bottom", 1, 2.0)]
  [TestCase("bottom", 5, 3.0)]
  [TestCase("pair", 0, 15.0)]
  [TestCase("destructured", 0, 5.0)]
  [TestCase("destructured", 1, 1.0)]
  [TestCase("other", 0, 3.0)]
  [TestCase("pastBy", 0, 12.0)]
  [TestCase("halfBy", 0, 6.0)]
  [TestCase("byN", 0, 10.0)]
  [TestCase("byN", 2, 4.0)]
  [TestCase("pastBelowBy", 0, 12.0)]
  [TestCase("pastAboveBy", 0, 4.0)]
  [TestCase("negativeBy", 1, 2.0)]
  [TestCase("againstBy", 1, 2.0)]
  [TestCase("bigBy", 0, 4.0)]
  public void AnyOtherCounter_StaysADouble(string function, int argument, double expected) {
    Assert.That(Function(function).Locals.Where(local => local.Name == "i").Select(local => local.Type), Has.None.EqualTo(IrType.I32));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, Typed(function, argument))), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, Typed(function, argument))), Is.EqualTo(expected));
  }

  /// <summary>
  /// Error path: a destructuring or a for-of that writes the counter keeps it from being one; the import
  /// refuses both for what they are.
  /// </summary>
  [TestCase("for (let i = 0; i < 5; i++) { c++; if (n > 0) [i = 1] = [9]; }", "'a default in a destructuring'")]
  [TestCase("for (let i = 0; i < 5; i++) { c++; if (n > 0) for (i of [9]) c += 0; }", "'a for...of that does not declare one variable'")]
  public void AWriteTheImportRefuses_IsRefusedForItself(string loop, string refused) {
    var imported = JavaScriptFrontend.Import("written.mjs", $"export function f(n) {{ let c = 0; {loop} return c; }}");
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Message), Has.Some.Contains(refused));
  }

  /// <summary>
  /// The lanes of a Keccak state (#3196, Cipher's asymmetric/cross.js KeccakF): a counter stepped by 5 is an int32, so the
  /// index <c>2 * (x + y)</c> or <c>2 * ((y + 5) % 25)</c> made of it is an integral tree, and O0030 makes the variables named <c>i</c> of the
  /// function integers.
  /// </summary>
  [TestCase("lanes", 0, 0.0)]
  [TestCase("lanes", 22, 12.0)]
  [TestCase("lanes", 48, 28.0)]
  [TestCase("wrapped", 0, 20.0)]
  [TestCase("wrapped", 10, 0.0)]
  [TestCase("wrapped", 40, 15.0)]
  public void TheIndexOfALane_IsAnInteger(string function, int argument, double expected) {
    Assert.That(Function(function).Locals.Single(local => local.Name == "y").Type, Is.EqualTo(IrType.I32));
    var narrowed = IrIntegralFloats.Lower(_imported.Module!, IrType.I64);
    var indices = narrowed.Functions.Single(lowered => lowered.Name == function).Locals.Where(local => local.Name == "i").Select(local => local.Type).ToList();
    Assert.That(indices, Is.Not.Empty);
    Assert.That(indices, Is.All.EqualTo(IrType.I32));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, Typed(function, argument))), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(narrowed, function, Typed(function, argument))), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, Typed(function, argument))), Is.EqualTo(expected));
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes (#3248): the bound of a counter is a parameter of a function the module
  /// calls, which the calls type only after the step was first seen - a byte, a difference of two int32s, one past an int32,
  /// an inclusive bound one below the largest int32. The step waits for the bound, so the counter is an int32.
  /// </summary>
  [TestCase("late", "countTo", 0, 0.0)]
  [TestCase("late", "countTo", 10, 45.0)]
  [TestCase("late", "countTo", 300, 946.0)]
  [TestCase("span", "spanOf", 0, 0.0)]
  [TestCase("span", "spanOf", 5, 5.0)]
  [TestCase("inclusive", "upTo", 3, 5.0)]
  [TestCase("edge", "edgeTo", 0, 7.0)]
  [TestCase("edge", "edgeTo", 1, 6.0)]
  public void TheCounterOfALoopBoundedByAParameter_IsAnInt32(string function, string bounded, int argument, double expected) {
    Assert.That(Function(bounded).Locals.Single(local => local.Name == "i").Type, Is.EqualTo(IrType.I32));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, Typed(function, argument))), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, Typed(function, argument))), Is.EqualTo(expected));
  }

  /// <summary>
  /// The boundary just outside and the other classes stay doubles (#3248): an inclusive parameter bound that reaches the
  /// largest int32, a difference or a sum of int32s whose range passes it - the counter runs past 2^31 - 1 as node's does -,
  /// an exported parameter no JSDoc types and a parameter the calls give a fraction.
  /// </summary>
  [TestCase("past", "pastTo", 0, 8.0)]
  [TestCase("past", "pastTo", 1, 7.0)]
  [TestCase("wide", "wideOf", 2147483647, 17.0)]
  [TestCase("wide", "wideOf", 0, 0.0)]
  [TestCase("above", "aboveOf", 2147483647, 9.0)]
  [TestCase("above", "aboveOf", 2147483645, 7.0)]
  [TestCase("open", "open", 3, 3.0)]
  [TestCase("frac", "fracTo", 2, 3.0)]
  public void ACounterBoundedByAParameterOutsideInt32_StaysADouble(string function, string bounded, int argument, double expected) {
    Assert.That(Function(bounded).Locals.Single(local => local.Name == "i").Type, Is.EqualTo(IrType.F64));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, Typed(function, argument))), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, Typed(function, argument))), Is.EqualTo(expected));
  }

  /// <summary>Boundary: a bound no call ever types stops waiting once the module settles, and its counter is a double.</summary>
  [Test]
  public void ACounterBoundedByAParameterNoCallTypes_StaysADouble()
    => Assert.That(Function("never").Locals.Single(local => local.Name == "i").Type, Is.EqualTo(IrType.F64));

  /// <summary>Happy path: a list filled from the counter is one of integers, not of doubles.</summary>
  [TestCase(0, 0.0)]
  [TestCase(3, 9.0)]
  public void ATableFilledWithTheCounter_HoldsIntegers(int argument, double expected) {
    Assert.That(Function("table").Locals.Single(local => local.Name == "t").Type.Element!.IsInteger, Is.True);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "table", Typed("table", argument))), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method("table").Invoke(null, Typed("table", argument))), Is.EqualTo(expected));
  }

}
