using System;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// Values of two kinds (#1593): a place that numbers, truth values, strings, <c>null</c> and
/// <c>undefined</c> reach together is a variant, and its operators are those of JavaScript's semantics
/// table. Each row gives what node prints for the same calls.
/// </summary>
[TestFixture]
public sealed class JavaScriptVariantTests {

  /// <summary>The script, the function called, its arguments and what node gave for each: the rows whose function gives text, which a translation is compared on as well.</summary>
  private static readonly object[] _texts = [
    // Happy path: a local that holds a number or a string, and the operators on it.
    new object[] {
      "function g(x) { return x + 1; }\nfunction pick(n) { let x = 1; if (n > 0) x = \"s\"; return x; }\n"
      + "export function h(n) { return String(g(n > 0 ? \"1\" : 1)) + \"|\" + String(pick(n)) + \"|\" + (pick(n) * 2) + \"|\" + (pick(n) ? \"t\" : \"f\") + \"|\" + (true + 1); }",
      "h", new object[] { 1.0, 0.0, -1.0 }, new[] { "11|s|NaN|t|2", "2|1|2|t|2", "2|1|2|t|2" }
    },
    // The functions of Math and the global isNaN and isFinite convert as ToNumber does; Number.isNaN and its kin convert nothing.
    new object[] {
      "function pick(n) { let x = 1.5; if (n > 1) x = \"abc\"; if (n > 2) x = 7; return x; }\n"
      + "export function f(n) { const t = n > 0; const s = n > 0 ? \"abc\" : \"12\"; const v = pick(n);\n"
      + "  return isNaN(t) + \",\" + isFinite(t) + \",\" + Number.isNaN(t) + \",\" + Math.sin(t) + \",\" + t ** 2 + \",\" + Number.isNaN(s) + \",\" + isNaN(s)"
      + " + \",\" + Number.isNaN(v) + \",\" + Number.isFinite(v) + \",\" + Number.isInteger(v) + \",\" + Number.isSafeInteger(v) + \",\" + isNaN(v); }",
      "f", new object[] { 0.0, 2.0, 3.0 }, new[] {
        "false,true,false,0,0,false,false,false,true,false,false,false",
        "false,true,false,0.8414709848078965,1,false,true,false,false,false,false,true",
        "false,true,false,0.8414709848078965,1,false,true,false,true,true,true,false"
      }
    },
    // A number that may be undefined and a string that may be null, into a variant: the absent value they hold, or their value.
    new object[] { "function m(n) { if (n > 0) return 1; }\nexport function f(n) { let x = \"a\"; if (n > 1) x = m(n - 2); return String(x); }", "f", new object[] { 0.0, 2.0, 3.0 }, new[] { "a", "undefined", "1" } },
    new object[] { "function s(n) { return n > 0 ? \"t\" : null; }\nexport function f(n) { let x = 1; if (n > 1) x = s(n - 2); return String(x); }", "f", new object[] { 0.0, 2.0, 3.0 }, new[] { "1", "null", "t" } },
    // ?? of a variant: the fallback where it holds an absent value (#2062).
    new object[] { "export function f(n) { let x = 1; if (n > 0) x = null; if (n > 1) x = 'a'; return String(x ?? 'z'); }", "f", new object[] { 0.0, 1.0, 2.0 }, new[] { "1", "z", "a" } },
    // !== of a truth value and a number.
    new object[] { "export function f(n) { const a = n > 0; return String(a !== n); }", "f", new object[] { 0.0, 1.0 }, new[] { "true", "true" } },
    // Both absent values in a place two kinds of value reach, told apart (#1989).
    new object[] { "export function f(n) { let s = undefined; if (n > 1) s = null; if (n > 2) s = 'x'; if (n > 3) s = 4; return String(s) + typeof s + String(s + 1); }", "f", new object[] { 0.0, 2.0, 3.0, 4.0 }, new[] { "undefinedundefinedNaN", "nullobject1", "xstringx1", "4number5" } },
    // === null, == null and === undefined of each absent value, a string and a number.
    new object[] {
      "function pick(n) { let v = 'a'; if (n > 0) v = undefined; if (n > 1) v = null; if (n > 2) v = 1; return v; }\n"
      + "export function f(n) { const v = pick(n); return String(v === null) + String(v == null) + String(v === undefined) + String(v == undefined) + String(v !== null) + String(v != undefined); }",
      "f", new object[] { 0.0, 1.0, 2.0, 3.0 }, new[] { "falsefalsefalsefalsetruetrue", "falsetruetruetruetruefalse", "truetruefalsetruefalsefalse", "falsefalsefalsefalsetruetrue" }
    },
    // typeof of each tag a variant holds.
    new object[] {
      "function each(n) { if (n === 0) return 1; if (n === 1) return 's'; if (n === 2) return true; if (n === 3) return null; return undefined; }\nexport function f(n) { return typeof each(n); }",
      "f", new object[] { 0.0, 1.0, 2.0, 3.0, 4.0 }, new[] { "number", "string", "boolean", "object", "undefined" }
    }
  ];

