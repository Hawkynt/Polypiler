using System;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A variant that may hold a BigInt (#4184): a place a BigInt and a value of another kind reach is a variant, whose operators
/// are ECMA-262's across the kinds - two BigInts compute exactly, a BigInt beside a Number throws the TypeError, and the
/// comparisons, the equalities, the truth and the text take either. Each row gives what node gives with the BigInt and with
/// the string <c>'x'</c> in the place.
/// </summary>
[TestFixture]
public sealed class JavaScriptBigIntVariantTests {

  /// <summary>The function of a row: <c>v</c> is the BigInt for 0 and <c>'x'</c> otherwise, and the result is the text of the expression or the name of what it throws.</summary>
  private static string Source(string big, string expression)
    => $"export function f(n) {{ const v = n === 0 ? {big} : 'x'; try {{ return String({expression}); }} catch (e) {{ return e instanceof TypeError ? 'TypeError' : e instanceof RangeError ? 'RangeError' : 'other'; }} }}";

  /// <summary>
  /// The fixture of the issue: a BigInt, a Number or a string in one place, its text, its kind, its equalities and a bitwise operator
  /// that mixes. A place only BigInts and Numbers reach is their union (#3015), so the string makes it a variant.
  /// </summary>
  private const string Mix = "/** @param {int32} n @returns {string} */\nexport function mix(n) {\n  const v = n === 0 ? 5n : n === 1 ? 5 : 'x';\n"
    + "  const s = String(v) + ',' + typeof v + ',' + (v === 5) + ',' + (v == 5);\n"
    + "  try { return s + ',' + String(v ^ 3n); } catch (e) { return s + ',' + (e instanceof TypeError ? 'TypeError' : 'other'); }\n}";

  // Arithmetic of two BigInts, exact and truncated toward zero; a zero divisor and a negative exponent are RangeErrors.
  [TestCase("-7n", "v - 2n", "-9", "TypeError")]
  [TestCase("-7n", "v * 2n", "-14", "TypeError")]
  [TestCase("-7n", "v / 2n", "-3", "TypeError")]
  [TestCase("-7n", "v % 2n", "-1", "TypeError")]
  [TestCase("7n", "v % -2n", "1", "TypeError")]
  [TestCase("2n", "v ** 3n", "8", "TypeError")]
  [TestCase("0n", "v ** 0n", "1", "TypeError")]
  [TestCase("2n ** 70n", "v * v", "1393796574908163946345982392040522594123776", "NaN")]
  [TestCase("-7n", "v / 0n", "RangeError", "TypeError")]
  [TestCase("-7n", "v % 0n", "RangeError", "TypeError")]
  [TestCase("2n", "v ** -1n", "RangeError", "TypeError")]
  // A BigInt beside a Number throws the TypeError; a string beside a Number is a Number.
  [TestCase("5n", "v - 1", "TypeError", "NaN")]
  [TestCase("5n", "v * 2", "TypeError", "NaN")]
  [TestCase("5n", "v ** 2", "TypeError", "NaN")]
  [TestCase("5n", "v & 1", "TypeError", "0")]
  [TestCase("5n", "v << 1", "TypeError", "0")]
  // The bitwise operators of two's complements, and the shifts, a negative count the other way; >>> has no BigInt.
  [TestCase("-5n", "v & 6n", "2", "TypeError")]
  [TestCase("-5n", "v | 2n", "-5", "TypeError")]
  [TestCase("-5n", "v ^ 3n", "-8", "TypeError")]
  [TestCase("-5n", "v << 2n", "-20", "TypeError")]
  [TestCase("-5n", "v >> 1n", "-3", "TypeError")]
  [TestCase("-5n", "v << -1n", "-3", "TypeError")]
  [TestCase("5n", "v << 0n", "5", "TypeError")]
  [TestCase("-5n", "v >>> 1n", "TypeError", "TypeError")]
  // A count beyond 2^30: every bit shifted out to the right, a RangeError to the left unless the value is 0.
  [TestCase("-5n", "v >> (2n ** 40n)", "-1", "TypeError")]
  [TestCase("5n", "v >> (2n ** 40n)", "0", "TypeError")]
  [TestCase("5n", "v << (2n ** 40n)", "RangeError", "TypeError")]
  [TestCase("0n", "v << (2n ** 40n)", "0", "TypeError")]
  [TestCase("5n", "v << -(2n ** 40n)", "0", "TypeError")]
  // On the boundary: 2^30 to the left is a BigInt of more bits than JavaScript has, to the right it leaves the sign.
  [TestCase("1n", "typeof (v << (2n ** 30n))", "RangeError", "TypeError")]
  [TestCase("-1n", "typeof (v >> -(2n ** 30n))", "RangeError", "TypeError")]
  [TestCase("-5n", "v >> (2n ** 30n)", "-1", "TypeError")]
  [TestCase("0n", "v << (2n ** 30n)", "0", "TypeError")]
  // The unary operators: - and ~ of a BigInt are BigInts, + of one the TypeError of ToNumber.
  [TestCase("2n ** 70n", "-v", "-1180591620717411303424", "NaN")]
  [TestCase("-5n", "~v", "4", "-1")]
  [TestCase("5n", "+v", "TypeError", "NaN")]
  // + of two BigInts adds them, of a string concatenates the text, of a Number throws.
  [TestCase("5n", "v + 1n", "6", "x1")]
  [TestCase("5n", "v + \"y\"", "5y", "xy")]
  [TestCase("5n", "\"y\" + v", "y5", "yx")]
  [TestCase("5n", "v + 1", "TypeError", "x1")]
  [TestCase("-(2n ** 70n)", "v", "-1180591620717411303424", "x")]
  // Comparison with a Number by the mathematical values, a NaN false and an infinity beyond every BigInt.
  [TestCase("5n", "v < 5.5", "true", "false")]
  [TestCase("5n", "v > 4.5", "true", "false")]
  [TestCase("5n", "v <= 5", "true", "false")]
  [TestCase("5n", "v >= 6", "false", "false")]
  [TestCase("5n", "v < NaN", "false", "false")]
  [TestCase("5n", "v >= NaN", "false", "false")]
  [TestCase("5n", "v < Infinity", "true", "false")]
  [TestCase("5n", "v > -Infinity", "true", "false")]
  [TestCase("-5n", "v < -4.5", "true", "false")]
  [TestCase("-5n", "v > -5.5", "true", "false")]
  [TestCase("5n", "v > 1e300", "false", "false")]
  [TestCase("2n ** 1100n", "v > 1e300", "true", "false")]
  [TestCase("5n", "v > true", "true", "false")]
  // Comparison with a string by StringToBigInt, which a text that is no integer leaves undefined: false.
  [TestCase("5n", "v < \"6\"", "true", "false")]
  [TestCase("5n", "v < \"5.5\"", "false", "false")]
  [TestCase("5n", "v >= \"5.5\"", "false", "true")]
  [TestCase("5n", "v > \" 4 \"", "true", "true")]
  [TestCase("5n", "v < \"0x10\"", "true", "false")]
  [TestCase("5n", "v < \"abc\"", "false", "false")]
  [TestCase("5n", "\"\" < v", "true", "true")]
  [TestCase("5n", "v < 6n", "true", "false")]
  [TestCase("5n", "2n ** 70n > v", "true", "false")]
  [TestCase("5n", "5.5 > v", "true", "false")]
  [TestCase("5n", "NaN < v", "false", "false")]
  // == of a BigInt and a Number, a string or a Boolean by value; === by kind.
  [TestCase("16n", "v == 16", "true", "false")]
  [TestCase("16n", "16 == v", "true", "false")]
  [TestCase("16n", "v == 16.5", "false", "false")]
  [TestCase("16n", "v == Infinity", "false", "false")]
  [TestCase("16n", "v == \"16\"", "true", "false")]
  [TestCase("16n", "v == \" 0x10 \"", "true", "false")]
  [TestCase("16n", "v == \"1.6e1\"", "false", "false")]
  [TestCase("16n", "v == \"abc\"", "false", "false")]
  [TestCase("16n", "v == \"+16\"", "true", "false")]
  [TestCase("16n", "v == \"-16\"", "false", "false")]
  [TestCase("-16n", "v == \"-16\"", "true", "false")]
  [TestCase("16n", "v == \"0b10000\"", "true", "false")]
  [TestCase("16n", "v == \"0o20\"", "true", "false")]
  [TestCase("16n", "v == \"-0x10\"", "false", "false")]
  [TestCase("0n", "v == \"0x\"", "false", "false")]
  [TestCase("0n", "v == \"  \"", "true", "false")]
  [TestCase("0n", "v == \"\"", "true", "false")]
  [TestCase("1n", "v == true", "true", "false")]
  [TestCase("0n", "v == false", "true", "false")]
  [TestCase("16n", "v == null", "false", "false")]
  [TestCase("16n", "v != 16n", "false", "true")]
  [TestCase("16n", "v === 16", "false", "false")]
  [TestCase("5n", "v === 5n", "true", "false")]
  // The truth of a BigInt is whether it is 0, its text its decimal digits, its kind bigint.
  [TestCase("0n", "!v", "true", "false")]
  [TestCase("0n", "v ? 1 : 2", "2", "1")]
  [TestCase("3n", "v ? 1 : 2", "1", "1")]
  [TestCase("-(2n ** 70n)", "String(v)", "-1180591620717411303424", "x")]
  [TestCase("0n", "String(v)", "0", "x")]
  [TestCase("0n", "typeof v", "bigint", "string")]
  public void AnOperatorOnAVariantThatMayHoldABigInt_GivesNodesValue(string big, string expression, string ofBig, string ofText) {
    var result = JavaScriptFrontend.Import("snippet.mjs", Source(big, expression));
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    string Run(double n) => Convert.ToString(IrInterpreter.Call(result.Module!, "f", [n]), CultureInfo.InvariantCulture)!;
    Assert.That((Run(0), Run(1)), Is.EqualTo((ofBig, ofText)));
  }

  /// <summary>Scenarios of the issue: a BigInt in the variant, a Number in the place mixed with a BigInt, and the string, as node gives them.</summary>
  [Test]
  public void TheFixture_GivesNodesValue() {
    var result = JavaScriptFrontend.Import("v1.mjs", Mix);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    Assert.That(new[] { 0, 1, 2 }.Select(n => IrInterpreter.Call(result.Module!, "mix", [n])), Is.EqualTo(new[] { "5,bigint,false,true,6", "5,number,true,true,TypeError", "x,string,false,false,TypeError" }));
  }

  /// <summary>The fixture and rows of each class of operator, translated by the command to C#, compiled and called, give what node gives; and to JavaScript, a script the profile takes.</summary>
  [TestCase("v1.mjs", "mix", new[] { "5,bigint,false,true,6", "5,number,true,true,TypeError" })]
  [TestCase("-7n|v / 2n", "f", new[] { "-3", "TypeError" })]
  [TestCase("-7n|v % 0n", "f", new[] { "RangeError", "TypeError" })]
  [TestCase("2n ** 70n|v * v", "f", new[] { "1393796574908163946345982392040522594123776", "NaN" })]
  [TestCase("5n|v - 1", "f", new[] { "TypeError", "NaN" })]
  [TestCase("-5n|v >> 1n", "f", new[] { "-3", "TypeError" })]
  [TestCase("5n|v << (2n ** 40n)", "f", new[] { "RangeError", "TypeError" })]
  [TestCase("-5n|~v", "f", new[] { "4", "-1" })]
  [TestCase("5n|v + \"y\"", "f", new[] { "5y", "xy" })]
  [TestCase("5n|v < 5.5", "f", new[] { "true", "false" })]
  [TestCase("5n|v < \"0x10\"", "f", new[] { "true", "false" })]
  [TestCase("16n|v == \" 0x10 \"", "f", new[] { "true", "false" })]
  [TestCase("0n|!v", "f", new[] { "true", "false" })]
  // The operators of 32 bits, of a BigInt the TypeError and of a Number in a variant that holds none its integer.
  [TestCase("-5n|v >>> 1n", "f", new[] { "TypeError", "TypeError" })]
  [TestCase("-5|v >>> 1", "f", new[] { "2147483645", "0" })]
  [TestCase("-5|v >> 1", "f", new[] { "-3", "0" })]
  [TestCase("2147483647|v << 1", "f", new[] { "-2", "0" })]
  [TestCase("-5|v & 6", "f", new[] { "2", "0" })]
  [TestCase("-5|v | 2", "f", new[] { "-5", "2" })]
  [TestCase("4294967295|v ^ 3", "f", new[] { "-4", "3" })]
  [Category("Slow")]
  public void TheTranslation_GivesWhatNodeGives(string row, string function, string[] node) {
    var source = row == "v1.mjs" ? Mix : Source(row.Split('|', 2)[0], row.Split('|', 2)[1]);
    var folder = Path.Combine(Path.GetTempPath(), "polypiler-jsbigvariant-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try {
      var path = Path.Combine(folder, "snippet.mjs");
      File.WriteAllText(path, source);
      string Translated(string target) {
        using var printed = new StringWriter();
        using var error = new StringWriter();
        var output = Path.Combine(folder, target);
        Assert.That(TranslateCommand.Run([path, "--from", "javascript", "--to", target, "--output", output], printed, error), Is.Zero, error.ToString());
        return File.ReadAllText(Directory.GetFiles(output).Single(file => Path.GetFileName(file) != "polypiler.manifest.json"));
      }

      var text = Translated("csharp");
      var method = GeneratedCSharp.Compile(text, false).Method(function);
      Assert.That(new object[] { 0, 1 }.Select(n => method.Invoke(null, [method.GetParameters()[0].ParameterType == typeof(int) ? n : Convert.ToDouble(n, CultureInfo.InvariantCulture)])), Is.EqualTo(node), text);
      var script = Translated("javascript");
      Assert.That(GeneratedJavaScript.Problems(script, JavaScriptProfile.Default), Is.Empty, script);
    } finally {
      Directory.Delete(folder, true);
    }
  }

  /// <summary>A variant of a number and a string that a BigInt joins later may hold it too: its product is the BigInt's square.</summary>
  [Test]
  public void AVariantABigIntJoinsLater_HoldsIt() {
    var result = JavaScriptFrontend.Import("snippet.mjs", "export function f(n) { let x = 1; if (n > 0) x = 'a'; if (n > 1) x = 2n; return String(x * x); }");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    Assert.That(new[] { 0.0, 1.0, 2.0 }.Select(n => IrInterpreter.Call(result.Module!, "f", [n])), Is.EqualTo(new[] { "1", "NaN", "4" }));
  }

  /// <summary>A BigInt or a Number that a string joins is a variant that holds the member each gives, as node gives "1number", "2bigint" and "astring".</summary>
  [Test]
  public void AUnionAnotherKindJoins_IsAVariant() {
    var result = JavaScriptFrontend.Import("snippet.mjs", "export function f(n) { let x = 1; if (n > 0) x = 2n; if (n > 1) x = 'a'; return String(x) + typeof x; }");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    Assert.That(new[] { 0.0, 1.0, 2.0 }.Select(n => IrInterpreter.Call(result.Module!, "f", [n])), Is.EqualTo(new[] { "1number", "2bigint", "astring" }));
  }

  /// <summary>An element of a list of BigInts a helper clears with 0, a union, that a string joins in a variable makes the variable a variant, as node gives "1bigint,0number,sstring".</summary>
  [Test]
  public void AUnionElementAStringJoins_IsAVariant() {
    var result = JavaScriptFrontend.Import("either.mjs", """
      const Ops = {
        /** @template T @param {T[]} arr @param {int32} n */
        ClearSome: function(arr, n) { for (let i = 0; i < n && i < arr.length; ++i) arr[i] = 0; }
      };
      /** @param {int32} k @returns {string} */
      export function f(k) { const a = [1n, 2n]; Ops.ClearSome(a, k); let x = a[0]; if (k > 1) x = "s"; return String(x) + typeof x; }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, () => string.Join("\n", result.Diagnostics));
    Assert.That(new[] { 0, 1, 2 }.Select(k => IrInterpreter.Call(result.Module!, "f", [k])), Is.EqualTo(new[] { "1bigint", "0number", "sstring" }));
  }

  /// <summary>A stated BigInt that is not the first parameter: a call of the helper inside another is of the kind of its own argument there, as node gives "20,14,28".</summary>
  [Test]
  public void AHelperWhoseSecondParameterIsAStatedBigInt_IsCopiedByTheKindOfThatArgument() {
    var result = JavaScriptFrontend.Import("snippet.mjs", """
      /** @param {number} k @param {bigint} b */
      function twice(k, b) { return b + b; }
      export function f(n) { return String(twice(2, twice(1, 5n))) + "," + String(twice(3, 7)) + "," + String(twice(3, twice(1, 7))); }
      """);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    Assert.That(IrInterpreter.Call(result.Module!, "f", [0.0]), Is.EqualTo("20,14,28"));
  }

  /// <summary>++ of a variant that may hold a BigInt steps by 1n where it holds one, which no helper does yet: refused by name.</summary>
  [Test]
  public void AStepOfAVariantThatMayHoldABigInt_IsRefusedByName()
    => Assert.That(JavaScriptFrontend.Import("snippet.mjs", "export function f(n) { let v = n === 0 ? 5n : 'x'; v++; return String(v); }").Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.EqualTo("'a ++ or -- of a variant that may hold a BigInt' is not supported yet"));

  /// <summary>What a variant still cannot hold beside a BigInt: an array, which no variant of a typed array holds (PLY1105).</summary>
  [TestCase("function f(n) { let x = [1]; x = 1n; return 1; }", "'x' holds both int32[] and bigint")]
  [TestCase("function f(n) { let x = 1; x = true; x = 1n; x = [1]; return 1; }", "'x' holds both a variant and int32[]")]
  public void WhatTheVariantCannotHold_IsRefused(string source, string message)
    => Assert.That(JavaScriptFrontend.Import("snippet.mjs", source).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo(message));

  /// <summary>A BigInt beside a Number with no variant between them keeps its typed rule: the TypeError of a literal, the refusal of a comparison of the two kinds.</summary>
  [Test]
  public void ABigIntBesideANumberOutsideAVariant_KeepsItsRule()
    => Assert.That(JavaScriptFrontend.Import("snippet.mjs", "/** @param {bigint} b */ export function f(b, n) { return b < n + 1; }").Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("< on bigint and number"));

}
