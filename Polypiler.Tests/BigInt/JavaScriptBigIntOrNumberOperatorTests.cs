using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.BigInt;

/// <summary>
/// The operators JavaScript defines on a BigInt and on a Number alike, of a value that is either (#4394): the comparisons and equalities,
/// <c>++</c> and <c>--</c>, <c>indexOf</c> and <c>includes</c>, and an operator on two such values. Every expected value is what
/// node 24.22.2 gives for the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptBigIntOrNumberOperatorTests {

  /// <summary>A function of the module and what node gives for 0 to 3: the text it returns, or the error it throws.</summary>
  private sealed record Row(string Name, string Body, params string[] Node);

  /// <summary>The kinds of <c>v</c>, 5, and of <c>w</c>, 4: both a BigInt for 0, both a Number for 1, only <c>v</c> a BigInt for 2, only <c>w</c> for 3.</summary>
  private const string Values = "let v = 5; if (n === 0 || n === 2) v = 5n; let w = 4; if (n === 0 || n === 3) w = 4n; ";

  private const string Head = """
    class C {
      constructor(n) { this.v = 5; if (n === 0) this.v = 5n; this.w = n === 0 ? 4n : 4; this.a = [5, 5n]; this.reads = 0; }
      static s = 5;
      me() { this.reads++; return this; }
    }
    let g = 5;

    """;

  private static readonly Row[] _rows = [
    // == and != with a Number, a BigInt, a string, a truth value and an absent value, either order.
    new("EqualityOfANumber", "return `${v == 5},${5 == v},${v != 5},${v == 5.5},${v == 6}`;",
      "true,true,false,false,false", "true,true,false,false,false", "true,true,false,false,false", "true,true,false,false,false"),
    new("EqualityOfABigInt", "return `${v != 5n},${5n == v},${v == 6n},${v == 2n ** 70n}`;",
      "false,true,false,false", "false,true,false,false", "false,true,false,false", "false,true,false,false"),
    new("EqualityOfAString", "return `${v == \"5\"},${\" 5 \" == v},${v == \"5.0\"},${v == \"0x5\"},${v == \"\"},${v == \"x\"},${v != \"x\"}`;",
      "true,true,false,true,false,false,true", "true,true,true,true,false,false,true", "true,true,false,true,false,false,true", "true,true,true,true,false,false,true"),
    new("EqualityOfAStringThatRuns", "const s = n === 0 ? \"\" : n === 1 ? \"5\" : n === 2 ? \" 0b101\\n\" : \"-7\"; return `${v == s},${v != s},${v < s},${v <= s},${v > s},${v >= s},${s < v},${s == v}`;",
      "false,true,false,false,true,true,true,false", "true,false,false,true,false,true,false,true", "true,false,false,true,false,true,false,true", "false,true,false,false,true,true,true,false"),
    new("EqualityOfATruthValue", "const t = n > 1; let one = 1; if (n === 0) one = 1n; return `${v == true},${one == true},${false != one},${one == t},${t < v}`;",
      "false,true,true,false,true", "false,true,true,false,true", "false,true,true,true,true", "false,true,true,true,true"),
    new("EqualityOfAnAbsentValue", "return `${v == null},${v != undefined},${v === null}`;",
      "false,true,false", "false,true,false", "false,true,false", "false,true,false"),
    // The comparisons, either order, and the boundaries of the Number: a NaN, the infinities, a fraction just either side.
    new("OrderOfANumber", "return `${v < 5.5},${v <= 5},${v >= 6},${v > 4},${5.5 > v},${5 >= v},${6 <= v},${5 < v}`;",
      "true,true,false,true,true,true,false,false", "true,true,false,true,true,true,false,false", "true,true,false,true,true,true,false,false", "true,true,false,true,true,true,false,false"),
    new("OrderOfABigInt", "return `${v > 4n},${v < 5n},${v <= 5n},${4n < v},${6n >= v}`;",
      "true,false,true,true,true", "true,false,true,true,true", "true,false,true,true,true", "true,false,true,true,true"),
    new("OrderOfAString", "return `${v < \"6\"},${\"4\" < v},${v >= \"5.5\"},${v < \"x\"},${v >= \"x\"},${\"x\" <= v}`;",
      "true,true,false,false,false,false", "true,true,false,false,false,false", "true,true,false,false,false,false", "true,true,false,false,false,false"),
    new("OrderOfNaN", "return `${v < NaN},${v <= NaN},${v > NaN},${v >= NaN},${NaN < v},${NaN >= v},${v == NaN},${v != NaN}`;",
      "false,false,false,false,false,false,false,true", "false,false,false,false,false,false,false,true", "false,false,false,false,false,false,false,true", "false,false,false,false,false,false,false,true"),
    new("OrderOfTheInfinities", "return `${v < Infinity},${v > -Infinity},${v >= Infinity},${v <= -Infinity},${Infinity > v},${-Infinity > v},${v == Infinity},${v != -Infinity}`;",
      "true,true,false,false,true,false,false,true", "true,true,false,false,true,false,false,true", "true,true,false,false,true,false,false,true", "true,true,false,false,true,false,false,true"),
    new("OrderOfAFraction", "return `${v < 5.0000001},${v > 4.9999999},${v <= 4.9999999},${v >= 5.0000001},${v == 5.0000001}`;",
      "true,true,false,false,false", "true,true,false,false,false", "true,true,false,false,false", "true,true,false,false,false"),
    new("OrderOfANegative", "let x = -3; if (n === 0) x = -3n; return `${x < -2.5},${x > -3.5},${x <= -3.0000001},${-2.5 > x},${-3n == x}`;",
      "true,true,false,true,true", "true,true,false,true,true", "true,true,false,true,true", "true,true,false,true,true"),
    new("OrderPast2To53", "let x = 9007199254740992; if (n < 2) x = 9007199254740993n; return `${x == 9007199254740992},${x > 9007199254740992},${x < 9007199254740994},${x == 9007199254740993n},${x < 2n ** 200n},${x < 1e300},${x > -1e300}`;",
      "false,true,true,true,true,true,true", "false,true,true,true,true,true,true", "true,false,true,false,true,true,true", "true,false,true,false,true,true,true"),
    new("OrderOfTheLargest", "let x = Infinity; if (n === 0) x = 10n ** 400n; if (n === 1) x = -(10n ** 400n); if (n === 2) x = -Infinity; return `${x < Infinity},${x > -Infinity},${x == Infinity},${x >= 1.7976931348623157e308},${x < 10n ** 401n}`;",
      "true,true,false,true,true", "true,true,false,false,true", "true,false,false,false,true", "false,true,true,true,false"),
    new("OrderOfANumberThatRuns", "const x = n + 3.5; return `${v == x},${v < x},${v >= x},${x < v}`;",
      "false,false,true,true", "false,false,true,true", "false,true,false,false", "false,true,false,false"),
    new("ANaNInTheUnion", "let x = NaN; if (n === 0) x = 1n; const y = x; return `${x == y},${x != y},${x <= y},${x == 1n},${x != 1n},${1n >= x},${x === y},${x !== y}`;",
      "true,false,true,true,false,true,true,false", "false,true,false,false,true,false,false,true", "false,true,false,false,true,false,false,true", "false,true,false,false,true,false,false,true"),
    new("ANaNComparedWithItself", "let x = NaN; if (n === 0) x = 1n; return `${x === x},${x != x}`;",
      "true,false", "false,true", "false,true", "false,true"),
    new("TheZeros", "let x = -0; if (n === 0) x = 0n; return `${x == 0},${x == \"\"},${x == false},${x < 0},${x >= -0},${0n == x}`;",
      "true,true,true,false,true,true", "true,true,true,false,true,true", "true,true,true,false,true,true", "true,true,true,false,true,true"),
    new("TwoUnions", "const u = v; return `${w < v},${v == w},${v != w},${v >= w},${u <= v},${v === w},${v !== w},${v === u},${v == u}`;",
      "true,false,true,true,true,false,true,true,true", "true,false,true,true,true,false,true,true,true", "true,false,true,true,true,false,true,true,true", "true,false,true,true,true,false,true,true,true"),
    // Each operand is evaluated once, the left one first.
    new("OperandsInOrder", "let log = \"\"; const a = () => { log += \"a\"; return v; }; const b = () => { log += \"b\"; return w; }; const less = a() < b(); const equal = b() == 4; return `${less},${equal},${log}`;",
      "false,true,abb", "false,true,abb", "false,true,abb", "false,true,abb"),
    new("ALeftOperandWrittenByTheRight", "return `${v < (v = 9, 6)},${v == (v = 5, 9)},${v}`;",
      "true,true,5", "true,true,5", "true,true,5", "true,true,5"),
    new("AComputedNumber", "const six = () => { v = 9; return 6; }; return `${v < six()},${v}`;",
      "true,9", "true,9", "true,9", "true,9"),
    // ++ and --, prefix and postfix, as a statement and as a value: the kind is kept.
    new("Increment", "++v; return `${typeof v},${v}`;",
      "bigint,6", "number,6", "bigint,6", "number,6"),
    new("Decrement", "v--; return `${typeof v},${v}`;",
      "bigint,4", "number,4", "bigint,4", "number,4"),
    new("PostfixValue", "const o = v++; const p = v--; return `${typeof o},${o},${p},${v}`;",
      "bigint,5,6,5", "number,5,6,5", "bigint,5,6,5", "number,5,6,5"),
    new("PrefixValue", "const o = ++v; const p = --v; return `${typeof o},${o},${p},${v}`;",
      "bigint,6,5,5", "number,6,5,5", "bigint,6,5,5", "number,6,5,5"),
    new("StepPast64Bits", "let x = 2147483647; if (n === 0) x = 9223372036854775807n; x++; return `${typeof x},${x}`;",
      "bigint,9223372036854775808", "number,2147483648", "number,2147483648", "number,2147483648"),
    new("StepAtItsLimit", "let x = 9007199254740992; if (n === 0) x = 9007199254740992n; x++; return `${typeof x},${x}`;",
      "bigint,9007199254740993", "number,9007199254740992", "number,9007199254740992", "number,9007199254740992"),
    new("StepInALoop", "let s = 0; while (v < 10) { v++; s++; } do { s++; } while (v-- > w); return `${v},${s}`;",
      "3,12", "3,12", "3,12", "3,12"),
    new("StepOfAnElement", "const a = [5n, 5]; a[n & 1]++; const o = --a[1]; return `${typeof a[0]},${a[0]},${typeof a[1]},${a[1]},${o}`;",
      "bigint,6,number,4,4", "bigint,5,number,5,5", "bigint,6,number,4,4", "bigint,5,number,5,5"),
    new("StepOfAListElement", "const a = [5n, 5]; a.push(3); a[2]--; const o = a[n & 1]++; return `${a[0]},${a[1]},${a[2]},${o}`;",
      "6,5,2,5", "5,6,2,5", "6,5,2,5", "5,6,2,5"),
    // An operator on two such values: computed where both hold one kind, else the TypeError.
    new("Product", "return `${v * w},${typeof (v * w)}`;",
      "20,bigint", "20,number", "TypeError: Cannot mix BigInt and other types, use explicit conversions", "TypeError: Cannot mix BigInt and other types, use explicit conversions"),
    new("Arithmetic", "return `${v + v},${v - v},${v / v},${v % v},${v ** v},${v & v},${v | v},${v ^ v},${v << v},${v >> v}`;",
      "10,0,1,0,3125,5,5,0,160,0", "10,0,1,0,3125,5,5,0,160,0", "10,0,1,0,3125,5,5,0,160,0", "10,0,1,0,3125,5,5,0,160,0"),
    new("Difference", "return `${v - w}`;",
      "1", "1", "TypeError: Cannot mix BigInt and other types, use explicit conversions", "TypeError: Cannot mix BigInt and other types, use explicit conversions"),
    new("Quotient", "return `${v / w},${v % w}`;",
      "1,1", "1.25,1", "TypeError: Cannot mix BigInt and other types, use explicit conversions", "TypeError: Cannot mix BigInt and other types, use explicit conversions"),
    new("Shift", "return `${v << w},${v >> w}`;",
      "80,0", "80,0", "TypeError: Cannot mix BigInt and other types, use explicit conversions", "TypeError: Cannot mix BigInt and other types, use explicit conversions"),
    new("CompoundOfTwo", "v += w; return `${typeof v},${v}`;",
      "bigint,9", "number,9", "TypeError: Cannot mix BigInt and other types, use explicit conversions", "TypeError: Cannot mix BigInt and other types, use explicit conversions"),
    new("UnderToInt32", "return `${(v * w) | 0}`;",
      "TypeError: Cannot mix BigInt and other types, use explicit conversions", "20", "TypeError: Cannot mix BigInt and other types, use explicit conversions", "TypeError: Cannot mix BigInt and other types, use explicit conversions"),
    new("DivisionByZero", "let x = 1; if (n === 0) x = 1n; let y = 0.5; y = 0; if (n === 0) y = 0n; return `${x / y}`;",
      "RangeError", "Infinity", "Infinity", "Infinity"),
    new("NegativeExponent", "let x = 2; if (n === 0) x = 2n; let y = -1; if (n === 0) y = -1n; return `${x ** y}`;",
      "RangeError", "0.5", "0.5", "0.5"),
    // >>> has no BigInt.
    new("UnsignedShiftByABigInt", "return `${v >>> 1n}`;",
      "TypeError: BigInts have no unsigned right shift, use >> instead", "TypeError: Cannot mix BigInt and other types, use explicit conversions", "TypeError: BigInts have no unsigned right shift, use >> instead", "TypeError: Cannot mix BigInt and other types, use explicit conversions"),
    new("UnsignedShiftOfABigInt", "return `${1n >>> v}`;",
      "TypeError: BigInts have no unsigned right shift, use >> instead", "TypeError: Cannot mix BigInt and other types, use explicit conversions", "TypeError: BigInts have no unsigned right shift, use >> instead", "TypeError: Cannot mix BigInt and other types, use explicit conversions"),
    new("UnsignedShiftOfTwo", "return `${v >>> w}`;",
      "TypeError: BigInts have no unsigned right shift, use >> instead", "0", "TypeError: Cannot mix BigInt and other types, use explicit conversions", "TypeError: Cannot mix BigInt and other types, use explicit conversions"),
    new("UnsignedShiftByANumber", "return `${v >>> 1}`;",
      "TypeError: Cannot mix BigInt and other types, use explicit conversions", "2", "TypeError: Cannot mix BigInt and other types, use explicit conversions", "2"),
    // The searches: === for indexOf, SameValueZero for includes.
    new("SearchForAUnion", "return `${[5, 5n].indexOf(v)},${[5n].includes(v)},${[5].includes(v)},${[6, 5].indexOf(v)},${[6n, 7n].indexOf(v)}`;",
      "1,true,false,-1,-1", "0,false,true,1,-1", "1,true,false,-1,-1", "0,false,true,1,-1"),
    new("SearchOfAList", "const a = [5, 5n]; a.push(7n); return `${a.indexOf(v)},${a.indexOf(5n)},${a.indexOf(5)},${a.includes(7)},${a.includes(7n)},${a.includes(5.5)}`;",
      "1,1,0,false,true,false", "0,1,0,false,true,false", "1,1,0,false,true,false", "0,1,0,false,true,false"),
    new("SearchOfAListForAUnion", "const a = [6n]; a.push(5n); const b = [6]; b.push(5); return `${a.indexOf(v)},${a.includes(v)},${b.indexOf(v)},${b.includes(v)}`;",
      "1,true,-1,false", "-1,false,1,true", "1,true,-1,false", "-1,false,1,true"),
    new("SearchForANaN", "let x = NaN; if (n === 0) x = 1n; return `${[NaN, 1n].indexOf(x)},${[NaN, 1n].includes(x)},${[NaN].includes(x)},${[-0].includes(x)},${[0, 1n].includes(-0)}`;",
      "1,true,false,false,true", "-1,true,true,false,true", "-1,true,true,false,true", "-1,true,true,false,true"),
    // A field of a class.
    new("AField", "const c = new C(n); return `${c.v == 5},${c.v < 5.5},${6n > c.v},${c.v * c.v},${[5, 5n].indexOf(c.v)},${c.v === c.w},${c.v > c.w}`;",
      "true,true,true,25,1,false,true", "true,true,true,25,0,false,true", "true,true,true,25,0,false,true", "true,true,true,25,0,false,true"),
    new("AFieldStepped", "const c = new C(n); c.v++; const o = c.v--; const p = ++c.v; return `${typeof c.v},${c.v},${o},${p}`;",
      "bigint,6,6,6", "number,6,6,6", "number,6,6,6", "number,6,6,6"),
    new("AFieldOfAnArrayStepped", "const c = new C(n); c.a[n & 1]++; const o = c.a[1]--; return `${c.a[0]},${c.a[1]},${o}`;",
      "6,4,5", "5,5,6", "6,4,5", "5,5,6"),
    new("AFieldSteppedOnce", "const c = new C(n); c.me().v++; c.me().v--; return `${c.reads},${c.v}`;",
      "2,5", "2,5", "2,5", "2,5"),
    new("AStaticFieldStepped", "C.s = n === 0 ? 5n : 5; C.s++; const o = C.s++; return `${typeof C.s},${C.s},${o}`;",
      "bigint,7,6", "number,7,6", "number,7,6", "number,7,6"),
    new("AModuleVariableStepped", "g = n === 0 ? 5n : 5; g++; const o = --g; return `${typeof g},${g},${o},${g == 5}`;",
      "bigint,5,5,true", "number,5,5,true", "number,5,5,true", "number,5,5,true"),
    // ?: of the two kinds.
    new("AChoice", "const x = n === 0 ? 5n : 5; return `${typeof x},${x},${x == 5},${typeof (n === 0 ? 5n : 5)}`;",
      "bigint,5,true,bigint", "number,5,true,number", "number,5,true,number", "number,5,true,number"),
    new("AChoiceAsAnOperand", "return `${(n === 0 ? 5n : 5) * (n < 2 ? 2 : 3)}`;",
      "TypeError: Cannot mix BigInt and other types, use explicit conversions", "10", "15", "15")
  ];

  private static readonly string _source = Head + string.Concat(_rows.Select(row => $"export function {row.Name}(n) {{ {Values}{row.Body} }}\n"));

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("operators.mjs", source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static readonly Lazy<IrModule> _module = new(() => Imported(_source));

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.Compile(Translated("csharp"), false));

  /// <summary>One call at a time: the cases run side by side, and <c>g</c> and <c>C.s</c> are static fields of the one assembly they share (#4813).</summary>
  private static readonly Lock _calls = new();

  /// <summary>What the command writes, with every pass of the optimizer.</summary>
  private static string Translated(string target) {
    var folder = Path.Combine(Path.GetTempPath(), "polypiler-bigornumber-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try {
      var path = Path.Combine(folder, "operators.mjs");
      File.WriteAllText(path, _source);
      using var printed = new StringWriter();
      using var error = new StringWriter();
      var output = Path.Combine(folder, target);
      Assert.That(TranslateCommand.Run([path, "--from", "javascript", "--to", target, "--output", output], printed, error), Is.Zero, error.ToString());
      return File.ReadAllText(Directory.GetFiles(output).Single(file => Path.GetFileName(file) != "polypiler.manifest.json"));
    } finally {
      Directory.Delete(folder, true);
    }
  }

  private static IEnumerable<TestCaseData> Cases()
    => _rows.SelectMany(row => row.Node.Select((node, n) => new TestCaseData(row.Name, n, node).SetName($"{{m}}({row.Name}, {n})")));

  [TestCaseSource(nameof(Cases))]
  public void TheInterpreter_GivesNodesValue(string function, int n, string node) {
    string result;
    try {
      result = (string)IrInterpreter.Call(_module.Value, function, [(double)n])!;
    } catch (IrException exception) {
      result = node == "RangeError" ? node : "TypeError: " + exception.Message;
    }

    Assert.That(result, Is.EqualTo(node));
  }

  [TestCaseSource(nameof(Cases)), Category("Slow")]
  public void CSharp_GivesNodesValue(string function, int n, string node) {
    var method = _compiled.Value.Method(function);
    string result;
    try {
      lock (_calls)
        result = (string)method.Invoke(null, [(double)n])!;
    } catch (TargetInvocationException exception) {
      result = exception.InnerException is ArithmeticException ? "RangeError" : exception.InnerException is NullReferenceException thrown ? "TypeError: " + thrown.Message : exception.ToString();
    }

    Assert.That(result, Is.EqualTo(node));
  }

  [Test, Category("Slow")]
  public void JavaScript_IsAScriptItsProfileTakes()
    => Assert.That(GeneratedJavaScript.Problems(Translated("javascript"), JavaScriptProfile.Default), Is.Empty);

  /// <summary>Error paths: what stays refused is refused by name.</summary>
  [TestCase("return String(v < null);", "'< on bigint or number and null' is not supported yet")]
  [TestCase("return String(v == [5]);", "'== on bigint or number and int32[]' is not supported yet")]
  [TestCase("let s = '5'; if (n > 1) s = null; return String(v == s);", "'== on bigint or number and string or null' is not supported yet")]
  [TestCase("return String(['5'].includes(v));", "'includes of bigint or number in an array of string' is not supported yet")]
  [TestCase("const a = [5, 5n]; return String(a.indexOf('5'));", "'indexOf of string in an array of bigint or number' is not supported yet")]
  [TestCase("const a = [5, 5n]; return String(a.indexOf(v, 1));", "'a.indexOf of a list' is not supported yet")]
  [TestCase("const c = new P(n); c.p++; return String(c.p);", "'++ on bigint or number of the type float64|int64' is not supported yet")]
  [TestCase("const c = new P(n); return String(--c.p);", "'-- on bigint or number of the type float64|int64' is not supported yet")]
  [TestCase("const c = v; c++; return String(c);", "'an assignment to the constant c' is not supported yet")]
  public void WhatStaysOutside_IsRefusedByName(string body, string reason) {
    var imported = JavaScriptFrontend.Import("operators.mjs", $$"""
      class P { constructor(n) { this.v = n === 0 ? 5n : 5; } get p() { return this.v; } set p(x) { this.v = x; } }
      export function f(n) { {{Values}}{{body}} }
      """, null);

    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo(reason));
  }

  /// <summary>A comparison boxes no value: neither the union nor its members become a variant.</summary>
  [Test]
  public void AComparisonWithANumber_StaysOnTheTag() {
    var module = Imported($"export function f(n) {{ {Values}return v < 5.5 && v == w; }}");
    Assert.That(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Any(node => node.Type == IrType.Variant), Is.False);
  }

}
