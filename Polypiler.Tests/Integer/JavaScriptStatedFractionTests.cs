using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Frontends.JavaScript.Semantics;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Integer;

/// <summary>
/// A Number that may have a fraction where JSDoc states an integer type (#2339), as <c>rijndael.js</c>
/// passes <c>this.rounds = keyCopy.length / 4 + 6</c> to <c>@param {int32} round</c>: a stated contract,
/// checked where the value enters (ADR 0300, Contextual). The integer where the number is one of the
/// type; a <c>RangeError</c> - the IR's <c>ArithmeticException</c> - for a fraction or a NaN, 'integer
/// overflow' outside the type (<c>js-stated-fraction</c>). A parameter its function reads only under
/// <c>ToInt32</c> or <c>ToUint32</c> takes <c>ToInt32</c> or <c>ToUint32</c> of the double, which is all
/// the function sees of it. The expected values are node's on the same source.
/// JSDoc integer types are taken as contracts here (<c>--jsdoc-contracts</c>); by default they are hints (#2450).
/// </summary>
[TestFixture]
public sealed class JavaScriptStatedFractionTests {

  private const string Source = """
    /** @param {int} v @returns {int} */
    function id(v) { return v; }
    class Rounds {
      /** @param {number} n */
      constructor(n) { /** @type {int} */ this.r = n / 4 + 6; }
    }
    /** @param {uint32} a @param {uint32} b @returns {uint32} */
    function and32(a, b) { return (a & b) >>> 0; }
    /** @param {int32} a @returns {int32} */
    function half(a) { return a >> 1; }
    /** @param {number} a @returns {number} */ export function quotient(a) { return id(a / 2); }
    /** @param {number} a @returns {number} */ export function exact(a) { return id(a / 1); }
    /** @param {number} a @returns {number} */ export function field(a) { return new Rounds(a).r; }
    /** @param {number} a @returns {number} */ export function local(a) { /** @type {int} */ const m = a / 2; return m + 1; }
    /** @param {number} a @returns {number} */ export function element(a) { /** @type {int32[]} */ const e = new Array(2); e[0] = a / 2; e[1] = 0; return e[0]; }
    /** @param {number} a @returns {number} */ export function root(a) { return id(Math.sqrt(a)); }
    /** @param {number} a @returns {number} */ export function single(a) { return id(Math.fround(a)); }
    /** @param {number} n @returns {number} */ export function masked(n) { return and32(n / 16, 255); }
    /** @param {number} n @returns {number} */ export function halved(n) { return half(n / 2); }
    """;

  private static ImportResult Imported(string source) {
    var result = JavaScriptFrontend.Import("m.mjs", source, contracts: true);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result;
  }

  /// <summary>The value in the interpreter, or the name of what it raises.</summary>
  private static object Interpreted(IrModule module, string function, double argument) {
    try {
      return Convert.ToDouble(IrInterpreter.Call(module, function, [argument]));
    } catch (IrTrapException trap) {
      return trap.Message.Contains("integer overflow", StringComparison.Ordinal) ? "integer overflow" : trap.Message;
    } catch (IrException raised) {
      return raised.Class.Name;
    }
  }

  /// <summary>The value of the compiled C#, or the name of what it raises.</summary>
  private static object Compiled(string text, string function, double argument) {
    try {
      return Convert.ToDouble(GeneratedCSharp.Compile(text, false).Method(function).Invoke(null, [argument]));
    } catch (System.Reflection.TargetInvocationException invoked) when (invoked.InnerException is OverflowException) {
      return "integer overflow";
    } catch (System.Reflection.TargetInvocationException invoked) when (invoked.InnerException is ArithmeticException) {
      return "ArithmeticException";
    }
  }

