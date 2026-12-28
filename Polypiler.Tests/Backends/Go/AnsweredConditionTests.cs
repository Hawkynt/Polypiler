using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// A choice between constant texts compared with one is the condition of the choice, and what the left side of a
/// condition has answered is not asked again on its right (#4034). The packages are built and run in
/// <c>tests/features/lang/go/be-go-decided-conditions.feature</c>.
/// </summary>
[TestFixture]
public sealed class AnsweredConditionTests {

  private static readonly IrLocal _x = L("x", IrType.I32);

  private static readonly IrLocal _y = L("y", IrType.I32);

  private static readonly IrLocal _t = L("t", IrType.Bool);

  private static readonly IrLocal _u = L("u", IrType.Bool);

  private static readonly IrLocal _s = L("s", IrType.String);

  private static readonly IrLocal _k = L("k", IrType.String);

  private static readonly IrConst _yes = C(IrType.Bool, 1);

  private static readonly IrConst _no = C(IrType.Bool, 0);

  private static readonly IrExpr _call = new IrCall("g", IrType.Bool, [R(_x)]);

  private static IrBinary And(IrExpr left, IrExpr right) => Bin(IrBinaryOp.LogicalAnd, left, right);

  private static IrBinary Or(IrExpr left, IrExpr right) => Bin(IrBinaryOp.LogicalOr, left, right);

  private static IrUnary Not(IrExpr value) => new(IrUnaryOp.LogicalNot, value);

  private static IrBinary Eq(IrLocal local, long value) => Bin(IrBinaryOp.Equal, R(local), I(value));

  private static IrStrConst Text(string value) => new(value);

