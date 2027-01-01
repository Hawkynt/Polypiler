using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A helper that stores Numbers into a list of strings (#4159), as <c>OpCodes.ClearArray</c> does to the wheels of
/// classical/jefferson-wheel.js: the list is one Array wherever it is held, so a read before the clear gives the string and one after it
/// the Number, through every name of it. The expected values are node's, for the arguments 0, 1 and 2.
/// </summary>
[TestFixture]
public sealed class JavaScriptClearedListTests {

  private const string Clear = "function clear(arr) { for (let i = 0; i < arr.length; ++i) arr[i] = 0; }\n";

  /// <summary>The fixture of the issue: the length of a string of the list, then the clear.</summary>
  private const string Fixture = "/** @returns {int32} */\nexport function f(n) { const wheel = ['a', 'b', 'c']; const k = wheel[0].length; clear(wheel); return k + wheel.length; }";

  private const string Class = """
    class C { constructor() { this.w = ['x', 'yy']; } at(i) { return this.w[i]; } give() { return this.w; } wipe() { clear(this.w); } }

    """;

  private static ImportResult Imported(string source) {
    var imported = JavaScriptFrontend.Import("cleared.mjs", Clear + source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, () => string.Join("\n", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported;
  }

  /// <summary>Happy path: the read before the clear is a string, whose length is 1, so the result is the plain integer 4.</summary>
  [Test]
  public void TheFixture_ReadsTheStringBeforeTheClear()
    => Assert.That(IrInterpreter.Call(Imported(Fixture).Module!, "f", [0.0]), Is.EqualTo(4));

  /// <summary>Boundary: a list without elements is given nothing.</summary>
  [TestCase("export function f(n) { clear([]); return 7; }", 7)]
  [TestCase("/** @returns {int32} */\nexport function f(n) { const e = []; clear(e); return e.length; }", 0)]
  public void AnEmptyList_IsGivenNothing(string source, int node)
    => Assert.That(Convert.ToInt32(IrInterpreter.Call(Imported(source).Module!, "f", [0.0])), Is.EqualTo(node));

  /// <summary>
  /// Equivalence classes: a read after the clear and an addition to it, the clear that one path runs, another variable, a field, a result
  /// and a constructor's argument that hold the list, a loop whose passes read after the clear of the pass before, a closure that clears,
  /// a copy made before, a row, a constant of the file, <c>split</c>, lists of two kinds cleared, and a read outside the list.
  /// </summary>
  [TestCase("export function f(n) { const w = ['a', 'b']; clear(w); return typeof w[0] + w[0]; }", "number0", "number0", "number0", TestName = "ReadAfterTheClear")]
  [TestCase("export function f(n) { const w = ['a', 'b']; clear(w); return String(w[0] + 1) + typeof (w[0] + 1); }", "1number", "1number", "1number", TestName = "AdditionAfterTheClear")]
  [TestCase("export function f(n) { const w = ['a', 'b']; const s = w[0] + 1; clear(w); return s + w[0]; }", "a10", "a10", "a10", TestName = "AdditionBeforeTheClear")]
  [TestCase("export function f(n) { const w = ['a', 'b']; if (n) clear(w); return typeof w[0] + (w[1] === 0) + (w[1] === 'b') + w[1].length; }", "stringfalsetrue1", "numbertruefalseundefined", "numbertruefalseundefined", TestName = "ClearOnOnePath")]
  [TestCase("export function f(n) { const w = ['a', 'b']; const alias = w; if (n) clear(alias); return w[0] + typeof alias[1] + w[1]; }", "astringb", "0number0", "0number0", TestName = "ClearThroughAnotherVariable")]
  [TestCase("export function f(n) { const w = ['a', 'b']; let r = ''; for (let i = 0; i <= n; i++) { r += typeof w[0] + w[1]; clear(w); } return r; }", "stringb", "stringbnumber0", "stringbnumber0number0", TestName = "ReadOfTheNextPass")]
  [TestCase("export function f(n) { let r = ''; for (let i = 0; i <= n; i++) { const v = ['ab', 'cd']; r += v[0].length; clear(v); r += v[1]; } return r; }", "20", "2020", "202020", TestName = "ListOfEachPass")]
  [TestCase("export function f(n) { const w = ['q', 'r']; const g = () => clear(w); const a = w[0]; g(); return a + typeof w[0]; }", "qnumber", "qnumber", "qnumber", TestName = "ClearInAClosure")]
  [TestCase("export function f(n) { const w = ['q', 'r']; const s = w.slice(0); if (n) clear(w); return s[0] + typeof w[0] + s.length; }", "qstring2", "qnumber2", "qnumber2", TestName = "CopyMadeBefore")]
  [TestCase("export function f(n) { const w = ['q', 'r']; if (n) clear(w); return [...w, 's'].length + typeof [...w][0]; }", "3string", "3number", "3number", TestName = "SpreadOfTheList")]
  [TestCase("export function f(n) { const w = [['q'], ['r']]; if (n) clear(w[1]); return w[0][0] + w[1][0] + typeof w[1][0]; }", "qrstring", "q0number", "q0number", TestName = "ClearOfARow")]
  [TestCase("export function f(n) { const w = 'a,b'.split(','); if (n) clear(w); return typeof w[0] + w[1]; }", "stringb", "number0", "number0", TestName = "ListSplitMakes")]
  [TestCase("export function f(n) { const w = ['q', 'r']; const b = w[n]; clear(w); return 'x' + (b === undefined ? 'u' : b) + w[0]; }", "xq0", "xr0", "xu0", TestName = "ReadAtTheLengthBeforeTheClear")]
  [TestCase("export function f(n) { const w = ['q', 'r']; const b = [1, 2, 3]; if (n) { clear(b); clear(w); } return w[0] + String(b[0] + b[2]); }", "q4", "00", "00", TestName = "NumbersAndStringsCleared")]
  [TestCase("export function f(n) { let w = ['q', 'r']; if (n) clear(w); w = ['z']; return w[0] + typeof w[0]; }", "zstring", "zstring", "zstring", TestName = "ListAssignedAnewAfterTheClear")]
  [TestCase("function first(a) { return a[0]; }\nexport function f(n) { const w = ['q']; const k = first(w); if (n) clear(w); return k + first(w) + typeof first(w); }", "qqstring", "q0number", "q0number", TestName = "ReadInAnotherFunction")]
  [TestCase("function inner(a) { clear(a); }\nexport function f(n) { const w = ['a', 'b']; const k = w[1].length + 1; if (n) inner(w); return k + typeof w[0] + w[1]; }", "2stringb", "2number0", "2number0", TestName = "ClearTwoCallsDeep")]
  [TestCase("function mk() { const a = ['q']; return a; }\nexport function f(n) { const w = mk(); if (n) clear(w); return typeof w[0] + mk()[0]; }", "stringq", "numberq", "numberq", TestName = "ListAFunctionReturns")]
  [TestCase("const T = ['q', 'r'];\nexport function f(n) { if (n === 2) clear(T); const r = typeof T[0] + T[1]; T[0] = 'q'; T[1] = 'r'; return r; }", "stringr", "stringr", "number0", TestName = "ConstantOfTheFile")]
  [TestCase(Class + "export function f(n) { const c = new C(); const r = c.at(1); if (n) c.wipe(); return r + typeof c.at(0) + c.at(1); }", "yystringyy", "yynumber0", "yynumber0", TestName = "FieldTheClassClears")]
  [TestCase(Class + "export function f(n) { const c = new C(); const w = c.w; if (n) clear(w); return typeof c.w[0] + c.w[1]; }", "stringyy", "number0", "number0", TestName = "FieldClearedThroughAVariable")]
  [TestCase(Class + "export function f(n) { const c = new C(); if (n) clear(c.give()); return typeof c.at(0) + c.at(1); }", "stringyy", "number0", "number0", TestName = "FieldClearedThroughAResult")]
  [TestCase("class D { constructor(w) { this.w = w; } wipe() { clear(this.w); } }\nexport function f(n) { const w = ['a', 'b']; const d = new D(w); if (n) d.wipe(); return typeof w[0] + w[1] + d.w[0]; }", "stringba", "number00", "number00", TestName = "FieldOfTheCallersList")]
  [Category("Slow")]
  public void AReadGivesWhatTheListHoldsThen(string source, string first, string second, string third) {
    string[] node = [first, second, third];
    Assert.That(Enumerable.Range(0, 3).Select(n => IrInterpreter.Call(Imported(source).Module!, "f", [(double)n])), Is.EqualTo(node), "interpreted");
    var folder = Path.Combine(Path.GetTempPath(), "polypiler-jsclearedlist-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try {
      var path = Path.Combine(folder, "cleared.mjs");
      File.WriteAllText(path, Clear + source);
      using var printed = new StringWriter();
      using var error = new StringWriter();
      var output = Path.Combine(folder, "out");
      Assert.That(TranslateCommand.Run([path, "--from", "javascript", "--to", "csharp", "--output", output], printed, error), Is.Zero, error.ToString());
      var text = File.ReadAllText(Path.Combine(output, "cleared.cs"));
      var method = GeneratedCSharp.Compile(text, false).Method("f");
      Assert.That(Enumerable.Range(0, 3).Select(n => method.Invoke(null, [Convert.ChangeType(n, method.GetParameters()[0].ParameterType)])), Is.EqualTo(node), text);
    } finally {
      Directory.Delete(folder, true);
    }
  }

  /// <summary>
  /// Error paths: the list where JSDoc states strings, which the clear makes untrue, what a list of variants cannot do yet, and a list an
  /// object literal holds are refused by name, never read as strings.
  /// </summary>
  [TestCase("/** @param {string[]} a @returns {string} */\nfunction first(a) { return a[0]; }\nexport function f(n) { const w = ['q']; if (n) clear(w); return first(w); }", "any value[] where string[] is expected")]
  [TestCase("export function f(n) { const w = ['q', 'r']; if (n) clear(w); return w.join('-'); }", "a call of w.join")]
  [TestCase("export function f(n) { const w = ['q', 'r']; if (n) clear(w); return w.indexOf('r'); }", "indexOf of a list of variants")]
  [TestCase("export function f(n) { const w = ['q', 'r']; const o = { w }; if (n) clear(w); return typeof o.w[0]; }", "an object literal with a any value[] value")]
  public void WhatCannotHoldBothKinds_IsRefusedByName(string source, string message) {
    var imported = JavaScriptFrontend.Import("cleared.mjs", Clear + source);
    Assert.That(imported.Module, Is.Null);
    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo($"'{message}' is not supported yet"));
  }

}
