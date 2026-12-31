using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A statement inside an expression that does not run first in its statement (#3241): C++ writes it as the
/// call of a lambda where it stands. The interpreter and the values of node are the oracles.
/// </summary>
[TestFixture]
public sealed class CppInPlaceTests {

  private static readonly IrLocal _x = L("x", IrType.I32);

  private static readonly IrLocal _y = L("y", IrType.I32);

  private static IrModule Script(string source) => JavaScriptFrontend.Import("s.mjs", source).Module!;

  private static string Source(IrModule module) => CppEmitter.Emit(Legalize(module, CppProfile.Default)).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  /// <summary>What a program that prints the calls prints, compiled with every warning an error.</summary>
  private static string[] Printed(IrModule module, CppProfile profile, string scope, IEnumerable<PrototypeCall> calls) {
    var legal = Legalize(module, profile);
    Assert.That(CppEmitter.Check(legal, profile), Is.Empty);
    var header = CppEmitter.Emit(legal, profile).Single(file => file.Path.EndsWith(".hpp", StringComparison.Ordinal)).Path;
    var prints = calls.Select(call => $"  std::cout << {scope}::{System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(call.Method)}({string.Join(", ", call.Arguments)}) << '\\n';");
    return CompileAndRun(legal, profile, $"#include \"{header}\"\n#include <iostream>\nint main() {{\n{string.Join("\n", prints)}\n}}\n").Trim().ReplaceLineEndings("\n").Split('\n');
  }

  private static CppProfile Profile(string standard) => AllProfiles.Single(profile => profile.Standard.ToString().Equals(standard, StringComparison.OrdinalIgnoreCase));

  /// <summary>Test design 1 and 7: steps, calls and closures beside what reads the same storage.</summary>
  [Test, Category("Slow")]
  public void StepsInsideExpressions_GiveTheInterpretersValues([Values("cpp17", "cpp20", "cpp23")] string standard) {
    var module = ImportCSharp(GoBlockValueCases.Source);
    var expected = GoBlockValueCases.Calls.Select(call => $"{call.Method} {Convert.ToString(Eval(module, call.Method, call.Arguments), CultureInfo.InvariantCulture)}").ToList();
    Assert.That(Printed(module, Profile(standard), "s", GoBlockValueCases.Calls).Zip(GoBlockValueCases.Calls, (value, call) => $"{call.Method} {value}"), Is.EqualTo(expected));
  }

  /// <summary>Test design 2 and 7: assignments that are values.</summary>
  [Test, Category("Slow")]
  public void AssignmentsThatAreValues_GiveTheValuesOfNode([Values("cpp17", "cpp20", "cpp23")] string standard) {
    var calls = GoBlockValueCases.ScriptCalls;
    Assert.That(Printed(Script(GoBlockValueCases.Script), Profile(standard), "s", calls.Select(row => row.Call)).Zip(calls, (value, row) => $"{row.Call.Method} {value}"),
      Is.EqualTo(calls.Select(row => $"{row.Call.Method} {row.Value}")));
  }

  /// <summary>Test design 9: an array a lambda makes has the form of the place it goes to, shared or null; node 22 gives 1062, 0 and 3.</summary>
  [Test, Category("Slow")]
  public void AnArrayMadeInPlace_MayBeSharedOrNull() {
    var module = Script("""
      class Key {
        constructor() { /** @type {uint8[]} */ this._bytes = null; }
        /** @param {uint8[]} value */
        set bytes(value) { this._bytes = value ? [...value] : null; }
        /** @returns {uint8[]} */
        get bytes() { return this._bytes ? [...this._bytes] : null; }
      }
      export function copied(k) { const key = new Key(); const own = [1, 2, 3]; key.bytes = own; own[0] = 9; const got = key.bytes; got[1] = k | 0; return (key.bytes[0] * 1000 + key.bytes[1] * 10 + got[1] + got.length * 10 + 5) | 0; }
      export function absent(k) { const key = new Key(); key.bytes = null; return key.bytes ? 1 : 0; }
      export function present(k) { const key = new Key(); key.bytes = [4, 5, 6]; return key.bytes ? key.bytes.length : 0; }
      """);
    PrototypeCall[] calls = [new("copied", [7]), new("absent", [1]), new("present", [1])];
    foreach (var profile in AllProfiles)
      Assert.That(Printed(module, profile, "s", calls), Is.EqualTo(new[] { "1062", "0", "3" }), profile.Name);
  }

  private const string Choice = """
    /** @param {number} n @returns {number} */
    export function g(n) { let i = 0; let s = 0; const a = [5, 6, 7, 8]; while (i < n) { s = s * 10 + (n > 2 ? a[i++] : (i++, 0)); } return s + i; }
    """;

  /// <summary>Test design 3: what only the lambda captures stays a variable, what a closure keeps does not.</summary>
  [Test]
  public void OnlyAVariableAClosureCaptures_IsShared() {
    Assert.That(Source(Script(Choice)), Does.Contain(" : [&]() -> std::int32_t {\n      i += 1ULL;\n      return 0;\n    }()").And.Not.Contain("std::shared_ptr").And.Not.Contain("make_shared").And.Not.Contain("ply_nonnull_fn").And.Not.Contain("std::function"));
    Assert.That(Source(Script("""
      /** @param {number} n @returns {number} */
      export function kept(n) { let x = n; const add = (/** @type {number} */ d) => { x = x + d; return x; }; const r = n + (n > 2 ? (x = 4, x) : 0); return r + add(1); }
      """)), Does.Contain("std::make_shared<double>").And.Contain("[&]() { (*x) = 4.0; return (*x); }()"));
  }

  /// <summary>Test design 4: a statement that runs first stands in front.</summary>
  [Test]
  public void AStatementThatRunsFirst_NeedsNoLambda()
    => Assert.That(Source(Script("/** @param {number} n @returns {number} */\nexport function h(n) { let k = 0; const r = (k = n + 1, k * 2); return r + k; }")), Does.Not.Contain("[&]"));

  private static IrInvoke In(IrExpr value, params IrStmt[] body)
    => new(value.Type, IrLambda.Of([], value.Type, [.. body.OfType<IrDeclare>().Select(declare => declare.Local)], new IrBlock([.. body, new IrReturn(value)])), []);

  private static string Value(IrExpr value) => Source(new IrModule("M", [Function("f", value.Type, [_x, _y], new IrReturn(value))]));

  /// <summary>Test design 6: an operand waits only for a statement that writes what it reads.</summary>
  [Test]
  public void OnlyAnOperandTheStatementsWrite_IsHeld() => Assert.Multiple(() => {
    Assert.That(Value(Bin(IrBinaryOp.Subtract, R(_x), In(R(_x), new IrAssign(_x, I(7))))), Does.Contain("held_1 = x;"));
    Assert.That(Value(Bin(IrBinaryOp.Subtract, R(_y), In(R(_x), new IrAssign(_x, I(7))))), Does.Not.Contain("held"));
    var (made, at) = (L("made", IrType.Array(IrType.I32)), L("at", IrType.I32));
    var filled = In(new IrArrayLoad(R(made), I(0)), new IrDeclare(made, new IrNewArray(IrType.Array(IrType.I32), I(2))), new IrDeclare(at, I(0)), new IrStore(R(made), R(at), R(_x)), new IrAssign(at, I(1)));
    Assert.That(Value(Bin(IrBinaryOp.Subtract, R(_y), filled)), Does.Not.Contain("held"), "a statement that writes what it made");
    Assert.That(Value(In(R(_y), new IrAssign(_x, new IrStep(R(_x), true, false, false)))), Does.Contain("held_1 = ply_pre_inc(x);").And.Contain("x = held_1;"), "gcc warns of x = (x = x + 1)");
  });

  /// <summary>Test design 5: an array whose variable a later operand gives another one is the one of its turn, one that is only written stays in place.</summary>
  [Test, Category("Slow")]
  public void AnArrayReplacedBesideItsRead_IsTheOneOfItsTurn() {
    var (a, b, i) = (L("a", IrType.Array(IrType.I32)), L("b", IrType.Array(IrType.I32)), L("i", IrType.I32));
    static IrIntrinsic Of(params int[] values) => new(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), [.. values.Select(value => I(value))]);
    var first = Function("first", IrType.I32, [L("of", IrType.Array(IrType.I32)), i], new IrReturn(Bin(IrBinaryOp.Add, new IrArrayLoad(R(L("of", IrType.Array(IrType.I32))), I(0)), R(i))));
    IrFunction Named(string name, params IrStmt[] body) => Function(name, IrType.I32, [], [new IrDeclare(a, Of(1, 2)), new IrDeclare(b, Of(5, 6)), .. body]);
    var module = new IrModule("M", [first,
      Named("replaced", new IrReturn(new IrCall("first", IrType.I32, [R(a), In(I(10), new IrAssign(a, R(b)))]))),
      Named("bound", new IrReturn(new IrCall("first", IrType.I32, [R(a), new IrArrayLoad(new IrBind(a, R(b)), I(1))]))),
      Named("written", new IrReturn(new IrCall("first", IrType.I32, [R(a), In(I(10), new IrStore(R(a), I(0), I(9)))])))
    ]);
    PrototypeCall[] calls = [new("replaced", []), new("bound", []), new("written", [])];
    var expected = calls.Select(call => Eval(module, call.Method)!.ToString()).ToArray();
    Assert.That(expected, Is.EqualTo(new[] { "11", "7", "19" }));
    foreach (var profile in AllProfiles)
      Assert.That(Printed(module, profile, "m", calls), Is.EqualTo(expected), profile.Name);
  }

  /// <summary>Test design 8: no lambda may await, so an await in such a statement is refused; one that runs first is written.</summary>
  [Test]
  public void AStatementThatAwaits_StaysRefused() {
    var got = new IrAwait(new IrAsync(IrAsyncOp.FromResult, IrType.Async(IrType.I32), [Bin(IrBinaryOp.Add, R(_x), I(1))]));
    var block = new IrBlockValue(new IrBlock([new IrAssign(_x, got)]), R(_x));
    IEnumerable<string> Refusals(IrExpr result) => IrBlockValues.Refusals(Legalize(new IrModule("Later", [Function("Run", IrType.Async(IrType.I32), [_x], new IrReturn(result))]), CppProfile.Default), "cpp").Select(refusal => refusal.Code);
    Assert.That(Refusals(new IrConditional(Bin(IrBinaryOp.Equal, R(_x), I(0)), block, I(1))), Is.EqualTo(new[] { "PLY0102" }));
    // After an operand, a temporary holds the operand and the statement runs in front (#4303).
    Assert.That(Refusals(Bin(IrBinaryOp.Add, R(_x), block)), Is.Empty);
    Assert.That(Refusals(Bin(IrBinaryOp.Add, block, R(_x))), Is.Empty);
  }

}