  /// <summary>
  /// Happy path and equivalence classes: a quotient, a square root and a binary32 that are integers, passed
  /// where a parameter states an integer, are the integers node computes; a double passed to a parameter read
  /// only under ToInt32 or ToUint32 is what that coercion makes of it. A field, a local and an element of a
  /// stated array are no contracts: they take the double, fraction and all, as node keeps it (#1416).
  /// </summary>
  [TestCase("quotient", 8.0, 4.0)]
  [TestCase("field", 16.0, 10.0)]
  [TestCase("local", 10.0, 6.0)]
  [TestCase("element", 6.0, 3.0)]
  [TestCase("root", 49.0, 7.0)]
  [TestCase("single", 3.0, 3.0)]
  [TestCase("exact", 2147483647.0, 2147483647.0)]
  [TestCase("exact", -2147483648.0, -2147483648.0)]
  [TestCase("masked", 4100.5, 0.0)]
  [TestCase("masked", -1.5, 0.0)]
  [TestCase("halved", 4294967297.0, -1073741824.0)]
  [TestCase("halved", -7.0, -2.0)]
  [TestCase("field", 18.0, 10.5)]
  [TestCase("local", 5.0, 3.5)]
  [TestCase("element", 7.0, 3.5)]
  public void IntegerValue_IsWhatNodeComputes(string function, double argument, double expected) {
    var module = Imported(Source).Module!;
    Assert.That(Interpreted(module, function, argument), Is.EqualTo(expected));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(Compiled(text, function, argument), Is.EqualTo(expected), text);
  }

  /// <summary>
  /// Exception paths and boundaries: a fraction and a NaN passed as a stated integer raise a RangeError where
  /// node keeps them; just outside the stated int, 2147483648 and -2147483649, the conversion traps with
  /// 'integer overflow'.
  /// </summary>
  [TestCase("quotient", 3.0, "ArithmeticException")]
  [TestCase("quotient", double.NaN, "ArithmeticException")]
  [TestCase("root", 2.0, "ArithmeticException")]
  [TestCase("single", 0.5, "ArithmeticException")]
  [TestCase("exact", 2147483648.0, "integer overflow")]
  [TestCase("exact", -2147483649.0, "integer overflow")]
  public void BrokenContract_Raises(string function, double argument, string raised) {
    var module = Imported(Source).Module!;
    Assert.That(Interpreted(module, function, argument), Is.EqualTo(raised));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(Compiled(text, function, argument), Is.EqualTo(raised), text);
  }

  /// <summary>The module announces the check and carries the helper once; the coerced-only parameter needs neither.</summary>
  [Test]
  public void Module_AnnouncesTheCheck() {
    var result = Imported(Source);
    Assert.That(result.Caveats.Select(caveat => caveat.Id), Has.Member(JavaScriptFrontend.StatedFraction));
    Assert.That(result.Module!.Functions.Count(function => function.Name == JsHelpers.Integer), Is.EqualTo(1));
    var coerced = Imported("""
      /** @param {uint32} a @param {uint32} b @returns {uint32} */
      function and32(a, b) { return (a & b) >>> 0; }
      /** @param {number} n @returns {number} */ export function masked(n) { return and32(n / 16, 255); }
      """);
    Assert.That(coerced.Caveats.Select(caveat => caveat.Id), Has.No.Member(JavaScriptFrontend.StatedFraction));
    Assert.That(coerced.Module!.Functions.Select(function => function.Name), Has.No.Member(JsHelpers.Integer));
  }

  /// <summary>A result <c>@returns</c> states an integer of keeps its own type, as #1416 decided; nothing is checked.</summary>
  [Test]
  public void StatedResult_IsNotChecked() {
    var result = Imported("/** @param {number} a @returns {int} */ export function f(a) { return a / 2; }");
    Assert.That(result.Module!.Functions[0].ReturnType, Is.EqualTo(IrType.F64));
    Assert.That(result.Caveats.Select(caveat => caveat.Id), Has.No.Member(JavaScriptFrontend.StatedFraction));
  }

}
