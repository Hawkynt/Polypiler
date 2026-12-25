using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Conditions that are a constant truth value are not written in Go, nor what they switch off (#3113).
/// The packages are built and run in <c>tests/features/lang/go/be-go-decided-conditions.feature</c>.
/// </summary>
[TestFixture]
public sealed class DecidedConditionTests {

  private static readonly IrLocal _x = L("x", IrType.I32);

  private static readonly IrLocal _y = L("y", IrType.I32);

  private static readonly IrLocal _t = L("t", IrType.Bool);

  private static readonly IrConst _yes = C(IrType.Bool, 1);

  private static readonly IrConst _no = C(IrType.Bool, 0);

  private static readonly IrExpr _call = new IrCall("g", IrType.Bool, [R(_x)]);

  private static readonly IrExpr _trap = Bin(IrBinaryOp.Equal, Bin(IrBinaryOp.Divide, I(1), R(_x)), I(1));

  private static IrBinary And(IrExpr left, IrExpr right) => Bin(IrBinaryOp.LogicalAnd, left, right);

  private static IrBinary Or(IrExpr left, IrExpr right) => Bin(IrBinaryOp.LogicalOr, left, right);

  private static IrUnary Not(IrExpr value) => new(IrUnaryOp.LogicalNot, value);

  private static IrAssign Set(long value) => new(_x, I(value));

  private static IrModule Module(IrType result, params IrStmt[] body)
    => new("M", [Function("f", result, [_x, _t], body), Function("g", IrType.Bool, [_x], new IrReturn(Bin(IrBinaryOp.Greater, R(_x), I(0))))]);

  /// <summary>The body of <c>f</c> once folded, as the IR writes it.</summary>
  private static IrBlock Folded(params IrStmt[] body) => GoDecidedConditions.Run(Module(IrType.I32, body)).Functions[0].Body;

  private static IrExpr Folded(IrExpr value) => ((IrReturn)GoDecidedConditions.Run(Module(value.Type, new IrReturn(value))).Functions[0].Body.Statements.Single()).Value!;

  /// <summary>The Go of the body of <c>f</c>, whose result nothing but the last <c>return</c> gives.</summary>
  private static string Text(params IrStmt[] body) {
    var text = Emit(GoDecidedConditions.Run(Module(IrType.I32, body)));
    var start = text.IndexOf("func F(", StringComparison.Ordinal);
    return text[start..text.IndexOf("\n}\n", start, StringComparison.Ordinal)].Split(" {\n", 2)[1];
  }

  private static readonly IrReturn _end = new(R(_x));

  [Test]
  public void AnOperandThatIsConstant_IsNotTested() => Assert.Multiple(() => {
    Assert.That(Folded(Not(_yes)), Is.EqualTo(_no));
    Assert.That(Folded(Not(_no)), Is.EqualTo(_yes));
    foreach (var value in new[] { R(_t), _call, _trap }) {
      Assert.That(Folded(And(_yes, value)), Is.SameAs(value));
      Assert.That(Folded(And(_no, value)), Is.EqualTo(_no));
      Assert.That(Folded(Or(_no, value)), Is.SameAs(value));
      Assert.That(Folded(Or(_yes, value)), Is.EqualTo(_yes));
      Assert.That(Folded(And(value, _yes)), Is.SameAs(value));
      Assert.That(Folded(Or(value, _no)), Is.SameAs(value));
    }
  });

  /// <summary>What an argument that is always the same leaves of <c>if (positions === 0)</c>.</summary>
  [Test]
  public void AComparisonOfConstants_IsItsAnswer() => Assert.Multiple(() => {
    foreach (var (op, below, same, above) in new[] {
      (IrBinaryOp.Equal, _no, _yes, _no), (IrBinaryOp.NotEqual, _yes, _no, _yes), (IrBinaryOp.Less, _yes, _no, _no),
      (IrBinaryOp.LessOrEqual, _yes, _yes, _no), (IrBinaryOp.Greater, _no, _no, _yes), (IrBinaryOp.GreaterOrEqual, _no, _yes, _yes)
    }) {
      Assert.That(Folded(Bin(op, I(-1), I(0))), Is.EqualTo(below), $"{op} below");
      Assert.That(Folded(Bin(op, I(0), I(0))), Is.EqualTo(same), $"{op} same");
      Assert.That(Folded(Bin(op, I(1), I(0))), Is.EqualTo(above), $"{op} above");
    }

    Assert.That(Folded(Bin(IrBinaryOp.Greater, C(IrType.U32, uint.MaxValue), C(IrType.U32, 1))), Is.EqualTo(_yes), "unsigned");
    Assert.That(Folded(Bin(IrBinaryOp.Equal, F64(double.NaN), F64(double.NaN))), Is.EqualTo(_no), "no number equals itself");
    Assert.That(Folded(Bin(IrBinaryOp.Equal, F64(-0.0), F64(0))), Is.EqualTo(_yes), "both zeros");
    Assert.That(Folded(Bin(IrBinaryOp.Equal, R(_x), I(0))), Is.EqualTo(Bin(IrBinaryOp.Equal, R(_x), I(0))), "a variable");
    Assert.That(Folded(And(Bin(IrBinaryOp.GreaterOrEqual, I(0), I(0)), R(_t))), Is.EqualTo(R(_t)), "inside a condition");
  });

  [Test]
  public void AnAnswerThatIsConstant_StillRunsWhatCallsOrMayTrap() => Assert.Multiple(() => {
    Assert.That(Folded(And(R(_t), _no)), Is.EqualTo(_no));
    Assert.That(Folded(Or(R(_t), _yes)), Is.EqualTo(_yes));
    foreach (var value in new[] { _call, _trap }) {
      Assert.That(Folded(And(value, _no)), Is.EqualTo(And(value, _no)));
      Assert.That(Folded(Or(value, _yes)), Is.EqualTo(Or(value, _yes)));
    }
  });

  [Test]
  public void OtherOperators_AreLeftAlone() => Assert.Multiple(() => {
    Assert.That(Folded(Not(R(_t))), Is.EqualTo(Not(R(_t))));
    Assert.That(Folded(And(R(_t), R(_t))), Is.EqualTo(And(R(_t), R(_t))));
    Assert.That(Folded(new IrUnary(IrUnaryOp.Negate, I(1))), Is.EqualTo(new IrUnary(IrUnaryOp.Negate, I(1))));
    Assert.That(Folded(Bin(IrBinaryOp.Add, I(1), I(0))), Is.EqualTo(Bin(IrBinaryOp.Add, I(1), I(0))));
    Assert.That(Folded(new IrConditional(R(_t), I(1), I(2))), Is.EqualTo(new IrConditional(R(_t), I(1), I(2))));
  });

  [Test]
  public void AChoiceOnAConstant_IsItsAlternative_AlsoInsideACall() => Assert.Multiple(() => {
    Assert.That(Folded(new IrConditional(Not(_no), R(_x), I(0))), Is.EqualTo(R(_x)));
    Assert.That(Folded(new IrConditional(_no, R(_x), I(0))), Is.EqualTo(I(0)));
    Assert.That(((IrCall)Folded(new IrCall("g", IrType.Bool, [new IrConditional(And(_yes, _yes), I(4), I(5))]))).Arguments, Is.EqualTo(new[] { I(4) }));
  });

  [Test]
  public void AnIfOnAConstant_IsTheBranchItTakes() => Assert.Multiple(() => {
    Assert.That(Text(new IrIf(_yes, Block(Set(1)), null), _end), Is.EqualTo("\tx = 1\n\treturn x"));
    Assert.That(Text(new IrIf(_yes, Block(Set(1)), Block(Set(2))), _end), Is.EqualTo("\tx = 1\n\treturn x"));
    Assert.That(Text(new IrIf(_no, Block(Set(1)), Block(Set(2))), _end), Is.EqualTo("\tx = 2\n\treturn x"));
    Assert.That(Text(new IrIf(_no, Block(Set(1)), null), _end), Is.EqualTo("\treturn x"));
    Assert.That(Text(new IrIf(R(_t), Block(Set(1)), Block(new IrIf(_no, Block(Set(2)), null))), _end), Is.EqualTo("\tif t {\n\t\tx = 1\n\t}\n\treturn x"));
  });

  [Test]
  public void AVariableOfTheBranch_IsDeclaredAroundIt_WhereNoOtherHasItsName() {
    IrIf Declares(long value) => new(_yes, Block(new IrDeclare(_y, I(value)), new IrAssign(_x, Bin(IrBinaryOp.Add, R(_x), R(_y)))), null);
    Assert.Multiple(() => {
      Assert.That(Text(Declares(1), _end), Is.EqualTo("\tvar y int32 = 1\n\tx += y\n\treturn x"));
      Assert.That(Text(Declares(1), Declares(2), _end), Is.EqualTo("\t{\n\t\tvar y int32 = 1\n\t\tx += y\n\t}\n\t{\n\t\tvar y int32 = 2\n\t\tx += y\n\t}\n\treturn x"));
    });
  }

  /// <summary>The names a parameter, a loop, a handler and a closure bring are taken as well.</summary>
  [Test]
  public void ANameTakenElsewhere_KeepsTheBranchABlock() {
    var branch = new IrIf(_yes, Block(new IrDeclare(_y, I(1)), new IrAssign(_x, R(_y))), null);
    var items = L("l", IrType.List(IrType.I32));
    var caught = L("e", IrType.Object(IrExceptionClass.Exception));
    var handler = new IrIf(_yes, Block(new IrDeclare(caught, new IrNull(caught.Type))), null);
    IrStmt[] others = [
      new IrForEachCollection(R(items), EnumerationMode.Live, _y, null, Block(Set(3))),
      new IrExprStmt(new IrInvoke(IrType.I32, IrLambda.Of([], IrType.I32, [_y], Block(new IrDeclare(_y, I(2)), new IrReturn(R(_y)))), []))
    ];
    Assert.Multiple(() => {
      foreach (var other in others)
        Assert.That(Folded(branch, other).Statements[0], Is.InstanceOf<IrBlock>(), other.GetType().Name);

      Assert.That(Folded(handler, new IrTry(Block(Set(1)), [new IrCatch(IrExceptionClass.Exception, caught, null, Block(Set(2)))], null)).Statements[0], Is.InstanceOf<IrBlock>());
      Assert.That(GoDecidedConditions.Run(new IrModule("M", [Function("f", IrType.Void, [_y], new IrIf(_yes, Block(new IrDeclare(_y, I(1))), null))])).Functions[0].Body.Statements[0], Is.InstanceOf<IrBlock>());
    });
  }

  [Test]
  public void WhatFollowsABranchThatLeaves_IsNotWritten() => Assert.Multiple(() => {
    Assert.That(Text(new IrIf(_yes, Block(new IrReturn(I(1))), null), Set(2), _end), Is.EqualTo("\treturn 1"));
    var both = new IrIf(R(_t), Block(new IrReturn(I(1))), Block(new IrBlock([new IrReturn(I(2))])));
    Assert.That(Folded(new IrIf(_yes, Block(both), null), _end).Statements, Has.Count.EqualTo(1));
    Assert.That(Folded(new IrIf(_yes, Block(new IrIf(R(_t), Block(new IrReturn(I(1))), null)), null), _end).Statements, Has.Count.EqualTo(2), "one that may not");
    Assert.That(Folded(new IrIf(_yes, Block(new IrIf(R(_t), Block(Set(1)), Block(new IrReturn(I(1))))), null), _end).Statements, Has.Count.EqualTo(2), "nor this one");
    foreach (IrStmt leaving in new IrStmt[] { new IrBreak(), new IrContinue() })
      Assert.That(((IrWhile)Folded(new IrWhile(R(_t), Block(new IrIf(_yes, Block(leaving), null), Set(2))), _end).Statements[0]).Body.Statements, Is.EqualTo(new[] { leaving }));
    Assert.That(Folded(new IrIf(_yes, Block(new IrThrow(new IrNull(IrType.Object(IrExceptionClass.Exception)))), null), _end).Statements, Has.Count.EqualTo(1));
    Assert.That(Folded(new IrTry(Block(Set(1)), [new IrCatch(IrExceptionClass.Exception, null, null, Block(new IrIf(_yes, Block(new IrRethrow()), null), Set(2)))], null)).Statements.Cast<IrTry>().Single().Catches[0].Body.Statements, Has.Count.EqualTo(1));
  });

  [Test]
  public void ALoopThatNeverRuns_IsLeftOut_OneThatAlwaysDoesStays() => Assert.Multiple(() => {
    Assert.That(Text(new IrWhile(_no, Block(Set(1))), _end), Is.EqualTo("\treturn x"));
    Assert.That(Text(new IrFor(And(_no, R(_t)), Block(Set(1)), Block(Set(2))), _end), Is.EqualTo("\treturn x"));
    Assert.That(Folded(new IrWhile(_yes, Block(Set(1)))).Statements.Single(), Is.InstanceOf<IrWhile>());
    Assert.That(Folded(new IrFor(_yes, Block(Set(1)), Block(Set(2)))).Statements.Single(), Is.InstanceOf<IrFor>());
  });

  [Test]
  public void EveryBodyOfAFunction_IsSeen() {
    var never = new IrIf(_no, Block(Set(1)), null);
    var lambda = IrLambda.Of([], IrType.I32, [], Block(never, new IrReturn(I(3))));
    Assert.Multiple(() => {
      Assert.That(((IrFor)Folded(new IrFor(R(_t), Block(never), Block(Set(2)))).Statements[0]).Body.Statements, Is.Empty);
      Assert.That(((IrSwitch)Folded(new IrSwitch(R(_x), [new IrSwitchSection([1], false, Block(never, new IrBreak()))])).Statements[0]).Sections[0].Body.Statements, Has.Count.EqualTo(1));
      Assert.That(((IrTry)Folded(new IrTry(Block(never), [], Block(Set(2)))).Statements[0]).Body.Statements, Is.Empty);
      Assert.That(((IrBlock)Folded(Block(never)).Statements[0]).Statements, Is.Empty);
      Assert.That(((IrLambda)((IrInvoke)Folded(new IrInvoke(IrType.I32, lambda, []))).Callee).Body.Statements, Has.Count.EqualTo(1));
      Assert.That(((IrBlockValue)Folded(new IrBlockValue(Block(never), new IrConditional(_yes, I(1), I(2))))).Value, Is.EqualTo(I(1)));
      Assert.That(((IrBlockValue)Folded(new IrBlockValue(Block(never), I(1)))).Body.Statements, Is.Empty);
    });
  }

  [Test]
  public void AGlobal_StartsWithTheAlternativeItTakes() {
    var global = new IrGlobal("G", IrType.I32, new IrConditional(_yes, I(1), I(2)));
    var other = new IrGlobal("H", IrType.I32, null);
    Assert.That(GoDecidedConditions.Run(new IrModule("M", []) { Globals = [global, other] }).Globals.Select(kept => kept.Initializer), Is.EqualTo(new IrExpr?[] { I(1), null }));
  }

  /// <summary>The statements the first value of a global needs (#3095) declare variables as those of a function do.</summary>
  [Test]
  public void TheStatementsOfAGlobal_AreDecidedAsThoseOfAFunction() {
    var branch = new IrIf(_yes, Block(new IrDeclare(_y, I(1))), null);
    IrBlock Started(params IrStmt[] body) {
      var global = new IrGlobal("G", IrType.I32, new IrBlockValue(Block(body), I(3)));
      return ((IrBlockValue)GoDecidedConditions.Run(new IrModule("M", []) { Globals = [global] }).Globals[0].Initializer!).Body;
    }

    Assert.Multiple(() => {
      Assert.That(Started(branch).Statements.Single(), Is.InstanceOf<IrDeclare>());
      Assert.That(Started(branch, branch).Statements, Is.All.InstanceOf<IrBlock>());
    });
  }

  /// <summary>Go refuses a variable nothing reads.</summary>
  [Test]
  public void AVariableOnlyTheDroppedCodeReads_IsNotDeclared()
    => Assert.That(Text(new IrDeclare(_y, I(7)), new IrIf(_no, Block(new IrAssign(_x, R(_y))), null), _end), Is.EqualTo("\treturn x"));

  [Test]
  public void AModuleWithoutSuchACondition_IsTheSame() {
    var module = Module(IrType.I32, new IrIf(R(_t), Block(Set(1)), null), new IrWhile(_yes, Block(new IrBreak())), _end);
    var once = GoDecidedConditions.Run(Module(IrType.I32, new IrIf(_yes, Block(Set(1)), null), _end));
    Assert.Multiple(() => {
      Assert.That(GoDecidedConditions.Run(module), Is.SameAs(module));
      Assert.That(GoDecidedConditions.Run(once), Is.SameAs(once));
      Assert.That(() => GoDecidedConditions.Run(null!), Throws.ArgumentNullException);
    });
  }

  [TestCase(null, null, false)]
  [TestCase("--opt", "default", false)]
  [TestCase("--opt", "none", true)]
  [TestCase("--disable-opt", "O0005", true)]
  [TestCase("--disable-opt", "O0030", false)]
  public void TheOptions_SwitchThePassOff(string? option, string? value, bool stays) {
    var options = new Dictionary<string, string> { ["--to"] = "go" };
    if (option is not null)
      options[option] = value!;

    var body = TranslateCommand.Legalize(Module(IrType.I32, new IrIf(_yes, Block(Set(1)), null), _end), options).Functions[0].Body;
    Assert.That(body.Statements[0] is IrIf, Is.EqualTo(stays));
    Assert.That(GoEmitter.DecidedConditions, Is.EqualTo(new PassEntry("O0005", "dead-code removal", PassStage.Target, PassKind.Optional)));
  }

  /// <summary>The passes over the legalized module put constants in where a function is only ever called with one.</summary>
  [Test]
  public void AConstantThePassesPutIn_IsNotWrittenEither() {
    var module = Module(IrType.I32, new IrIf(_yes, Block(Set(1)), null), _end);
    string Written(TargetPassOptions passes) => GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, passes).Files.Single(file => file.Path == "m.go").Content;
    Assert.Multiple(() => {
      Assert.That(Written(TargetPassOptions.Default), Does.Not.Contain("if true"));
      Assert.That(Written(TargetPassOptions.None), Does.Contain("if true"));
      Assert.That(Written(new TargetPassOptions { Disabled = new HashSet<string> { "O0005" } }), Does.Contain("if true"));
    });
  }

}
