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
/// Members of a variant (#4185): an indexed read, <c>length</c> and the methods of a string on a value that is a string or another
/// kind, dispatched on the kind as node does - on the string as on any string, on a Number or a Boolean an indexed read and
/// <c>length</c> <c>undefined</c> and a method a String has but the value has not the TypeError, on <c>undefined</c> the TypeError
/// of every read. Each row gives what node gives with <c>'ABC'</c>, <c>12.5</c>, <c>true</c> and <c>undefined</c> in the place.
/// </summary>
[TestFixture]
public sealed class JavaScriptVariantMemberTests {

  /// <summary>The function of a row: the text of the expression on the value of each kind, or the name of what it throws.</summary>
  private static string Source(string expression)
    => "export function f(n) { const v = n === 0 ? 'ABC' : n === 1 ? 12.5 : n === 2 ? true : undefined; "
      + $"try {{ return String({expression}); }} catch (e) {{ return e instanceof TypeError ? 'TypeError' : 'other'; }} }}";

  /// <summary>The fixture of the issue: an indexed read, the length and indexOf of a string or a Number.</summary>
  private const string Member = "/** @param {int32} n @returns {string} */\nexport function member(n) {\n  const v = n === 0 ? 'ABC' : 0;\n"
    + "  const s = String(v[1]) + ',' + String(v.length);\n"
    + "  try { return s + ',' + v.indexOf('C'); } catch (e) { return s + ',' + (e instanceof TypeError ? 'TypeError' : 'other'); }\n}";

  // An indexed read: the code unit inside the string, undefined outside it and of a Number or a Boolean; length likewise.
  [TestCase("v[1]", new[] { "B", "undefined", "undefined", "TypeError" })]
  [TestCase("v[2]", new[] { "C", "undefined", "undefined", "TypeError" })]
  [TestCase("v[3]", new[] { "undefined", "undefined", "undefined", "TypeError" })]
  [TestCase("v[-1]", new[] { "undefined", "undefined", "undefined", "TypeError" })]
  [TestCase("v[n]", new[] { "A", "undefined", "undefined", "TypeError" })]
  [TestCase("v[n + 0.5]", new[] { "undefined", "undefined", "undefined", "TypeError" })]
  [TestCase("v[NaN]", new[] { "undefined", "undefined", "undefined", "TypeError" })]
  [TestCase("v[-0]", new[] { "A", "undefined", "undefined", "TypeError" })]
  [TestCase("v[4294967296]", new[] { "undefined", "undefined", "undefined", "TypeError" })]
  [TestCase("v[v.length - 1]", new[] { "C", "undefined", "undefined", "TypeError" })]
  [TestCase("v.length", new[] { "3", "undefined", "undefined", "TypeError" })]
  [TestCase("v.length + 1", new[] { "4", "NaN", "NaN", "TypeError" })]
  [TestCase("v.indexOf(\"C\")", new[] { "2", "TypeError", "TypeError", "TypeError" })]
  [TestCase("v.indexOf(\"Z\")", new[] { "-1", "TypeError", "TypeError", "TypeError" })]
  [TestCase("v.charCodeAt(0)", new[] { "65", "TypeError", "TypeError", "TypeError" })]
  [TestCase("v.charAt(1)", new[] { "B", "TypeError", "TypeError", "TypeError" })]
  [TestCase("v.slice(1)", new[] { "BC", "TypeError", "TypeError", "TypeError" })]
  [TestCase("v.substring(0, 2)", new[] { "AB", "TypeError", "TypeError", "TypeError" })]
  [TestCase("v.toUpperCase()", new[] { "ABC", "TypeError", "TypeError", "TypeError" })]
  [TestCase("v.startsWith(\"A\")", new[] { "true", "TypeError", "TypeError", "TypeError" })]
  [TestCase("v.includes(\"B\")", new[] { "true", "TypeError", "TypeError", "TypeError" })]
  [TestCase("v.split(\"B\").length", new[] { "2", "TypeError", "TypeError", "TypeError" })]
  [TestCase("v.toString()", new[] { "ABC", "12.5", "true", "TypeError" })]
  [TestCase("v.trim()", new[] { "ABC", "TypeError", "TypeError", "TypeError" })]
  [TestCase("v.codePointAt(1)", new[] { "66", "TypeError", "TypeError", "TypeError" })]
  [TestCase("v.lastIndexOf(\"B\")", new[] { "1", "TypeError", "TypeError", "TypeError" })]
  [TestCase("v.padStart(5, \"-\")", new[] { "--ABC", "TypeError", "TypeError", "TypeError" })]
  [TestCase("v.repeat(2)", new[] { "ABCABC", "TypeError", "TypeError", "TypeError" })]
  public void AMemberOfAVariant_GivesNodesValue(string expression, string[] node) {
    var result = JavaScriptFrontend.Import("snippet.mjs", Source(expression));
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    Assert.That(new[] { 0.0, 1.0, 2.0, 3.0 }.Select(n => Convert.ToString(IrInterpreter.Call(result.Module!, "f", [n]), CultureInfo.InvariantCulture)), Is.EqualTo(node));
  }

