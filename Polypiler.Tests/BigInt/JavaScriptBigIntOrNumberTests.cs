using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.BigInt;

/// <summary>
/// An Array of BigInts that a helper clears with the Number 0 (#3015), as <c>OpCodes.ClearArray</c> clears the state of
/// <c>hash/whirlpool.js</c>: its elements are the union of a BigInt and a Number. A BigInt operation on an element takes the
/// BigInt and throws node's TypeError on the Number; <c>typeof</c>, <c>String</c>, <c>Number</c> and <c>===</c> are exact for
/// both. The expected values are node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptBigIntOrNumberTests {

  private const string Source = """
    const Ops = {
      /**
       * @template T
       * @param {T[]} arr
       */
      ClearArray: function(arr) {
        for (let i = 0; i < arr.length; ++i)
          arr[i] = 0;
      },
      /**
       * @template T
       * @param {T[]} arr
       * @param {int32} n
       */
      ClearSome: function(arr, n) {
        for (let i = 0; i < n && i < arr.length; ++i)
          arr[i] = 0;
      },
      /**
       * @param {BigInt} a
       * @param {BigInt} b
       * @returns {BigInt}
       */
      XorN: function(a, b) { return a ^ b; }
    };
    class H {
      /** @param {int32} n */
      constructor(n) { this.state = new Array(n); this.reset(); }
      reset() { for (let i = 0; i < this.state.length; ++i) this.state[i] = BigInt(i + 1) * 3n; }
      /** @param {BigInt} x */
      step(x) { for (let i = 0; i < this.state.length; ++i) this.state[i] = Ops.XorN(this.state[i], x); }
      /** @returns {string} */
      show() { let s = ""; for (let i = 0; i < this.state.length; ++i) s += typeof this.state[i] + ":" + String(this.state[i]) + ";"; return s; }
      clear() { Ops.ClearArray(this.state); }
      /** @param {int32} k */
      clearSome(k) { Ops.ClearSome(this.state, k); }
    }
    /** @param {int32} n @param {int32} k @returns {string} */
    export function cleared(n, k) { const h = new H(n); h.step(5n); h.clearSome(k); return h.show(); }
    /** @param {int32} n @returns {string} */
    export function reinitialised(n) { const h = new H(n); h.step(5n); h.clear(); h.reset(); h.step(1n); return h.show(); }
    /** @param {int32} n @returns {string} */
    export function stepAfterClear(n) { const h = new H(n); h.clear(); h.step(1n); return h.show(); }
    /** @param {int32} k @returns {string} */
    export function reads(k) { const h = new H(4); h.clearSome(k); const x = h.state[2]; return typeof x + "," + String(x) + "," + Number(x) + "," + (x === 0) + "," + (x === 9n); }
    /** @param {int32} k @returns {string} */
    export function local(k) { const a = [1n, 2n, 3n]; Ops.ClearSome(a, k); return String(a[0]) + "," + String(a[2]); }
    """;

  /// <summary>The tag asked by a test, by <c>!==</c> and <c>===</c> either way round, by <c>Number</c>, by concatenation; an operator on a Number; a wider union.</summary>
  private const string More = """
    const Ops = {
      /**
       * @template T
       * @param {T[]} arr
       * @param {int32} n
       */
      ClearSome: function(arr, n) {
        for (let i = 0; i < n && i < arr.length; ++i)
          arr[i] = 0;
      }
    };
    /** @param {int32} k @returns {string} */
    export function truth(k) { const a = [0n, 2n, 3n]; Ops.ClearSome(a, k); let s = ""; for (let i = 0; i < 3; ++i) s += a[i] ? "t" : "f"; return s; }
    /** @param {int32} k @returns {string} */
    export function unequal(k) { const a = [5n, 5n]; Ops.ClearSome(a, k); return String(a[0] !== 5n) + String(a[0] !== 0) + String(a[1] === 5n) + String(0 === a[0]); }
    /** @param {int32} k @returns {number} */
    export function asNumber(k) { const a = [7n, 8n]; Ops.ClearSome(a, k); return Number(a[0]) + Number(a[1]); }
    /** @param {int32} k @returns {string} */
    export function numberSide(k) { const a = [7n, 8n]; Ops.ClearSome(a, k); return String(a[0] + 1); }
    /** @param {int32} k @returns {string} */
    export function wider(k) { const a = [3n]; Ops.ClearSome(a, k); let x = a[0]; if (k > 5) x = 0.5; return typeof x + String(x); }
    /** @param {int32} k @returns {string} */
    export function joined(k) { const a = [3n, 4n]; Ops.ClearSome(a, k); return a[0] + "x" + a[1]; }
    """;

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("either.mjs", source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static readonly Lazy<IrModule> _module = new(() => Imported(Source));

  private static readonly Lazy<IrModule> _more = new(() => Imported(More));

  private static readonly Lazy<GeneratedCSharp> _compiledMore = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(_more.Value, CSharpProfile.Default)[0].Content, false));

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(_module.Value, CSharpProfile.Default)[0].Content, false));

  private static IEnumerable<IrExpr> Nodes(IrModule module) => module.Functions.SelectMany(function => IrTree.Nodes(function.Body));

  /// <summary>The message of node's TypeError of a BigInt beside a Number.</summary>
  private const string Mixed = "Cannot mix BigInt and other types, use explicit conversions";

  /// <summary>What node answers to each call; <see langword="null"/> where node throws its TypeError.</summary>
  private static IEnumerable<TestCaseData> Answers() {
    (string, object[], string?)[] answers = [
      // Happy path and boundaries: no element, one, four; none cleared, some, all, a count past the end.
      ("cleared", [0, 0], ""), ("cleared", [1, 0], "bigint:6;"), ("cleared", [1, 1], "number:0;"),
      ("cleared", [4, 2], "number:0;number:0;bigint:12;bigint:9;"), ("cleared", [4, 4], "number:0;number:0;number:0;number:0;"), ("cleared", [4, 9], "number:0;number:0;number:0;number:0;"),
      // A state cleared, then set again before its next use, as whirlpool's is.
      ("reinitialised", [0], ""), ("reinitialised", [1], "bigint:2;"), ("reinitialised", [4], "bigint:2;bigint:7;bigint:8;bigint:13;"),
      // Error path: a BigInt operation on a cleared element.
      ("stepAfterClear", [0], ""), ("stepAfterClear", [1], null), ("stepAfterClear", [4], null),
      // A Number read and a BigInt read of an element, cleared and not.
      ("reads", [0], "bigint,9,9,false,true"), ("reads", [2], "bigint,9,9,false,true"), ("reads", [3], "number,0,0,true,false"),
      // An Array a local holds and a parameter reaches.
      ("local", [0], "1,3"), ("local", [1], "0,3"), ("local", [3], "0,0")
    ];
    foreach (var (function, arguments, node) in answers)
      yield return new TestCaseData(function, arguments, node).SetName($"{function}({string.Join(", ", arguments)})");
  }

  /// <summary>What node answers to each call of <see cref="More"/>, for no element cleared, some, all and a count past the end; <see langword="null"/> where node throws its TypeError.</summary>
  private static IEnumerable<TestCaseData> MoreAnswers() {
    (string, object, object?[])[] answers = [
      ("truth", "", ["ftt", "ftt", "fft", "fff", "fff"]),
      ("unequal", "", ["falsetruetruefalse", "truefalsetruetrue", "truefalsefalsetrue", "truefalsefalsetrue", "truefalsefalsetrue"]),
      ("asNumber", 0.0, [15.0, 8.0, 0.0, 0.0, 0.0]),
      ("numberSide", "", [null, "1", "1", "1", "1"]),
      ("wider", "", ["bigint3", "number0", "number0", "number0", "number0.5"]),
      ("joined", "", ["3x4", "0x4", "0x0", "0x0", "0x0"])
    ];
    int[] counts = [0, 1, 2, 3, 9];
    foreach (var (function, _, results) in answers)
      for (var index = 0; index < counts.Length; ++index)
        yield return new TestCaseData(function, counts[index], results[index]).SetName($"{function}({counts[index]})");
  }

  [TestCaseSource(nameof(MoreAnswers))]
  public void TheInterpreter_AnswersAsNodeDoes_WhereTheTagIsAsked(string function, int count, object? node) {
    if (node is null)
      Assert.That(() => IrInterpreter.Call(_more.Value, function, [count]), Throws.InstanceOf<IrException>().With.Message.EqualTo(Mixed));
    else
      Assert.That(IrInterpreter.Call(_more.Value, function, [count]), Is.EqualTo(node));
  }

  [TestCaseSource(nameof(MoreAnswers)), Category("Slow")]
  public void CSharp_AnswersAsNodeDoes_WhereTheTagIsAsked(string function, int count, object? node) {
    var method = _compiledMore.Value.Method(function);
    if (node is null)
      Assert.That(() => method.Invoke(null, [count]), Throws.InstanceOf<TargetInvocationException>().With.InnerException.Message.EqualTo(Mixed));
    else
      Assert.That(method.Invoke(null, [count]), Is.EqualTo(node));
  }

  /// <summary>Error paths: what has no single reading on a BigInt or a Number is refused by name.</summary>
  [TestCase("return String(a[0] == 0);", "== on bigint or number and")]
  [TestCase("return String(a[0] != 0n);", "!= on bigint or number and")]
  [TestCase("return String(a[0] === \"0\");", "=== on bigint or number and string")]
  [TestCase("return String(a[0] === Ops.Seven());", "=== of a bigint or number and a value that is computed")]
  [TestCase("return Ops.Text(a[0]);", "bigint or number where string is expected")]
  [TestCase("let x = a[0]; if (k > 1) x = \"s\"; return String(x);", "'x' holds both bigint and string")]
  [TestCase("return String(a[0] < 5);", "'< on bigint or number and number' is not supported yet")]
  [TestCase("return String(2n <= a[0]);", "'<= on bigint and bigint or number' is not supported yet")]
  [TestCase("return String(a[0] > 5n);", "'> on bigint or number and bigint' is not supported yet")]
  [TestCase("return String(k >= a[0]);", "'>= on number and bigint or number' is not supported yet")]
  [TestCase("return String(a.indexOf(2n));", "'indexOf of a list of BigInts and Numbers' is not supported yet")]
  [TestCase("return String(a.includes(0));", "'includes of a list of BigInts and Numbers' is not supported yet")]
  [TestCase("let x = a[0]; x++; return String(x);", "'++ on bigint or number' is not supported yet")]
  [TestCase("let x = a[0]; return String(--x);", "'-- on bigint or number' is not supported yet")]
  public void WhatHasNoSingleReading_IsRefusedByName(string body, string reason) {
    var imported = JavaScriptFrontend.Import("either.mjs", $$"""
      const Ops = {
        /** @template T @param {T[]} arr @param {int32} n */
        ClearSome: function(arr, n) { for (let i = 0; i < n && i < arr.length; ++i) arr[i] = 0; },
        /** @returns {BigInt} */
        Seven: function() { return 7n; },
        /** @param {string} s @returns {string} */
        Text: function(s) { return s + "!"; }
      };
      /** @param {int32} k @returns {string} */
      export function f(k) { const a = [1n, 2n]; Ops.ClearSome(a, k); {{body}} }
      """, null);

    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(reason));
  }

  /// <summary>
  /// A compound assignment takes the member the operator needs and stores what it makes; the TypeError comes after the effects of the right
  /// operand, which node evaluates first (ECMA-262 §13.15.4). The counts are what node counts.
  /// </summary>
  private const string Assigned = """
    const Ops = {
      /** @template T @param {T[]} arr @param {int32} n */
      ClearSome: function(arr, n) { for (let i = 0; i < n && i < arr.length; ++i) arr[i] = 0; }
    };
    class Counter {
      constructor() { this.reads = 0; }
      get four() { this.reads = this.reads + 1; return 4n; }
      /** @returns {BigInt} */
      three() { this.reads = this.reads + 1; return 3n; }
    }
    /** @param {int32} k @returns {string} */
    export function plusBig(k) { const a = [5n, 7n]; Ops.ClearSome(a, k); a[0] += 2n; return typeof a[0] + String(a[0]) + String(a[1]); }
    /** @param {int32} k @returns {string} */
    export function plusNumber(k) { const a = [5n, 7n]; Ops.ClearSome(a, k); a[0] += 2; return typeof a[0] + String(a[0]) + String(a[1]); }
    /** @param {int32} k @returns {string} */
    export function plusInList(k) { const a = [5n]; a.push(7n); Ops.ClearSome(a, k); a[1] ^= 1n; return String(a[0]) + String(a[1]); }
    /** @param {int32} k @returns {string} */
    export function calledFirst(k) { const c = new Counter(); const a = [5n]; Ops.ClearSome(a, k); try { const r = a[0] ^ c.three(); return String(r) + "," + c.reads; } catch (e) { return "threw," + c.reads; } }
    /** @param {int32} k @returns {string} */
    export function calledInside(k) { const c = new Counter(); const a = [5n]; Ops.ClearSome(a, k); try { const r = a[0] * (c.three() + 1n); return String(r) + "," + c.reads; } catch (e) { return "threw," + c.reads; } }
    /** @param {int32} k @returns {string} */
    export function calledByCompound(k) { const c = new Counter(); const a = [5n]; Ops.ClearSome(a, k); try { a[0] -= c.three(); return String(a[0]) + "," + c.reads; } catch (e) { return "threw," + c.reads; } }
    /** @param {int32} k @returns {string} */
    export function calledOnTheLeft(k) { const c = new Counter(); const a = [5n]; Ops.ClearSome(a, k); try { const r = c.three() - a[0]; return String(r) + "," + c.reads; } catch (e) { return "threw," + c.reads; } }
    /** @param {int32} k @returns {string} */
    export function getterFirst(k) { const c = new Counter(); const a = [5n]; Ops.ClearSome(a, k); try { const r = a[0] + c.four; return String(r) + "," + c.reads; } catch (e) { return "threw," + c.reads; } }
    /** @param {int32} k @returns {string} */
    export function changedMeanwhile(k) { let x = 5n; if (k > 0) x = 0; try { const r = x ^ (x = 6, 6n); return String(r) + "," + String(x); } catch (e) { return "threw," + String(x); } }
    """;

  /// <summary>What node answers to each call of <see cref="Assigned"/> for no element cleared, one, both; <see langword="null"/> where node throws its TypeError.</summary>
  private static IEnumerable<TestCaseData> AssignedAnswers() {
    (string, string?[])[] answers = [
      ("plusBig", ["bigint77", null, null]), ("plusNumber", [null, "number27", "number20"]), ("plusInList", ["56", "06", null]),
      ("calledFirst", ["6,1", "threw,1", "threw,1"]), ("calledInside", ["20,1", "threw,1", "threw,1"]), ("calledByCompound", ["2,1", "threw,1", "threw,1"]),
      ("calledOnTheLeft", ["-2,1", "threw,1", "threw,1"]), ("getterFirst", ["9,1", "threw,1", "threw,1"]), ("changedMeanwhile", ["3,6", "threw,6", "threw,6"])
    ];
    foreach (var (function, results) in answers)
      for (var count = 0; count < results.Length; ++count)
        yield return new TestCaseData(function, count, results[count]).SetName($"{function}({count})");
  }

  private static readonly Lazy<IrModule> _assigned = new(() => Imported(Assigned));

  private static readonly Lazy<GeneratedCSharp> _compiledAssigned = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(_assigned.Value, CSharpProfile.Default)[0].Content, false));

  [TestCaseSource(nameof(AssignedAnswers))]
  public void TheInterpreter_ThrowsAfterTheRightOperand_AndStoresWhatAnAssignmentMakes(string function, int count, string? node) {
    if (node is null)
      Assert.That(() => IrInterpreter.Call(_assigned.Value, function, [count]), Throws.InstanceOf<IrException>().With.Message.EqualTo(Mixed));
    else
      Assert.That(IrInterpreter.Call(_assigned.Value, function, [count]), Is.EqualTo(node));
  }

  [TestCaseSource(nameof(AssignedAnswers)), Category("Slow")]
  public void CSharp_ThrowsAfterTheRightOperand_AndStoresWhatAnAssignmentMakes(string function, int count, string? node) {
    var method = _compiledAssigned.Value.Method(function);
    if (node is null)
      Assert.That(() => method.Invoke(null, [count]), Throws.InstanceOf<TargetInvocationException>().With.InnerException.Message.EqualTo(Mixed));
    else
      Assert.That(method.Invoke(null, [count]), Is.EqualTo(node));
  }

  [TestCaseSource(nameof(Answers))]
  public void TheInterpreter_AnswersAsNodeDoes(string function, object[] arguments, string? node) {
    if (node is null)
      Assert.That(() => IrInterpreter.Call(_module.Value, function, arguments), Throws.InstanceOf<IrException>().With.Message.EqualTo(Mixed));
    else
      Assert.That(IrInterpreter.Call(_module.Value, function, arguments), Is.EqualTo(node));
  }

  [TestCaseSource(nameof(Answers)), Category("Slow")]
  public void CSharp_AnswersAsNodeDoes(string function, object[] arguments, string? node) {
    var method = _compiled.Value.Method(function);
    if (node is null)
      Assert.That(() => method.Invoke(null, arguments), Throws.InstanceOf<TargetInvocationException>().With.InnerException.Message.EqualTo(Mixed));
    else
      Assert.That(method.Invoke(null, arguments), Is.EqualTo(node));
  }

  [Test]
  public void TheClearedArray_IsOfTheUnion_WhoseTagIsTestedBeforeEachPayload() {
    var unions = Nodes(_module.Value).OfType<IrUnionOf>().Select(made => made.Type).Distinct().ToList();
    Assert.That(unions, Has.Count.EqualTo(1));
    Assert.That(unions[0].UnionType!.Members.Count(member => member.IsBigInt), Is.EqualTo(1), unions[0].ToString());
    Assert.That(Nodes(_module.Value).OfType<IrUnionValue>().ToList(), Is.Not.Empty.And.All.Matches<IrUnionValue>(value => value.IsTested));
  }

  /// <summary>Equivalence class: an Array that only ever holds BigInts keeps its BigInt elements, with no union and no check.</summary>
  [Test]
  public void AnArrayOfBigIntsAlone_HasNoUnion() {
    var module = Imported("""
      /** @param {BigInt} a @param {BigInt} b @returns {BigInt} */
      function XorN(a, b) { return a ^ b; }
      /** @param {int32} n @returns {string} */
      export function f(n) { const a = [1n, 2n, 3n]; for (let i = 0; i < 3; ++i) a[i] = XorN(a[i], BigInt(n)); return String(a[0]) + typeof a[1]; }
      """);

    Assert.That(Nodes(module).Any(node => node is IrUnionOf or IrUnionValue or IrUnionTagOf || node.Type.IsUnion), Is.False);
    Assert.That(IrInterpreter.Call(module, "f", [4]), Is.EqualTo("5bigint"));
  }

  /// <summary>Error path: an operator on two elements that may each be either has no single reading, and is refused by name.</summary>
  [Test]
  public void AnOperatorOnTwoClearedElements_IsRefused() {
    var imported = JavaScriptFrontend.Import("cleared.mjs", """
      /** @param {int32} k @returns {string} */
      export function f(k) { const a = [1n, 2n, 3n]; if (k > 0) a[0] = 0; return String(a[0] ^ a[1]); }
      """, null);

    Assert.That(imported.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("bigint or number"));
  }

}