  /// <summary>The rows whose function gives a variant.</summary>
  private static readonly object[] _cases = [
    // A place a number and a truth value reach, by an assignment, a conditional and a return.
    new object[] { "function f(n) { let x = 1; if (n > 1) x = true; return x; }", "f", new object[] { 0.0, 2.0 }, new[] { "1", "true" } },
    new object[] { "function f(n) { let x = true; if (n > 0) x = n > 1 ? 2 : 3; return x; }", "f", new object[] { 0.0, 1.0, 2.0 }, new[] { "true", "3", "2" } },
    new object[] { "function f(n) { if (n > 1) return 1; return true; }", "f", new object[] { 0.0, 2.0 }, new[] { "true", "1" } },
    // undefined from a function that returns nothing, which is still called.
    new object[] { "function g() { } function f(n) { let x = 1; if (n > 1) x = g(); return x; }", "f", new object[] { 0.0, 2.0 }, new[] { "1", "undefined" } },
    // A parameter JSDoc states a truth value that the function assigns a number.
    new object[] { "/** @param {boolean} t */ function f(t) { t = 1; return t; }", "f", new object[] { true }, new[] { "1" } },
    // ++ of a truth value makes it a number.
    new object[] { "function f(n) { let t = n > 1; t++; return t; }", "f", new object[] { 0.0, 2.0 }, new[] { "1", "2" } },
    new object[] { "function f(n) { let t = n > 1; t--; return t; }", "f", new object[] { 0.0, 2.0 }, new[] { "-1", "0" } }
  ];

  /// <summary>Every row.</summary>
  private static object[] Cases => [.. _texts, .. _cases];

