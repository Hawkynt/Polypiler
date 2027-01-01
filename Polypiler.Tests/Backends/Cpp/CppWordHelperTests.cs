using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;
using static Polypiler.Tests.Backends.Cpp.CppWordFieldTests;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The copies of exported functions for the calls that give them words (#4750). Every module is run by the interpreter
/// before and after; the C++ is built and run in <c>tests/features/lang/cpp/be-cpp-words.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppWordHelperTests {

  private const string Add = "/** @param {bigint[]} x @param {bigint[]} k @returns {bigint[]} */ export function add(x, k) { return [(x[0] + k[0]) & M, x[1] ^ (k[1] >> 1n)]; }";

  private const string Loop = "export function f(n) { let s = [BigInt(n >>> 0), 5n]; for (let i = 0; i < 4; ++i) { s = add(s, [0x9E3779B97F4A7C15n, 9n]); s = [s[1] ^ (s[0] >> 7n), s[0]]; } return (s[0] ^ s[1]).toString(); }";

  private static IrType Element(IrType type) => type.IsArray || type.IsList ? Element(type.Element!) : type;

  /// <summary>The types a function takes and gives, those of elements for arrays; none for a function that is not there.</summary>
  private static IReadOnlyList<IrType> Signature(IrModule module, string name)
    => Named(module, name) is { } function ? [.. function.Parameters.Select(parameter => Element(parameter.Type)), Element(function.ReturnType)] : [];

  private static IReadOnlyList<string> Copies(IrModule module, string name) => [.. module.Functions.Select(function => function.Name).Where(other => other.StartsWith(name + "Words", StringComparison.Ordinal))];

  /// <summary>An exported function nobody calls may give the other one any number, and keeps nobody else from its words.</summary>
  [TestCase("")]
  [TestCase("/** @param {bigint[]} x @returns {bigint[]} */ export function twice(x) { return add(x, x); }")]
  [TestCase("class C { constructor() { this.n = 1; } /** @param {bigint[]} x @returns {bigint[]} */ twice(x) { this.n = 2; return add(x, x); } }")]
  public void ACallWithWords_HasACopyOfWords(string other) {
    var words = Same(Script($"{Add} {other} {Loop}"));
    Assert.Multiple(() => {
      Assert.That(Signature(words, "addWords"), Is.EqualTo(new[] { IrType.U64, IrType.U64, IrType.U64 }));
      Assert.That(Signature(words, "add"), Is.EqualTo(new[] { IrType.BigInt, IrType.BigInt, IrType.BigInt }));
      Assert.That(Copies(words, "add"), Has.Count.EqualTo(1));
      Assert.That((Named(words, "add")!.IsPublic, Named(words, "addWords")!.IsPublic), Is.EqualTo((true, false)));
      Assert.That(IrTree.Nodes(Named(words, "f")!.Body).OfType<IrCall>().Where(call => call.Function.StartsWith("add", StringComparison.Ordinal)).Select(call => call.Function), Is.All.EqualTo("addWords"));
    });
  }

  /// <summary>Calls that hold the same places as words share a copy; one whose sum outgrows a word has its own, or the function itself.</summary>
  [TestCase("[7n, 8n]", "[9n, 1n]", 1)]
  [TestCase("[7n, 8n]", "[BigInt(n >>> 0) ** 3n, -1n]", 1)]
  public void CallsOfTheSameWords_ShareACopy(string first, string second, int copies) {
    var words = Same(Script($"{Add} export function f(n) {{ const a = add([1n, 2n], {first}); const b = add([BigInt(n >>> 0), 3n], {second}); return (a[1] ^ b[0] ^ (b[1] >> 2n)).toString(); }}"));
    Assert.That(Copies(words, "add"), Has.Count.GreaterThanOrEqualTo(copies));
    Assert.That(Signature(words, "addWords"), Is.EqualTo(new[] { IrType.U64, IrType.U64, IrType.U64 }));
  }

  /// <summary>A call that gains nothing goes to the function itself.</summary>
  [Test]
  public void ACallOfWideNumbers_GoesToTheFunction() {
    var words = Same(Script("/** @param {bigint[]} x @returns {bigint[]} */ export function square(x) { return [x[0] * x[0], x[0] - 1n]; } export function f(n) { let s = [BigInt(n | 0), 1n]; for (let i = 0; i < 3; ++i) s = square(s); return (s[0] - (s[1] >> 3n)).toString(); }"));
    Assert.That(Copies(words, "square"), Is.Empty);
    Assert.That(IrTree.Nodes(Named(words, "f")!.Body).OfType<IrCall>().Any(call => call.Function == "square"), Is.True);
  }

  /// <summary>Functions that call themselves and one another.</summary>
  [TestCase("/** @param {bigint[]} x @param {int32} d @returns {bigint[]} */ export function go(x, d) { return d <= 0 ? x : go([(x[0] * 5n + x[1]) & M, x[0] >> 3n], d - 1); }")]
  [TestCase("/** @param {bigint[]} x @param {int32} d @returns {bigint[]} */ export function go(x, d) { return d <= 0 ? x : on([(x[0] * 5n + x[1]) & M, x[0] >> 3n], d - 1); } /** @param {bigint[]} x @param {int32} d @returns {bigint[]} */ export function on(x, d) { return d <= 0 ? x : go([x[1], x[0] ^ 9n], d - 1); }")]
  public void RecursiveFunctions_HaveCopiesThatCallThemselves(string functions) {
    var words = Same(Script($"{functions} export function f(n) {{ const r = go([BigInt(n >>> 0), 77n], 6); return (r[0] ^ (r[1] >> 1n)).toString(); }}"));
    Assert.That(Element(Named(words, "goWords")!.ReturnType), Is.EqualTo(IrType.U64));
    foreach (var copy in words.Functions.Where(function => function.Name.Contains("Words", StringComparison.Ordinal)))
      Assert.That(IrTree.Nodes(copy.Body).OfType<IrCall>().Select(call => call.Function), Has.None.EqualTo("go").And.None.EqualTo("on"), copy.Name);
  }

  /// <summary>A private helper whose calls all went to its copies is gone, also where an exported function called it.</summary>
  [Test]
  public void AHelperNothingCallsAnyMore_IsGone() {
    var words = Same(Script("""
      /** @param {bigint[]} a @param {bigint[]} b @returns {bigint} */ function pick(a, b) { return (a[0] >> 1n) + (b[0] >> 1n); }
      /** @param {bigint[]} x @returns {bigint} */ export function left(x) { return pick([x[0] & M], [x[0] * x[0]]); }
      export function f(n) { const w = BigInt(n >>> 0); return (left([w]) + pick([w * w * w], [w & M])).toString(); }
      """));
    Assert.That(Named(words, "pick"), Is.Null);
    Assert.That(Copies(words, "pick"), Is.Not.Empty);
  }

  // ---- the limits ----

  /// <summary>A function with statements in front that do nothing, until its body has so many nodes.</summary>
  private static IrModule Padded(IrModule module, string name, int nodes) => module with {
    Functions = [.. module.Functions.Select(function => function.Name != name ? function : function with {
      Body = new([.. Enumerable.Range(0, nodes - IrTree.Nodes(function.Body).Count()).Select(_ => new IrExprStmt(I(1))), .. function.Body.Statements])
    })]
  };

  [TestCase(CppWordHelpers.Limit, true)]
  [TestCase(CppWordHelpers.Limit + 1, false)]
  public void AFunction_HasCopiesUpToTheLimit(int nodes, bool isCopied) {
    var module = Padded(Script($"{Add} {Loop}"), "add", nodes);
    Assert.That(IrTree.Nodes(Named(module, "add")!.Body).Count(), Is.EqualTo(nodes));
    Assert.That(Copies(Same(module), "add"), Has.Count.EqualTo(isCopied ? 1 : 0));
  }

  /// <summary>Behind the budget of all copies the small functions have the one copy of before (#3748).</summary>
  [TestCase(CppWordHelpers.Budget / CppWordHelpers.Limit, true)]
  [TestCase((CppWordHelpers.Budget / CppWordHelpers.Limit) + 1, false)]
  public void TheCopies_StayBelowTheBudget(int calls, bool isCopied) {
    var sum = string.Join(" ", Enumerable.Range(0, calls).Select(number => $"s = add(s, [{number.ToString(CultureInfo.InvariantCulture)}n, 9n]);"));
    var words = Same(Padded(Script($"{Add} export function f(n) {{ let s = [BigInt(n >>> 0), 5n]; {sum} return Number((s[0] ^ s[1]) & 0xffffffffn); }}"), "add", CppWordHelpers.Limit));
    Assert.That(Copies(words, "add"), Has.Count.EqualTo(isCopied ? 1 : 0));
  }

  [Test]
  public void BehindTheBudget_ASmallFunctionStillHasItsCopy() {
    var calls = string.Join(" ", Enumerable.Range(0, (CppWordHelpers.Budget / CppWordHelpers.Limit) + 1).Select(_ => "s = add(s, [1n, 9n]);"));
    var words = Same(Padded(Script($$"""
      {{Add}} /** @param {bigint} v @returns {bigint} */ export function turn(v) { return ((v << 3n) | (v >> 61n)) & M; }
      export function f(n) { let s = [BigInt(n >>> 0), 5n]; {{calls}} return (turn(s[0] & M) ^ s[1]).toString(); }
      """), "add", CppWordHelpers.Limit));
    Assert.That(Copies(words, "add"), Is.Empty);
    Assert.That(Signature(words, "turnWords"), Is.EqualTo(new[] { IrType.U64, IrType.U64 }));
  }

}
