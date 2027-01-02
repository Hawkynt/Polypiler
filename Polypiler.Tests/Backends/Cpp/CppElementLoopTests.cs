using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>Loops over the elements of an array or a view (#3384): a range-based <c>for</c> where nothing else needs the counter.</summary>
[TestFixture]
public sealed class CppElementLoopTests {

  private const string Ranged = "  for (std::int32_t x : data) {\n    s = ";

  private static readonly IrType _numbers = IrType.Array(IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _s = L("s", IrType.I32);
  private static readonly IrLocal _x = L("x", IrType.I32);
  private static readonly IrLocal _data = L("data", _numbers);
  private static readonly IrLocal _other = L("other", _numbers);

  private static IrStmt Add(IrExpr value) => new IrAssign(_s, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(_s), I(10)), value));

  private static IrStmt Up(long amount = 1) => new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), I(amount)));

  private static IrDeclare Element(IrExpr array) => new(_x, new IrArrayLoad(array, R(_i)));

  private static IrFor Over(IrExpr array, params IrStmt[] rest) => new(Below(array), Block([Element(array), .. rest]), Block(Up()));

  private static IrExpr Below(IrExpr array, IrBinaryOp op = IrBinaryOp.Less) => Bin(op, R(_i), array.Type.IsView ? new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [array]) : new IrArrayLength(array));

  private static IEnumerable<IrType> Sequences() => [_numbers, IrType.Span(IrType.I32), IrType.ReadOnlySpan(IrType.I32)];

  [TestCaseSource(nameof(Sequences))]
  public void ALoopOverEveryElement_NamesNoCounter(IrType type) {
    var data = L("data", type);
    foreach (var profile in AllProfiles) {
      var source = Emitted(profile, [data], new IrDeclare(_i, I(0)), Over(R(data), Add(R(_x))));
      Assert.That(source, Does.Contain(Ranged).And.Not.Contain("ply_at").And.Not.Contain("std::int32_t i"));
    }
  }

  [Test]
  public void AWhileAndACounterWithoutAValue_AreSuchLoopsToo() {
    var tested = new IrWhile(Below(R(_data)), Block(Element(R(_data)), Add(R(_x)), Up()));
    Assert.That(Emitted(new IrDeclare(_i, I(0)), tested), Does.Contain(Ranged));
    Assert.That(Emitted(new IrDeclare(_i, null), Over(R(_data), Add(R(_x)))), Does.Contain(Ranged));
    Assert.That(Emitted(Block(new IrDeclare(_i, I(0)), Over(R(_data), Add(R(_x))))), Does.Contain(Ranged));
  }

  [Test]
  public void ALoopOverATable_NamesTheTable() {
    var made = new IrIntrinsic(IrIntrinsicOp.ArrayOf, _numbers, [I(4), I(5)]);
    var source = Emitted(new IrDeclare(_other, made), new IrDeclare(_i, I(0)), Over(R(_other), Add(R(_x))));
    Assert.That(source, Does.Contain("constexpr").And.Contain("for (std::int32_t x : other) {"));

    var table = new IrGlobal("table", _numbers, made);
    Assert.That(WithGlobal(table, Over(new IrGlobalRef(table), Add(R(_x)))), Does.Contain("for (std::int32_t x : ply_g_table) {"));
  }

  /// <summary>A function the loop calls can give a global that is no table another array.</summary>
  [Test]
  public void AGlobalThatIsNoTable_KeepsTheCounter() {
    var global = new IrGlobal("table", _numbers, new IrNewArray(_numbers, I(3)));
    Assert.That(WithGlobal(global, Over(new IrGlobalRef(global), Add(R(_x)))), Does.Contain("for (std::int32_t i = 0; "));
  }

  [Test]
  public void AnElementNobodyReads_IsMarkedUnused()
    => Assert.That(Emitted(new IrDeclare(_i, I(0)), Over(R(_data), Add(I(1)))), Does.Contain("for ([[maybe_unused]] std::int32_t x : data) {"));

  private static IEnumerable<TestCaseData> Counted() {
    var start = new IrDeclare(_i, I(0));
    var load = new IrArrayLoad(R(_data), R(_i));
    IrFor Loop(IrExpr condition, IrStmt step, params IrStmt[] body) => new(condition, Block(body), Block(step));
    TestCaseData Case(string name, params IrStmt[] statements) => new TestCaseData((object)statements).SetArgDisplayNames(name);

    yield return Case("starts at 1", new IrDeclare(_i, I(1)), Over(R(_data), Add(R(_x))));
    yield return Case("steps by 2", start, Loop(Below(R(_data)), Up(2), Element(R(_data)), Add(R(_x))));
    yield return Case("steps down", start, Loop(Below(R(_data)), Up(-1), Element(R(_data)), Add(R(_x))));
    yield return Case("steps by a product", start, Loop(Below(R(_data)), new IrAssign(_i, Bin(IrBinaryOp.Multiply, R(_i), I(3))), Element(R(_data)), Add(R(_x))));
    yield return Case("reaches the length", start, Loop(Below(R(_data), IrBinaryOp.LessOrEqual), Up(), Element(R(_data)), Add(R(_x))));
    yield return Case("another bound", start, Loop(Bin(IrBinaryOp.Less, R(_i), R(_s)), Up(), Element(R(_data)), Add(R(_x))));
    yield return Case("the length of another number", start, Loop(Bin(IrBinaryOp.LogicalAnd, Below(R(_data)), Bin(IrBinaryOp.Less, R(_s), I(9))), Up(), Element(R(_data)), Add(R(_x))));
    yield return Case("another counter below the length", start, Loop(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Less, R(_s), new IrArrayLength(R(_data))), Below(R(_data))), Up(), Element(R(_data)), Add(R(_x))));
    yield return Case("the length of another array", start, Loop(Below(R(_other)), Up(), Element(R(_data)), Add(R(_x))));
    yield return Case("no declaration", start, Loop(Below(R(_data)), Up(), Add(load)));
    yield return Case("no statement", start, Loop(Below(R(_data)), Up()));
    yield return Case("another value", start, Loop(Below(R(_data)), Up(), new IrDeclare(_x, I(1)), Add(load)));
    yield return Case("another index", start, Loop(Below(R(_data)), Up(), new IrDeclare(_x, new IrArrayLoad(R(_data), Bin(IrBinaryOp.And, R(_i), I(1)))), Add(R(_x))));
    yield return Case("another type", start, Loop(Below(R(_data)), Up(), new IrDeclare(L("x", IrType.I64), new IrConvert(IrType.I64, load)), Add(I(1))));
    yield return Case("the counter in the body", start, Over(R(_data), Add(Bin(IrBinaryOp.Add, R(_x), R(_i)))));
    yield return Case("the counter in a lambda called in place", start, Over(R(_data), Add(Called([_i], new IrReturn(R(_i))))));
    yield return Case("another array in the body", start, Over(R(_data), Add(R(_x)), new IrAssign(_data, R(_other))));
    yield return Case("another array in a branch", start, Over(R(_data), new IrIf(Bin(IrBinaryOp.Equal, R(_x), I(3)), Block(new IrAssign(_data, R(_other))), null)));
    yield return Case("another array in a lambda called in place", start, Over(R(_data), Add(Called([_data, _other], new IrAssign(_data, R(_other)), new IrReturn(I(1))))));
  }

  [TestCaseSource(nameof(Counted))]
  public void ALoopThatNeedsItsCounter_KeepsIt(IrStmt[] statements) => Assert.That(Emitted(statements), Does.Contain("for (std::int32_t i = ").And.Not.Contain(" : data)"));

  [Test]
  public void ACounterThatIsReadLater_IsKept()
    => Assert.That(Emitted(new IrDeclare(_i, I(0)), Over(R(_data), Add(R(_x))), Add(R(_i))), Does.Contain("  std::int32_t i = 0;\n  for (; i < "));

  /// <summary>Every pass needs a cell of its own for an element that is written, and an array in a cell may be given another value by anybody.</summary>
  [Test]
  public void WhatAClosureShares_KeepsTheCounter() {
    var get = L("get", IrType.Function(IrType.I32));
    IrDeclare Holding(IrLocal local, IrExpr value) => new(get, new IrLambda(get.Type, [local], [], [], Block(new IrReturn(value))));
    var called = Add(new IrInvoke(IrType.I32, R(get), []));
    Assert.That(Emitted(new IrDeclare(_i, I(0)), Over(R(_data), Holding(_x, R(_x)), new IrAssign(_x, I(1)), called)), Does.Contain("for (std::int32_t i = 0; ").And.Contain("std::make_shared<std::int32_t>(data[i])"));
    Assert.That(Emitted(new IrDeclare(_i, I(0)), Over(R(_data), Holding(_x, R(_x)), called)), Does.Contain("for (std::int32_t x : data)").And.Contain("[x]()"));

    var held = new IrDeclare(_other, new IrNewArray(_numbers, I(2)));
    Assert.That(Emitted(held, Holding(_other, new IrArrayLength(R(_other))), new IrDeclare(_i, I(0)), Over(R(_other), Add(R(_x)), called)), Does.Contain("for (std::int32_t i = 0; "));
  }

  /// <summary>Elements written while the loop runs, passes left early and arrays of every length.</summary>
  [Test, Category("Slow")]
  public void LoopsOverElements_RunAsInTheInterpreter([Values] CppStandard standard) {
    var n = L("n", IrType.I32);
    var filled = new IrFor(Bin(IrBinaryOp.Less, R(_i), R(n)), Block(new IrStore(R(_data), R(_i), Bin(IrBinaryOp.Add, R(_i), I(1)))), Block(Up()));
    IrExpr Equals(long value) => Bin(IrBinaryOp.Equal, R(_x), I(value));
    IrStmt[][] bodies = [
      [Add(R(_x))],
      [new IrIf(Equals(2), Block(new IrContinue()), null), Add(R(_x))],
      [new IrIf(Equals(3), Block(new IrBreak()), null), Add(R(_x))],
      [Add(R(_x)), new IrStore(R(_data), Bin(IrBinaryOp.Subtract, new IrArrayLength(R(_data)), I(1)), I(9))],
      [new IrAssign(_x, Bin(IrBinaryOp.Add, R(_x), I(4))), Add(R(_x))]
    ];
    var functions = bodies.Select((body, index) => Function($"f{index}", IrType.I32, [n],
      new IrDeclare(_data, new IrNewArray(_numbers, R(n))), new IrDeclare(_s, I(0)),
      Block(new IrDeclare(_i, I(0)), filled), Block(new IrDeclare(_i, I(0)), Over(R(_data), body)), new IrReturn(R(_s)))).ToList();
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(new("Loops", functions), profile);
    Assert.That(CppEmitter.Emit(module, profile)[1].Content.Split("for (std::int32_t x : data) {"), Has.Length.EqualTo(bodies.Length + 1));

    var calls = functions.SelectMany(function => new[] { 0, 1, 5 }.Select(length => (function.Name, length))).ToList();
    var text = string.Concat(calls.Select(call => $"  std::cout << loops::{call.Name}({call.length}) << ' ';\n"));
    var output = CompileAndRun(module, profile, $"#include \"loops.hpp\"\n#include <iostream>\n\nint main() {{\n{text}}}\n");
    Assert.That(output.Split(' ', StringSplitOptions.RemoveEmptyEntries), Is.EqualTo(calls.Select(call => $"{Eval(module, call.Name, call.length)}")));
  }

  [Test, Category("Slow")]
  public void AnIndexBeyondAShorterArray_IsStillThrown() {
    var loop = new IrFor(Below(R(_other)), Block(Element(R(_data)), Add(R(_x))), Block(Up()));
    var module = Legalize(new("Loops", [Function("f", IrType.I32, [_data, _other], new IrDeclare(_s, I(0)), new IrDeclare(_i, I(0)), loop, new IrReturn(R(_s)))]), CppProfile.Cpp20);
    var output = CompileAndRun(module, CppProfile.Cpp20, """
      #include "loops.hpp"
      #include <iostream>
      #include <stdexcept>

      int main() {
        try {
          loops::f({1, 2}, {1, 2, 3});
        } catch (const std::out_of_range&) {
          std::cout << "thrown";
        }
      }
      """);
    Assert.That(output, Is.EqualTo("thrown"));
  }

  private static IrInvoke Called(IrLocal[] captures, params IrStmt[] body) => new(IrType.I32, new IrLambda(IrType.Function(IrType.I32), captures, [], [], Block(body)), []);

  private static string WithGlobal(IrGlobal global, IrStmt loop) {
    var module = new IrModule("Loops", [Function("f", IrType.I32, [], new IrDeclare(_s, I(0)), new IrDeclare(_i, I(0)), loop, new IrReturn(R(_s)))]) { Globals = [global] };
    return SourceOf(module, CppProfile.Cpp20);
  }

  private static string Emitted(params IrStmt[] statements) => Emitted(CppProfile.Cpp20, [_data, _other], statements);

  /// <summary>The C++ of a function with the statements in it.</summary>
  private static string Emitted(CppProfile profile, IrLocal[] parameters, params IrStmt[] statements) {
    var locals = parameters.Where(parameter => !statements.OfType<IrDeclare>().Any(declare => declare.Local == parameter)).ToArray();
    return SourceOf(new("Loops", [Function("f", IrType.I32, locals, [new IrDeclare(_s, I(0)), .. statements, new IrReturn(R(_s))])]), profile);
  }

  private static string SourceOf(IrModule module, CppProfile profile)
    => CppEmitter.Emit(module, profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

}