  private static IrExpr Same(IrExpr left, IrExpr right) => new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [left, right]);

  private static IrConditional Choice(IrExpr condition, IrExpr first, IrExpr second) => new(condition, first, second);

  private static IrExpr Folded(IrExpr value)
    => ((IrReturn)GoDecidedConditions.Run(new IrModule("M", [
      Function("f", value.Type, [_x, _y, _t, _u, _s, _k], new IrReturn(value)), Function("g", IrType.Bool, [_x], new IrReturn(Eq(_x, 0)))
    ])).Functions[0].Body.Statements.Single()).Value!;

  [Test]
  public void ConstantTexts_AreComparedAsTheyAre() => Assert.Multiple(() => {
    Assert.That(Folded(Same(Text("string"), Text("string"))), Is.EqualTo(_yes));
    Assert.That(Folded(Same(Text("string"), Text("String"))), Is.EqualTo(_no));
    Assert.That(Folded(Same(Text(""), Text(""))), Is.EqualTo(_yes));
    var open = Same(R(_s), Text("a"));
    Assert.That(Folded(open), Is.SameAs(open));
    var variable = Same(R(_s), R(_k));
    Assert.That(Folded(variable), Is.SameAs(variable));
  });

  /// <summary><c>typeof name === "string"</c> of a text that may be missing.</summary>
  [Test]
  public void AChoiceOfTwoTexts_IsItsCondition() => Assert.Multiple(() => {
    foreach (var condition in new[] { R(_t), _call }) {
      Assert.That(Folded(Same(Choice(condition, Text("object"), Text("string")), Text("object"))), Is.EqualTo(condition));
      Assert.That(Folded(Same(Choice(condition, Text("object"), Text("string")), Text("string"))), Is.EqualTo(Not(condition)));
      Assert.That(Folded(Same(Text("object"), Choice(condition, Text("object"), Text("string")))), Is.EqualTo(condition));
    }

    Assert.That(Folded(Same(Choice(R(_t), Text("object"), Text("string")), Text("number"))), Is.EqualTo(_no), "neither");
    Assert.That(Folded(Same(Choice(R(_t), Text("a"), Text("a")), Text("a"))), Is.EqualTo(_yes), "both");
    var called = Same(Choice(_call, Text("object"), Text("string")), Text("number"));
    Assert.That(Folded(called), Is.SameAs(called), "the call still runs");
    var open = Same(Choice(R(_t), R(_s), Text("a")), Text("a"));
    Assert.That(Folded(open), Is.SameAs(open));
    var last = Same(Choice(R(_t), Text("a"), R(_s)), Text("a"));
    Assert.That(Folded(last), Is.SameAs(last));
  });

  /// <summary>The kinds of a value that may be <c>null</c> or <c>undefined</c>: every one is told by its test.</summary>
  [Test]
  public void AChoiceInAChoice_IsBothConditions() {
    var inner = Choice(R(_u), Text("undefined"), Text("string"));
    Assert.Multiple(() => {
      foreach (var (first, second, other, expected) in new (IrExpr, IrExpr, string, IrExpr)[] {
        (Text("object"), inner, "object", R(_t)),
        (Text("object"), inner, "undefined", And(Not(R(_t)), R(_u))),
        (Text("object"), inner, "string", And(Not(R(_t)), Not(R(_u)))),
        (Text("string"), inner, "string", Or(R(_t), Not(R(_u)))),
        (inner, Text("object"), "undefined", And(R(_t), R(_u))),
        (inner, Text("string"), "string", Or(Not(R(_t)), Not(R(_u))))
      })
        Assert.That(Folded(Same(Choice(R(_t), first, second), Text(other))), Is.EqualTo(expected), other);

      var both = Same(Choice(R(_t), inner, inner), Text("string"));
      Assert.That(Folded(both), Is.SameAs(both), "no constant on either side");
    });
  }

  [Test]
  public void WhatTheLeftSideAnswered_IsNotAskedAgain() => Assert.Multiple(() => {
    var open = Eq(_y, 1);
    Assert.That(Folded(Or(Eq(_x, 0), Eq(_x, 0))), Is.EqualTo(Eq(_x, 0)));
    Assert.That(Folded(And(Eq(_x, 0), Eq(_x, 0))), Is.EqualTo(Eq(_x, 0)));
    Assert.That(Folded(Or(Eq(_x, 0), And(Bin(IrBinaryOp.NotEqual, R(_x), I(0)), open))), Is.EqualTo(Or(Eq(_x, 0), open)));
    Assert.That(Folded(And(Bin(IrBinaryOp.NotEqual, R(_x), I(0)), Or(Eq(_x, 0), open))), Is.EqualTo(And(Bin(IrBinaryOp.NotEqual, R(_x), I(0)), open)));
    Assert.That(Folded(And(Eq(_x, 0), Bin(IrBinaryOp.NotEqual, R(_x), I(0)))), Is.EqualTo(_no), "never both");
    Assert.That(Folded(Or(Eq(_x, 0), Bin(IrBinaryOp.NotEqual, R(_x), I(0)))), Is.EqualTo(_yes), "always one");
    Assert.That(Folded(And(And(open, Eq(_x, 0)), Eq(_x, 0))), Is.EqualTo(And(open, Eq(_x, 0))), "one of two that hold");
    var some = Not(And(open, Bin(IrBinaryOp.NotEqual, R(_x), I(0))));
    Assert.That(Folded(Or(some, Eq(_x, 0))), Is.EqualTo(some), "through a negation");
    Assert.That(Folded(Or(Not(And(open, Eq(_x, 0))), Eq(_x, 0))), Is.EqualTo(_yes), "the left side is false for 0 alone");
  });

  [Test]
  public void WhatTheLeftSideLeavesOpen_IsAsked() => Assert.Multiple(() => {
    foreach (var condition in new[] {
      Or(And(Eq(_y, 1), Eq(_x, 0)), Eq(_x, 0)), And(Or(Eq(_y, 1), Eq(_x, 0)), Eq(_x, 0)), Or(Eq(_x, 0), Eq(_x, 1)), Or(Eq(_x, 0), Eq(_y, 0)),
      Or(Bin(IrBinaryOp.Less, R(_x), I(0)), Bin(IrBinaryOp.Less, R(_x), I(0))),
      // The call may write anything; what the right side binds is not followed.
      Or(And(Eq(_x, 0), _call), Eq(_x, 0)), Or(Eq(_x, 0), And(_call, Eq(_x, 0))), Or(Eq(_x, 0), Bin(IrBinaryOp.Equal, new IrBind(_x, I(4)), I(0)))
    })
      Assert.That(Folded(condition), Is.SameAs(condition), IrPrinter.Print(new IrModule("M", [Function("f", IrType.Bool, [_x, _y], new IrReturn(condition))])));
  });

  /// <summary>A variable the left side binds is its value, unless it was read before or its value reads it.</summary>
  [Test]
  public void AVariableTheLeftSideBinds_StandsForItsValue() => Assert.Multiple(() => {
    IrExpr Bound(IrExpr value) => Bin(IrBinaryOp.Equal, new IrBind(_x, value), I(0));
    Assert.That(Folded(Or(Bound(R(_y)), Eq(_y, 0))), Is.EqualTo(Bound(R(_y))));
    Assert.That(Folded(Or(Bound(R(_y)), Eq(_x, 0))), Is.EqualTo(Bound(R(_y))));
    foreach (var condition in new[] {
      Or(Or(Eq(_x, 0), Bound(R(_y))), Eq(_x, 0)), Or(Bound(Bin(IrBinaryOp.Add, R(_x), I(1))), Eq(_x, 0)), Or(Or(Bound(R(_y)), Bound(I(3))), Eq(_x, 0))
    })
      Assert.That(Folded(condition), Is.SameAs(condition));
  });

  /// <summary>A left side that may trap still runs: what is false behind it is not written in its place.</summary>
  [Test]
  public void AnAnswerBehindASideThatMayTrap_KeepsTheTest() {
    var traps = Bin(IrBinaryOp.Equal, Bin(IrBinaryOp.Divide, I(6), R(_x)), I(0));
    var condition = And(traps, Not(traps));
    Assert.That(Folded(condition), Is.SameAs(condition));
    Assert.That(Folded(Or(traps, traps)), Is.EqualTo(traps));
  }

  [Test]
  public void ATextThatMustBeThere_IsTestedOnce() {
    const string source = """
      class Algorithm { constructor(name) { this.name = name; } }
      export function f(k) {
        const a = new Algorithm(k === 0 ? null : k === 1 ? '' : 'AES');
        if (!a.name || typeof a.name !== 'string') return -1;
        return a.name.length;
      }
      """;
    var text = string.Join("\n", GoFixtures.Translate(JavaScriptFrontend.Import("Names.mjs", source).Module!).Files!.Select(file => file.Content));
    Assert.That(text, Does.Not.Contain("\"object\"").And.Not.Contain("\"string\"").And.Not.Contain("a.Name == nil"));
  }

  /// <summary>
  /// Drawn conditions of a few tests that repeat, of calls that change what they ask, bindings and choices of texts: each
  /// answers, and leaves the variables behind, as it did.
  /// </summary>
  [Test]
  public void DrawnConditions_AnswerAsBefore() {
    var draw = new Random(4034);
    var state = new IrGlobal("state", IrType.I32, I(0));
    var changed = 0;
    for (var round = 0; round < 120; ++round) {
      // Every other round has one test twice, with something that may change its answer between them.
      var test = Condition(0);
      var condition = round % 2 == 0 ? Condition(3) : Or(Or(And(test, Condition(1)), test), And(Between(), Not(test)));
      var answer = L("answer", IrType.I32);
      var module = new IrModule("M", [
        Function("f", IrType.I32, [_x, _y, _t], new IrGlobalAssign(state, R(_x)), new IrDeclare(answer, Choice(condition, I(1000), I(0))),
          new IrReturn(Bin(IrBinaryOp.Add, R(answer), Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(_x), I(100)), Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(_y), I(10)), new IrGlobalRef(state)))))),
        Function("next", IrType.I32, [], new IrGlobalAssign(state, Bin(IrBinaryOp.And, Bin(IrBinaryOp.Add, new IrGlobalRef(state), I(1)), I(3))), new IrReturn(new IrGlobalRef(state)))
      ]) { Globals = [state] };
      Assert.That(IrVerifier.Verify(module), Is.Empty);
      var decided = GoDecidedConditions.Run(module);
      Assert.That(IrVerifier.Verify(decided), Is.Empty);
      if (ReferenceEquals(decided, module))
        continue;

      ++changed;
      for (var arguments = 0; arguments < 18; ++arguments) {
        object[] given = [arguments % 3, arguments / 3 % 3, arguments >= 9];
        Assert.That(IrInterpreter.Call(decided, "f", given), Is.EqualTo(IrInterpreter.Call(module, "f", given)), $"{round}: {string.Join(", ", given)}\n{IrPrinter.Print(module)}");
      }
    }

    Assert.That(changed, Is.GreaterThan(25));

    IrExpr Condition(int depth) => draw.Next(depth > 0 ? 9 : 3) switch {
      0 => Bin(draw.Next(2) == 0 ? IrBinaryOp.Equal : IrBinaryOp.NotEqual, Number(), I(draw.Next(2))),
      1 => R(_t),
      2 => Bin(IrBinaryOp.Equal, new IrGlobalRef(state), I(draw.Next(2))),
      3 => Not(Condition(depth - 1)),
      4 => Same(Choice(Condition(depth - 1), Text("a"), Choice(R(_t), Text("b"), Text("c"))), Text(draw.Next(2) == 0 ? "b" : "c")),
      5 or 6 => And(Condition(depth - 1), Condition(depth - 1)),
      _ => Or(Condition(depth - 1), Condition(depth - 1))
    };

    IrExpr Between() => Bin(IrBinaryOp.LessOrEqual, draw.Next(4) switch {
      0 => new IrCall("next", IrType.I32, []),
      1 => new IrBind(_x, R(_y)),
      2 => new IrBind(_y, new IrGlobalRef(state)),
      _ => R(_x)
    }, I(3));

    IrExpr Number() => draw.Next(12) switch {
      0 => new IrCall("next", IrType.I32, []),
      1 => new IrBind(_x, R(_y)),
      2 => new IrBind(_y, new IrGlobalRef(state)),
      < 8 => R(_x),
      _ => R(_y)
    };
  }

}