  /// <summary>
  /// The rows that give text, translated by the command - the shared de-dynamicization and
  /// the passes included - to C#, compiled and called, give what node gives; and to JavaScript, a
  /// script the profile takes.
  /// </summary>
  [TestCaseSource(nameof(_texts))]
  [Category("Slow")]
  public void TheTranslation_GivesWhatNodeGives(string source, string function, object[] arguments, string[] node) {
    Assert.That(JavaScriptFrontend.Import("snippet.mjs", source).Module!.DynamicSemantics, Is.EqualTo("javascript"));
    var folder = Path.Combine(Path.GetTempPath(), "polypiler-jsvariant-" + Guid.NewGuid().ToString("N"));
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
      Assert.That(arguments.Select(argument => method.Invoke(null, [argument])), Is.EqualTo(node), text);
      var script = Translated("javascript");
      Assert.That(GeneratedJavaScript.Problems(script, JavaScriptProfile.Default), Is.Empty, script);
    } finally {
      Directory.Delete(folder, true);
    }
  }

  /// <summary>
  /// What a variant still cannot be: a value where JSDoc states an integer, a call with an effect
  /// whose value Number.isNaN reads without converting, and a place that a variant and a value no
  /// variant holds both reach (PLY1105), and a value of one kind both absent values reach, which an
  /// optional of the IR cannot tell apart yet (#2029); a function or an object in a place of a variant,
  /// whose typeof is out of #1989.
  /// </summary>
  [TestCase("/** @param {int32} a */ function k(a) { return a; } function f(n) { let x = 1; if (n > 1) x = 'a'; return k(x); }", "'a variant where int32 is expected' is not supported yet")]
  [TestCase("function g(n) { return n > 1; } export function f(n) { return Number.isNaN(g(n)); }", "'Number.isNaN of boolean with an effect' is not supported yet")]
  [TestCase("function f(n) { let x = new Uint8Array(1); x = n > 1 ? 1 : 'a'; return 1; }", "'x' holds both uint8[] and a variant")]
  [TestCase("function f(n) { let x = 1; if (n > 1) x = n > 2 ? null : n > 3 ? undefined : 'a'; return x; }", "'n > 2 ? null : n > 3 ? undefined : 'a'' holds both null and undefined")]
  [TestCase("function g() { return 1; } function f(n) { let x = 1; if (n > 1) x = 'a'; if (n > 2) x = g; return typeof x; }", "'x' holds both a variant and a function")]
  [TestCase("class C { } function f(n) { let x = 1; if (n > 1) x = 'a'; if (n > 2) x = new C(); return typeof x; }", "'x' holds both a variant and C")]
  public void WhatAVariantCannotBe_IsRefused(string source, string message)
    => Assert.That(JavaScriptFrontend.Import("snippet.mjs", source).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo(message));

  /// <summary>++ of a variant inside an expression yields the number from before and writes another: the IR has no expression for both yet.</summary>
  [Test]
  public void AStepOfAVariantInsideAnExpression_IsRefusedByName()
    => Assert.That(JavaScriptFrontend.Import("snippet.mjs", "function f(n) { let t = n > 1; return t++; }").Diagnostics.Select(diagnostic => diagnostic.Message),
      Is.EqualTo(new[] { "'a ++ or -- of a variant inside an expression' is not supported yet" }));

  [TestCaseSource(nameof(Cases))]
  public void TheFunction_GivesWhatNodeGives(string source, string function, object[] arguments, string[] node) {
    var result = JavaScriptFrontend.Import("snippet.mjs", source);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    Assert.That(arguments.Select(argument => Js(IrInterpreter.Call(result.Module!, function, [argument]))), Is.EqualTo(node));
  }

  /// <summary>The parameters of <see cref="OperatorsOnValuesOfAnyKind_AreJavaScripts"/>, as JSDoc states them.</summary>
  private const string Stated = "/** @param {int32} a @param {uint32} u @param {uint8} c @param {boolean} t @param {uint8[]} d */ function f(a, u, c, t, d) { ";

  /// <summary>
  /// Operators on a truth value or a string where JavaScript converts them, which no typed operator
  /// takes: the table computes them, as node does for <c>f(5, 7, 3, t, Uint8Array [1, 2])</c> with
  /// <c>t</c> true and false.
  /// </summary>
  [TestCase("return 'text' - a;", "NaN", "NaN")]
  [TestCase("return +t;", "1", "0")]
  [TestCase("return -t;", "-1", "0")]
  [TestCase("return ~t;", "-2", "-1")]
  [TestCase("return t | 0;", "1", "0")]
  [TestCase("return t ^ a;", "4", "5")]
  [TestCase("return a & t;", "1", "0")]
  [TestCase("return t << 1;", "2", "0")]
  [TestCase("return t >> 1;", "0", "0")]
  [TestCase("return a - t;", "4", "5")]
  [TestCase("return t * 2;", "2", "0")]
  [TestCase("return t % 2;", "1", "0")]
  [TestCase("return t / 2;", "0.5", "0")]
  [TestCase("return t != 1;", "false", "true")]
  [TestCase("return t <= 1;", "true", "true")]
  [TestCase("return t > 1;", "false", "false")]
  [TestCase("return t >= 1;", "true", "false")]
  [TestCase("return t >>> 0;", "1", "0")]
  [TestCase("return t ** 2;", "1", "0")]
  [TestCase("return t === a;", "false", "false")]
  [TestCase("return t == 1;", "true", "false")]
  [TestCase("return t < t;", "false", "false")]
  [TestCase("return t && a;", "5", "false")]
  [TestCase("return a || t;", "5", "5")]
  [TestCase("return t ? a : t;", "5", "false")]
  [TestCase("return Math.imul(t, a);", "5", "0")]
  [TestCase("const x = 'text' * 2; return 1;", "1", "1")]
  [TestCase("t **= 2; return a;", "5", "5")]
  [TestCase("d[0] = t; return a;", "5", "5")]
  public void OperatorsOnValuesOfAnyKind_AreJavaScripts(string body, string whenTrue, string whenFalse) {
    var result = JavaScriptFrontend.Import("snippet.js", Stated + body + " }");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    string Run(bool t) => Js(IrInterpreter.Call(result.Module!, "f", [5, 7u, (byte)3, t, new byte[] { 1, 2 }]));
    Assert.That((Run(true), Run(false)), Is.EqualTo((whenTrue, whenFalse)));
  }

  /// <summary>A value of the interpreter as JavaScript's <c>String</c> writes it.</summary>
  private static string Js(object? value) => value switch {
    null => "undefined",
    bool truth => truth ? "true" : "false",
    double number when number == 0 => "0",
    double number => double.IsNaN(number) ? "NaN" : number.ToString("R", CultureInfo.InvariantCulture),
    IrVariant { Tag: IrVariantTag.Undefined } => "undefined",
    IrVariant { Tag: IrVariantTag.Null } => "null",
    IrVariant variant => Js(variant.Value),
    _ => Convert.ToString(value, CultureInfo.InvariantCulture)!
  };

}
