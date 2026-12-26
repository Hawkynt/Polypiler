using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// A statement inside an expression that does not run first in its statement (#3465): VBScript writes it in
/// front of the text, in the branch that evaluates it, without a closure. The values of node and of the
/// interpreter are the oracles.
/// </summary>
[TestFixture]
public sealed class VBScriptInPlaceTests {

  private static readonly IrType _array = IrType.Array(IrType.I32);

  private static readonly IrLocal _x = L("x", IrType.I32);

  private static readonly IrLocal _y = L("y", IrType.I32);

  private static IrModule Script(string source) {
    var imported = JavaScriptFrontend.Import("s.mjs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("\n", imported.Diagnostics));
    return imported.Module!;
  }

  private static IrIntrinsic Of(params int[] values) => new(IrIntrinsicOp.ArrayOf, _array, [.. values.Select(value => I(value))]);

  /// <summary>The call of a lambda made in place, as legalization leaves a statement inside an expression.</summary>
  private static IrInvoke In(IrExpr value, params IrStmt[] body)
    => new(value.Type, IrLambda.Of([], value.Type, [.. body.OfType<IrDeclare>().Select(declare => declare.Local)], new IrBlock([.. body, new IrReturn(value)])), []);

  /// <summary>Whether a script holds the class of a closure or the cell of a captured variable.</summary>
  private static bool HoldsClosure(string script) => script.Contains("ply_Clos", StringComparison.Ordinal) || script.Contains("New ply_Cell", StringComparison.Ordinal);

  /// <summary>What a script answers to each call.</summary>
  private static IEnumerable<string> Answers(string script, IEnumerable<PrototypeCall> calls) {
    var list = calls.ToList();
    return RunLines(script, string.Join('\n', list.Select(call => $"WScript.Echo test_fmt({(call.Method == "Shared" ? "Shared_v" : call.Method)}({string.Join(", ", call.Arguments.Select(argument => Convert.ToString(argument, CultureInfo.InvariantCulture)))}))")))
      .Zip(list, (value, call) => $"{call.Method}({string.Join(", ", call.Arguments)}) {value}");
  }

  /// <summary>Checks the functions of a module without parameters against the interpreter.</summary>
  private static string AssertInterpreted(IrModule module, params string[] functions) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    var script = Emit(module);
    Assert.That(Answers(script, functions.Select(function => new PrototypeCall(function, []))),
      Is.EqualTo(functions.Select(function => $"{function}() {FormatExpected(IrInterpreter.Call(module, function, []))}")), script);
    return script;
  }

  /// <summary>Test design 1 and 4: assignments that are values, with what node 22 gives.</summary>
  [Test, Category("EndToEnd")]
  public void AssignmentsThatAreValues_GiveTheValuesOfNode() {
    var script = LegalizedEmit(Script(GoBlockValueCases.Script));
    Assert.That(Answers(script, GoBlockValueCases.ScriptCalls.Select(row => row.Call)), Is.EqualTo(GoBlockValueCases.ScriptCalls.Select(row => $"{row.Call.Method}({row.Call.Arguments[0]}) {row.Value}")));
  }

  /// <summary>Test design 3: steps, calls and closures beside what reads the same storage.</summary>
  [Test, Category("EndToEnd")]
  public void StepsInsideExpressions_GiveTheInterpretersValues() {
    var module = ImportCSharpRaw(GoBlockValueCases.Source);
    Assert.That(Answers(LegalizedEmit(module), GoBlockValueCases.Calls),
      Is.EqualTo(GoBlockValueCases.Calls.Select(call => $"{call.Method}({call.Arguments[0]}) {FormatExpected(IrInterpreter.Call(module, call.Method, call.Arguments))}")));
  }

  /// <summary>Test design 2: an optional array copied in a conditional; node 22 gives 1062, 0 and 3.</summary>
  [Test, Category("EndToEnd")]
  public void AnArrayCopiedInAConditional_IsItsOwn() {
    var script = LegalizedEmit(Script("""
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
      """));
    Assert.That(Answers(script, [new("copied", [7]), new("absent", [1]), new("present", [1])]), Is.EqualTo(new[] { "copied(7) 1062", "absent(1) 0", "present(1) 3" }));
    Assert.That(HoldsClosure(script), Is.False);
  }

