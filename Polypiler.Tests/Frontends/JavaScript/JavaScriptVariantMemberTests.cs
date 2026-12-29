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