  /// <summary>Scenarios of the issue: the string side and the number side, as node gives them.</summary>
  [Test]
  public void TheFixture_GivesNodesValue() {
    var result = JavaScriptFrontend.Import("v2.mjs", Member);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    Assert.That(new[] { 0, 1 }.Select(n => IrInterpreter.Call(result.Module!, "member", [n])), Is.EqualTo(new[] { "B,3,2", "undefined,undefined,TypeError" }));
  }

  /// <summary>An Array whose elements a string and a Number reach holds variants, whose members are what node gives (#4185).</summary>
  [Test]
  public void TheElementsOfAnArrayOfBothKinds_HaveTheirMembers() {
    var result = JavaScriptFrontend.Import("l.mjs", """
      export function f(n) { const a = new Array(3); a[0] = 'AB'; a[1] = 7; a[2] = n; return String(a[0]) + ',' + String(a[1]) + ',' + String(a[0].length) + ',' + String(a[1] + 1) + ',' + a.length; }
      export function g(n) { const w = ['ABC', 'DEF']; const s = w[1][n]; for (let i = 0; i < w.length; ++i) w[i] = 0; return s + ',' + String(w[0]) + ',' + String(w[1].length); }
      """);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    Assert.That(IrInterpreter.Call(result.Module!, "f", [5.0]), Is.EqualTo("AB,7,2,8,3"));
    Assert.That(new[] { 0.0, 2.0 }.Select(n => IrInterpreter.Call(result.Module!, "g", [n])), Is.EqualTo(new[] { "D,0,undefined", "F,0,undefined" }));
  }

  /// <summary>Lists of variants read inside and outside, after a push, a shorter length and a longer one.</summary>
  private const string ListReads = """
    export function f(n) { const a = ['x']; a.push(n); a.push('y'); const at = a.length; return String(a[at]) + ',' + String(a[at + 1]) + ',' + String(a[-1]) + ',' + String(a[1]) + ',' + String(a[at - 1]); }
    export function h(n) { const a = ['x']; a.push(n); a.push('y'); a.length = 1; return String(a[1]) + ',' + String(a[0]) + ',' + a.length; }
    export function k(n) { const a = ['x']; a.push(n); a.length = 4; return String(a[3]) + ',' + String(a[1]) + ',' + a.length + ',' + String(a[4]); }
    """;

  /// <summary>
  /// Boundaries: a list of variants read at its length, one past it and at -1, after a push, after shrinking its length and after
  /// growing it, reads the undefined node reads there; a read inside reads the element (#4185).
  /// </summary>
  [TestCase("f", "undefined,undefined,undefined,5,y")]
  [TestCase("h", "undefined,x,1")]
  [TestCase("k", "undefined,5,4,undefined")]
  public void AListOfVariantsReadOutside_ReadsUndefined(string function, string node) {
    var result = JavaScriptFrontend.Import("g.mjs", ListReads);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    Assert.That(IrInterpreter.Call(result.Module!, function, [5.0]), Is.EqualTo(node));
  }

  /// <summary>A hole of <c>new Array(n)</c> whose elements are variants reads <c>undefined</c>, as node reads it, until something is stored there (#4185).</summary>
  [TestCase("const a = new Array(3); a[0] = 'a'; a[1] = n; return String(a[2]) + a[0] + a[1] + typeof a[2] + (a[2] === undefined);", "undefineda5undefinedtrue")]
  [TestCase("const a = new Array(3); a[0] = 'a'; a[1] = n; let s = ''; for (const x of a) s += x; return s;", "a5undefined")]
  [TestCase("const a = new Array(1); if (n < 5) { a[0] = 'a'; a[0] = 1; } return String(a[0]) + a.length;", "undefined1")]
  public void AHoleOfVariants_ReadsUndefined(string body, string node) {
    var result = JavaScriptFrontend.Import("h.mjs", $"export function f(n) {{ {body} }}");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    Assert.That(IrInterpreter.Call(result.Module!, "f", [5.0]), Is.EqualTo(node));
  }

  /// <summary>
  /// Error paths: what compares or steps the elements as they are written - a pair, a boxed value - is refused by name, not answered wrong;
  /// a step of an element of a list as a statement makes the Number ToNumber gives, but for one that may be a BigInt.
  /// </summary>
  [TestCase("const a = ['a', n]; return a.indexOf(1);", "indexOf of a list of variants")]
  [TestCase("const a = ['a', n]; return a.includes('a');", "includes of a list of variants")]
  [TestCase("const a = new Array(n - 5); a[n] = 'a'; a[n + 1] = 1; return a.length;", "new Array of a length where a list of any value is expected")]
  [TestCase("const a = ['a', n]; a[1]++; return a.length;", "a ++ or -- of an element of an Array of variants")]
  [TestCase("const a = ['a']; a.push(n); const x = a[1]++; return x;", "a ++ or -- of an element of an Array of variants")]
  [TestCase("const a = ['a', 5n]; a.push(n); a[1]++; return a.length;", "a ++ or -- of a variant that may hold a BigInt")]
  public void WhatTheElementsCannotDo_IsRefusedByName(string body, string message)
    => Assert.That(JavaScriptFrontend.Import("r.mjs", $"export function f(n) {{ {body} }}").Diagnostics.Select(diagnostic => diagnostic.Message), Is.EqualTo(new[] { $"'{message}' is not supported yet" }));