  /// <summary>Test design 3 and 7: under ??, inside a lambda, inside a try, beside a raise.</summary>
  [Test, Category("EndToEnd")]
  public void EveryPlace_RunsTheStatementsWhereItIsEvaluated() {
    var (a, n, f, some) = (L("a", _array), L("n", IrType.I32), L("f", IrType.Function(new IrFunctionType([], IrType.I32))), L("some", IrType.Optional(IrType.I32)));
    var invalid = IrExceptionClass.All.Single(type => type.Name == "IndexOutOfRangeException");
    IrInvoke Set(int value, IrExpr result) => In(result, new IrAssign(_x, I(value)));
    IrBinary Total(IrExpr first) => Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, first, I(100)), R(_x));
    var inLambda = IrLambda.Of([], IrType.I32, [n], Block(new IrDeclare(n, I(1)), new IrReturn(Bin(IrBinaryOp.Add, R(n), In(R(n), new IrAssign(n, I(5)))))));
    var module = new IrModule("M", [
      Function("Absent", IrType.I32, [], new IrDeclare(_x, I(1)), new IrDeclare(some, new IrNone(some.Type)), new IrDeclare(_y, new IrCoalesce(R(some), Set(7, I(3)))), new IrReturn(Total(R(_y)))),
      Function("Present", IrType.I32, [], new IrDeclare(_x, I(1)), new IrDeclare(some, new IrSome(I(4))), new IrDeclare(_y, new IrCoalesce(R(some), Set(7, I(3)))), new IrReturn(Total(R(_y)))),
      Function("InALambda", IrType.I32, [], new IrDeclare(f, inLambda), new IrReturn(new IrInvoke(IrType.I32, R(f), []))),
      Function("Raises", IrType.I32, [],
        new IrDeclare(_x, I(1)), new IrDeclare(a, Of(1, 2)),
        new IrTry(Block(new IrAssign(_x, Bin(IrBinaryOp.Add, R(_x), In(R(_x), new IrAssign(_x, I(6)), new IrStore(R(a), I(2), I(1)), new IrAssign(_x, I(8)))))), [new IrCatch(invalid, null, null, Block(new IrReturn(Total(I(9)))))], null),
        new IrReturn(R(_x))),
      Function("RaisesInABranch", IrType.I32, [],
        new IrDeclare(_x, I(1)), new IrDeclare(a, Of(1, 2)), new IrDeclare(_y, I(0)),
        new IrTry(Block(new IrAssign(_y, new IrConditional(Bin(IrBinaryOp.Equal, R(_x), I(1)), In(R(_x), new IrAssign(_x, new IrArrayLoad(R(a), I(5))), new IrAssign(_x, I(8))), I(0)))), [new IrCatch(invalid, null, null, Block(new IrReturn(Total(I(9)))))], null),
        new IrReturn(R(_y))),
      Function("InATry", IrType.I32, [],
        new IrDeclare(_x, I(1)), new IrDeclare(_y, I(0)),
        new IrTry(Block(new IrWhile(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Less, R(_y), I(9)), Bin(IrBinaryOp.Less, In(R(_x), new IrAssign(_x, Bin(IrBinaryOp.Multiply, R(_x), I(2)))), I(20))), Block(new IrAssign(_y, Bin(IrBinaryOp.Add, R(_y), I(1)))))), [new IrCatch(invalid, null, null, Block(new IrReturn(I(-1))))], null),
        new IrReturn(Total(R(_y))))
    ]);
    Assert.That(new[] { "Absent", "Present", "InALambda", "Raises", "RaisesInABranch", "InATry" }.Select(name => (int)IrInterpreter.Call(module, name, [])!), Is.EqualTo(new[] { 307, 401, 6, 906, 901, 432 }));
    AssertInterpreted(module, "Absent", "Present", "InALambda", "Raises", "RaisesInABranch", "InATry");
  }

  private static string Value(IrExpr value) => Emit(new IrModule("M", [Function("f", value.Type, [_x, _y], new IrReturn(value))]));

  /// <summary>Test design 5: an operand waits in a variable only for statements that write what it reads.</summary>
  [Test]
  public void AnOperandBeforeTheStatements_IsHeld() {
    Assert.That(Value(Bin(IrBinaryOp.Subtract, R(_x), In(R(_x), new IrAssign(_x, I(7))))), Does.Contain("  ply_l1 = x\n  x = 7\n"));
    Assert.That(Value(new IrCall("f", IrType.I32, [R(_x), In(R(_y), new IrAssign(_y, I(7)))])), Does.Contain("  y = 7\n  f = f(x, y)\n"), "nothing changes x");
    Assert.That(Value(new IrCall("f", IrType.I32, [R(_x), In(R(_y), new IrAssign(_x, I(7)))])), Does.Contain("  ply_e1 = x\n  x = 7\n  f = f(ply_e1, y)\n"));
  }

  /// <summary>Test design 6: what only the statements name stays a variable, what a closure keeps does not.</summary>
  [Test, Category("EndToEnd")]
  public void OnlyAVariableAClosureCaptures_HasACell() {
    Assert.That(HoldsClosure(Value(Bin(IrBinaryOp.Add, R(_y), In(R(_x), new IrAssign(_x, I(7)))))), Is.False);
    var script = LegalizedEmit(Script("""
      /** @param {number} n @returns {number} */
      export function kept(n) { let x = n; const add = (/** @type {number} */ d) => { x = x + d; return x; }; const r = n + (n > 2 ? (x = 4, x) : 0); return r + add(1); }
      """));
    Assert.That(script, Does.Contain("New ply_Cell"));
    Assert.That(Answers(script, [new("kept", [5]), new("kept", [1])]), Is.EqualTo(new[] { "kept(5) 14", "kept(1) 3" }), "node 22");
  }

  /// <summary>Test design 9: a local of a name the function has keeps the closure, as does an array an operation changes.</summary>
  [Test, Category("EndToEnd")]
  public void WhatHasNoFormInPlace_StaysAClosure() {
    var own = L("x", IrType.I32);
    var module = new IrModule("M", [
      Function("Named", IrType.I32, [], new IrDeclare(_x, I(1)), new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(_x), I(10)), In(R(own), new IrDeclare(own, I(5)))))),
      Function("Filled", IrType.I32, [], new IrDeclare(_x, I(1)), new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, [In(Of(1, 2), new IrAssign(_x, I(3))), R(_x)])), new IrReturn(R(_x)))
    ]);
    foreach (var function in module.Functions)
      Assert.That(HoldsClosure(Emit(new IrModule("M", [function]))), function.Name);
    AssertInterpreted(module, "Named", "Filled");
  }

  /// <summary>Test design 9: a local's array given to an operation that changes it would be changed as a copy: refused.</summary>
  [Test]
  public void ALocalsArrayChangedInPlace_IsRefused() {
    var a = L("a", _array);
    IrModule Changing(IrStmt statement) => new("M", [Function("F", IrType.Void, [], new IrDeclare(_x, I(1)), statement)]);
    var made = In(R(a), new IrDeclare(a, Of(4, 5)), new IrAssign(_x, I(3)));
    foreach (var module in new[] { Changing(new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, [made, R(_x)]))), Changing(new IrExprStmt(new IrStep(new IrArrayLoad(made, In(R(_x), new IrAssign(_x, I(0)))), true, false, false))) })
      Assert.That(VBScriptEmitter.Check(module).Select(problem => problem.ToString()), Has.Some.Contains("PLY2650").And.Contains("the array a assigned to the result"));
  }

  /// <summary>An array the statements give, read, passed to a function that changes it, moved, returned and shared.</summary>
  [Test, Category("EndToEnd")]
  public void AnArrayTheStatementsGive_IsTheArray() {
    var (a, b, p) = (L("a", _array), L("b", _array), L("p", _array));
    var set = Function("Set1", false, IrType.I32, [p], new IrStore(R(p), I(0), I(7)), new IrReturn(I(0)));
    var module = new IrModule("M", [set,
      Function("Read", IrType.I32, [], new IrDeclare(_x, I(1)), new IrReturn(Bin(IrBinaryOp.Add, R(_x), new IrArrayLoad(In(R(a), new IrDeclare(a, Of(4, 5))), R(_x))))),
      Function("Passed", IrType.I32, [], new IrDeclare(_x, I(1)), new IrDeclare(a, Of(1, 2)), new IrDeclare(_y, Bin(IrBinaryOp.Add, R(_x), new IrCall("Set1", IrType.I32, [In(R(a), new IrAssign(_x, I(3)))]))), new IrReturn(Bin(IrBinaryOp.Add, new IrArrayLoad(R(a), I(0)), Bin(IrBinaryOp.Multiply, R(_x), R(_y))))),
      Function("Aliased", IrType.I32, [], new IrDeclare(_x, I(1)), new IrDeclare(a, Of(1, 2)),
        new IrDeclare(b, new IrConditional(Bin(IrBinaryOp.Equal, R(_x), I(1)), In(R(a), new IrAssign(_x, I(3))), Of(8, 9))), new IrStore(R(b), I(0), I(7)), new IrReturn(Bin(IrBinaryOp.Add, new IrArrayLoad(R(a), I(0)), R(_x)))),
      Function("Stored", IrType.I32, [], new IrDeclare(_x, I(1)), new IrDeclare(a, Of(1, 2)),
        new IrDeclare(_y, Bin(IrBinaryOp.Add, new IrArrayLoad(R(a), I(0)), In(R(_x), new IrStore(R(a), I(0), I(7)), new IrAssign(_x, new IrArrayLoad(R(a), I(0)))))), new IrReturn(R(_y))),
      Function("Made", _array, [], new IrDeclare(_x, I(1)), new IrReturn(new IrConditional(Bin(IrBinaryOp.Equal, R(_x), I(1)), In(R(a), new IrDeclare(a, Of(6, 5))), Of(8, 9)))),
      Function("Returned", IrType.I32, [], new IrReturn(new IrArrayLoad(new IrCall("Made", _array, []), I(0))))
    ]);
    Assert.That(new[] { "Read", "Passed", "Aliased", "Stored", "Returned" }.Select(name => (int)IrInterpreter.Call(module, name, [])!), Is.EqualTo(new[] { 6, 10, 10, 8, 6 }));
    AssertInterpreted(module, "Read", "Passed", "Aliased", "Stored", "Returned");
  }

  /// <summary>Test design 10: an array read after an assignment that replaces it, in the same expression, would be the later one: refused, never wrong.</summary>
  [Test]
  public void AnArrayReplacedBesideItsUse_IsRefused() {
    var (a, b, p) = (L("a", _array), L("b", _array), L("p", _array));
    var first = Function("First", IrType.I32, [p, _y], new IrReturn(Bin(IrBinaryOp.Add, new IrArrayLoad(R(p), I(0)), R(_y))));
    IrModule Beside(IrExpr later) => new("M", [first, Function("F", IrType.I32, [], new IrDeclare(a, Of(1, 2)), new IrDeclare(b, Of(5, 6)), new IrReturn(new IrCall("First", IrType.I32, [R(a), later])))]);
    foreach (var later in new IrExpr[] { In(I(10), new IrAssign(a, R(b))), new IrArrayLoad(new IrBind(a, R(b)), I(1)) })
      Assert.That(VBScriptEmitter.Check(Beside(later)).Select(problem => problem.ToString()), Has.Some.Contains("PLY2650").And.Contains("the array a used beside an assignment"));
    Assert.That(VBScriptEmitter.Check(Beside(In(I(10), new IrStore(R(a), I(0), I(9))))), Is.Empty);
  }

  /// <summary>Test design 11: a bound with an effect is evaluated on every pass, one without still makes a For.</summary>
  [Test, Category("EndToEnd")]
  public void ABoundWithAnEffect_IsEvaluatedOnEveryPass() {
    var i = L("i", IrType.I32);
    IrFunction Counted(string name, IrExpr bound) => Function(name, IrType.I32, [], new IrDeclare(_x, I(9)), new IrDeclare(_y, I(0)), new IrBlock([
      new IrDeclare(i, I(0)), new IrFor(Bin(IrBinaryOp.Less, R(i), bound), Block(new IrAssign(_y, Bin(IrBinaryOp.Add, R(_y), I(1)))), Block(new IrExprStmt(new IrStep(R(i), true, false, false))))]), new IrReturn(R(_y)));
    var module = new IrModule("M", [Counted("Shrinking", In(R(_x), new IrAssign(_x, Bin(IrBinaryOp.Subtract, R(_x), I(2))))), Counted("Fixed", R(_x))]);
    Assert.That((int)IrInterpreter.Call(module, "Shrinking", [])!, Is.EqualTo(3));
    Assert.That(AssertInterpreted(module, "Shrinking", "Fixed"), Does.Contain("For i = 0 To (x) - 1"));
  }

  /// <summary>Test design 8: no lambda may await, so an await in such a statement is refused; one that runs first is written.</summary>
  [Test]
  public void AStatementThatAwaits_StaysRefused() {
    var got = new IrAwait(new IrAsync(IrAsyncOp.FromResult, IrType.Async(IrType.I32), [Bin(IrBinaryOp.Add, R(_x), I(1))]));
    var block = new IrBlockValue(new IrBlock([new IrAssign(_x, got)]), R(_x));
    IEnumerable<string> Refusals(IrExpr result) => IrBlockValues.Refusals(
      VBScriptEmitter.Legalize(new IrModule("Later", [Function("Run", IrType.Async(IrType.I32), [_x], new IrReturn(result))]), () => Polypiler.Cli.PrecomputedImplementations.Module), "vbscript").Select(refusal => refusal.Code);
    Assert.That(Refusals(Bin(IrBinaryOp.Add, R(_x), block)), Is.EqualTo(new[] { "PLY0102" }));
    Assert.That(Refusals(Bin(IrBinaryOp.Add, block, R(_x))), Is.Empty);
  }

}
