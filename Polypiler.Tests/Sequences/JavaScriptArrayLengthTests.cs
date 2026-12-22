using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Sequences;

/// <summary>
/// <c>new Array(n)</c> of any Number length (#2341), as <c>anubis.js</c> sizes its key schedule with
/// <c>new Array(R + 1)</c> of a quotient and <c>darkcrypt-rijndael256.js</c> with a product of module
/// constants: the length is checked as ECMA-262 §23.1.1.1 checks it - a fraction or a NaN raises a
/// <c>RangeError</c>, a negative length one too, which the translation raises as 'integer overflow', an
/// <c>ArithmeticException</c> as the frontend's <c>RangeError</c> is. Where a list is expected it is a
/// list of <c>n</c> elements: of numbers, or of the null reference for arrays. The expected values are node's
/// on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptArrayLengthTests {

  private const string Source = """
    const NB = 8;
    const NR = NB + 6;
    export function product() { return new Array(NB * (NR + 1)).length; }
    /** @param {number} n @returns {number} */
    export function quotient(n) { return new Array(n / 2).length; }
    /** @param {int} n @returns {number} */
    export function whole(n) { return new Array(n * 2).length; }
    export function numbers() { /** @type {uint8[]} */ const w = new Array(4); for (let i = 0; i < 4; i++) w[i] = i + 1; w.push(9); let s = 0; for (const x of w) s = s * 10 + x; return s; }
    export function arrays() { /** @type {uint8[][]} */ const w = new Array(3); for (let i = 0; i < 3; i++) w[i] = [i + 4]; w.push([7]); return w.length * 10 + w[2][0]; }
    """;

  private static IrModule Import(string source) {
    var result = JavaScriptFrontend.Import("m.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static object Interpreted(IrModule module, string function, object[] arguments) {
    try {
      return Convert.ToDouble(IrInterpreter.Call(module, function, arguments));
    } catch (IrException raised) {
      return raised.Class.Name;
    }
  }

  private static object Compiled(string text, string function, object[] arguments) {
    try {
      return Convert.ToDouble(GeneratedCSharp.Compile(text, false).Method(function).Invoke(null, arguments));
    } catch (System.Reflection.TargetInvocationException invoked) when (invoked.InnerException is ArithmeticException raised) {
      return raised is OverflowException ? "OverflowException" : "ArithmeticException";
    }
  }

  /// <summary>
  /// Happy path, equivalence classes and boundaries: a product of constants, a quotient that is whole, a whole
  /// double of 0 and of 6, a list of numbers and a list of arrays made by <c>new Array(n)</c>; a fraction and a
  /// NaN raise the RangeError, a negative length its 'integer overflow'.
  /// </summary>
  [TestCase("product", null, 120.0)]
  [TestCase("quotient", 8.0, 4.0)]
  [TestCase("quotient", 3.0, "ArithmeticException")]
  [TestCase("quotient", double.NaN, "ArithmeticException")]
  [TestCase("whole", 0, 0.0)]
  [TestCase("whole", 3, 6.0)]
  [TestCase("whole", -1, "OverflowException")]
  [TestCase("numbers", null, 12349.0)]
  [TestCase("arrays", null, 46.0)]
  public void Length_IsWhatNodeMakesOfIt(string function, object? argument, object expected) {
    var module = Import(Source);
    object[] arguments = argument is null ? [] : [argument];
    Assert.That(Interpreted(module, function, arguments), Is.EqualTo(expected));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(Compiled(text, function, arguments), Is.EqualTo(expected), text);
  }

  /// <summary>A list of arrays is made by one function of the module, whatever number of places makes one.</summary>
  [Test]
  public void ListOfArrays_IsMadeByOneFunction() {
    var module = Import("""
      export function f() { /** @type {uint8[][]} */ const a = new Array(2); a.push([1]); /** @type {uint8[][]} */ const b = new Array(3); b.push([2]); return a.length + b.length; }
      """);
    Assert.That(module.Functions.Count(function => function.Name.StartsWith("$nulls", StringComparison.Ordinal)), Is.EqualTo(1));
    Assert.That(IrInterpreter.Call(module, "f", []), Is.EqualTo(7.0));
  }

  /// <summary>Exception: a length that is no Number, and a list of elements that are neither held by an array nor null, are refused by name.</summary>
  [TestCase("export function f() { return new Array(\"3\").length; }", "'new Array of a length that is no number, which is string' is not supported yet")]
  [TestCase("export function f() { const w = new Array(2); w[0] = new Map(); w.push(new Map()); return w.length; }", "'new Array of a length where a list of Map<float64, float64> is expected' is not supported yet")]
  public void Construct_IsRefused(string source, string refusal) {
    var result = JavaScriptFrontend.Import("m.mjs", source);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Member(refusal));
  }

}
