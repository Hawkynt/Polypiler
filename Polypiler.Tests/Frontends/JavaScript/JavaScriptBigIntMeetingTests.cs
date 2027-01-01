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
/// after both operands are evaluated, never a silent mix. So does one on a typed BigInt and a typed Number whose kinds the values
/// decide (#4387); what only a statement or no caller of the file decides stays refused. The expected values are node's.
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

  private const string Typed = """
    let s = 1n; let t = 1; let log = '';
    /** @param {number} n */
    function L(n) { log += n; return n; }
    function B(n) { log += String(n); return n; }
    function two() { return 2n; }
    function plus(a, b) { return a + b; }
    export function sum() { try { s = s + t; return 'no'; } catch (e) { return (e instanceof TypeError ? 'TypeError' : 'other') + String(s); } }
    export function order() { log = ''; try { const v = L(1) - B(2n); return 'no'; } catch (e) { return log + ':' + (e instanceof TypeError); } }
    export function compoundNumber() { let x = 1; try { x += 2n; } catch (e) { return x + ':' + (e instanceof TypeError); } return 'no'; }
    export function compoundBig() { let x = 5n; const y = 1; try { x *= y; } catch (e) { return String(x) + ':' + (e instanceof TypeError) + y; } return 'no'; }
    export function zero() { const x = 0; const y = 0n; try { const z = x + y; return 'no'; } catch (e) { return 'thrown' + x + y; } }
    export function called() { let n = 3; n++; try { const z = two() * (n > 2 ? n : -n); return 'no'; } catch (e) { return 'thrown'; } }
    export function passed() { try { const z = plus(1, 2n); return 'no'; } catch (e) { return 'thrown'; } }
    export function converted() { const x = BigInt('7'); const y = Math.floor(2.5); try { const z = -x - +y; return 'no'; } catch (e) { return 'thrown'; } }
    export function shifted() { const x = 7 >>> 1; try { const z = 1n << x; return 'no'; } catch (e) { return 'thrown' + x; } }
    export function wrapped() { const x = 1; const y = 2n; try { const z = BigInt.asUintN(64, x + y); return 'no'; } catch (e) { return 'thrown' + x + y; } }
    export function nested() { log = ''; const x = 1; try { const z = (x + 2n) * B(3n); return 'no'; } catch (e) { return 'thrown' + log + x; } }
    export function counted() { const x = 1; try { const z = 5n << (x + 2n); return 'no'; } catch (e) { return 'thrown' + x; } }
    /** @param {number} a */
    export function stated(a) { try { const z = 2n * a; return 'no'; } catch (e) { return 'thrown'; } }
    """;

  /// <summary>Test design of #4387: the operands run first and in order, a compound assignment leaves its target, and a catch finds a TypeError.</summary>
  [TestCase("sum", "TypeError1")]
  [TestCase("order", "12:true")]
  [TestCase("compoundNumber", "1:true")]
  [TestCase("compoundBig", "5:true1")]
  [TestCase("zero", "thrown00")]
  [TestCase("called", "thrown")]
  [TestCase("passed", "thrown")]
  [TestCase("converted", "thrown")]
  [TestCase("shifted", "thrown3")]
  [TestCase("wrapped", "thrown12")]
  [TestCase("nested", "thrown1")]
  [TestCase("counted", "thrown1")]
  [TestCase("stated", "thrown", 3.0)]
  public void ATypedBigIntAndATypedNumber_Throw(string function, string expected, params object[] arguments) {
    var module = Imported(Typed);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(IrInterpreter.Instantiate(module).Call(function, arguments), Is.EqualTo(expected));
    Assert.That(compiled.Method(function).Invoke(null, arguments), Is.EqualTo(expected));
  }

  /// <summary>Every operator throws, whichever side the BigInt is on.</summary>
  [Test]
  public void EveryOperator_ThrowsOnTheMix([Values("+", "-", "*", "/", "%", "**", "&", "|", "^", "<<", ">>", ">>>")] string op, [Values] bool bigFirst) {
    var module = Imported($"export function f() {{ const x = 1; const y = 2n; try {{ const z = {(bigFirst ? $"y {op} x" : $"x {op} y")}; return 'no'; }} catch (e) {{ return (e instanceof TypeError ? 'TypeError' : 'other') + x + y; }} }}");
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo("TypeError12"));
    Assert.That(GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false).Method("f").Invoke(null, []), Is.EqualTo("TypeError12"));
  }

  /// <summary>
  /// Error path: an operand whose kind the values do not decide stays refused by name - a parameter a caller from outside passes, a
  /// 64-bit integer only JSDoc states, a field, a function one of whose returns is such an operand, a parameter with a default.
  /// </summary>
  [TestCase("export function f(a) { const b = 2n * a; return 0; }", "* on bigint and number")]
  [TestCase("/** @param {uint64} v @param {number} m */ export function f(v, m) { const b = v & m; return 0; }", "& on")]
  [TestCase("class C { constructor() { this.n = 1; } }\nexport function f() { const c = new C(); const b = 2n * c.n; return 0; }", "* on bigint and number")]
  [TestCase("function g(a, k) { if (k) return a; return 1; }\nexport function f(a) { const b = 2n * g(a, true); return 0; }", "* on bigint and number")]
  [TestCase("function g(a = 1) { return 2n * a; }\nexport function f() { const b = g(3); return 0; }", "* on bigint and number")]
  public void AnUndecidedOperand_StaysRefused(string source, string message)
    => Assert.That(JavaScriptFrontend.Import("bigints.mjs", source).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message));

  /// <summary>A BigInt and an integer Number compare by their values, a BigInt no 64-bit integer holds among them.</summary>
  [Test]
  public void AComparisonWithAnInteger_IsOneOfTheValues() {
    var module = Imported("""
      const vs = [0n, 6n, 7n, -3n, 123456789012345678901234567890n];
      export function literal() { let r = ''; for (const v of vs) r += (v < 6 ? 1 : 0) + '' + (v <= 6 ? 1 : 0) + (v > 6 ? 1 : 0) + (6 >= v ? 1 : 0) + (v == 6 ? 1 : 0) + (v != -3 ? 1 : 0) + ' '; return r; }
      export function counter() { let r = 0; for (let i = 0; i < 8; i++) if (5n > i) r += i; return '' + r; }
      """);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    foreach (var (function, expected) in new[] { ("literal", "110101 010111 001001 110100 001001 "), ("counter", "10") }) {
      Assert.That(IrInterpreter.Instantiate(module).Call(function, []), Is.EqualTo(expected));
      Assert.That(compiled.Method(function).Invoke(null, []), Is.EqualTo(expected));
    }
  }

  /// <summary>Error path: a comparison with a Number that may have a fraction stays refused by name.</summary>
  [Test]
  public void AComparisonOfABigIntAndANumber_StaysRefused() {
    var result = JavaScriptFrontend.Import("bigints.mjs", "/** @param {number} a */ export function f(a) { return 1n < a; }");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("< on bigint and number"));
  }
}