  /// <summary>A step of an element of a list of variants as a statement: the Number ToNumber makes of the element, one more (#4185).</summary>
  [Test]
  public void AStepOfAnElementOfAList_IsTheNumberNodeGives() {
    var result = JavaScriptFrontend.Import("s.mjs", "export function f(n) { const a = ['a']; a.push(n); a[1]++; a[0]--; return String(a[1]) + a[0]; }");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    Assert.That(IrInterpreter.Call(result.Module!, "f", [5.0]), Is.EqualTo("6NaN"));
  }

  /// <summary>The JavaScript written keeps variants in an Array, never in a typed array, which would make each a NaN: slice, concat and a spread copy them.</summary>
  [TestCase("const a = ['a', n, 'c']; const b = a.slice(1); b[0] = 'z'; return String(b[0]) + b.length + a[1];")]
  [TestCase("const a = ['a', n]; const b = a.concat(['q']); return String(b[2]) + b.length;")]
  [TestCase("const a = ['a', n]; const b = [...a, 'k']; return b.length + String(b[1]) + b[2];")]
  public void ACopyOfVariants_StaysAnArrayInJavaScript(string body) {
    var folder = Path.Combine(Path.GetTempPath(), "polypiler-jsvariantcopy-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try {
      var path = Path.Combine(folder, "c.mjs");
      File.WriteAllText(path, $"export function f(n) {{ {body} }}");
      using var printed = new StringWriter();
      using var error = new StringWriter();
      Assert.That(TranslateCommand.Run([path, "--from", "javascript", "--to", "javascript", "--output", Path.Combine(folder, "out")], printed, error), Is.Zero, error.ToString());
      Assert.That(File.ReadAllText(Path.Combine(folder, "out", "c.mjs")), Does.Not.Contain("new Float64Array"));
    } finally {
      Directory.Delete(folder, true);
    }
  }

  /// <summary>Error path: an Array a callee stores a Number into, whose caller gave it strings, is its caller's, so it is refused by name as before.</summary>
  [Test]
  public void AnArrayParameterOfBothKinds_IsRefusedByName() {
    var result = JavaScriptFrontend.Import("l.mjs", """
      function clear(x) { for (let i = 0; i < x.length; ++i) x[i] = 0; }
      export function g() { const w = ['ABC', 'DEF']; clear(w); return String(w[0]); }
      """);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Has.Some.EqualTo((JavaScriptFrontend.MixedKinds, "the elements of 'x' hold both string and number")));
  }

  /// <summary>The fixture and a row of each class, translated by the command to C#, compiled and called, give what node gives; and to JavaScript, a script the profile takes.</summary>
  [TestCase("v2.mjs", "member", new[] { "B,3,2", "undefined,undefined,TypeError" })]
  [TestCase("v[3]", "f", new[] { "undefined", "undefined", "undefined", "TypeError" })]
  [TestCase("v.length + 1", "f", new[] { "4", "NaN", "NaN", "TypeError" })]
  [TestCase("v.slice(1)", "f", new[] { "BC", "TypeError", "TypeError", "TypeError" })]
  [TestCase("v.toString()", "f", new[] { "ABC", "12.5", "true", "TypeError" })]
  [TestCase("g.mjs", "f", new[] { "undefined,undefined,undefined,0,y", "undefined,undefined,undefined,1,y" })]
  [TestCase("g.mjs", "k", new[] { "undefined,0,4,undefined", "undefined,1,4,undefined" })]
  [Category("Slow")]
  public void TheTranslation_GivesWhatNodeGives(string row, string function, string[] node) {
    var source = row switch { "v2.mjs" => Member, "g.mjs" => ListReads, _ => Source(row) };
    var folder = Path.Combine(Path.GetTempPath(), "polypiler-jsvariantmember-" + Guid.NewGuid().ToString("N"));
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
      var integer = method.GetParameters()[0].ParameterType == typeof(int);
      Assert.That(Enumerable.Range(0, node.Length).Select(n => method.Invoke(null, [integer ? n : (object)(double)n])), Is.EqualTo(node), text);
      var script = Translated("javascript");
      Assert.That(GeneratedJavaScript.Problems(script, JavaScriptProfile.Default), Is.Empty, script);
    } finally {
      Directory.Delete(folder, true);
    }
  }

  /// <summary>A member neither a string nor a Number has, and a method of a variant whose argument has an effect, which the side that throws would skip, are refused by name.</summary>
  [TestCase("v.push(1)", "'a call of v.push' is not supported yet")]
  [TestCase("v.indexOf(g())", "'a method of a variant with an argument that has an effect' is not supported yet")]
  public void WhatTheDispatchCannotExpress_IsRefusedByName(string expression, string message)
    => Assert.That(JavaScriptFrontend.Import("snippet.mjs", "function g() { return 'C'; }\n" + Source(expression)).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo(message));

}
