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

  // #4562: go vet reports what stands behind a statement that leaves, whoever wrote it.
  [Test]
  public void WhatStandsBehindAnEnd_IsNotWritten() => Assert.Multiple(() => {
    var thrown = new IrThrow(new IrNull(IrType.Object(IrExceptionClass.Exception)));
    var both = new IrIf(R(_t), Block(new IrReturn(I(1))), Block(Block(thrown)));
    foreach (IrStmt leaving in new IrStmt[] { thrown, new IrReturn(I(1)), Block(thrown), both })
      Assert.That(Folded(leaving, Set(2), _end).Statements, Is.EqualTo(new[] { leaving }));
    foreach (IrStmt leaving in new IrStmt[] { new IrBreak(), new IrContinue() })
      Assert.That(((IrWhile)Folded(new IrWhile(R(_t), Block(leaving, Set(2))), _end).Statements[0]).Body.Statements, Is.EqualTo(new[] { leaving }));
    Assert.That(Folded(new IrIf(R(_t), Block(thrown), null), Set(2), _end).Statements, Has.Count.EqualTo(3), "one way goes on");
    var last = Module(IrType.I32, Set(1), thrown);
    Assert.That(GoDecidedConditions.Run(last), Is.SameAs(last));
  });

  // #4925: do { ...; break; } while (false) is how C# and C write a block that can be left early.
  [Test]
  public void ATestBehindABodyThatAlwaysLeaves_IsNotWritten() => Assert.Multiple(() => {
    var thrown = new IrThrow(new IrNull(IrType.Object(IrExceptionClass.Exception)));
    var inner = new IrWhile(R(_t), Block(new IrContinue()));
    foreach (var body in new[] { Block(Set(1), new IrBreak()), Block(new IrReturn(I(1))), Block(thrown), Block(new IrIf(R(_t), Block(new IrBreak()), Block(thrown))), Block(inner, new IrBreak()) })
      foreach (var test in new[] { _no, _call, R(_t) })
        Assert.That(Folded(new IrDoWhile(body, test), _end).Statements[0], Is.EqualTo(new IrDoWhile(body, _yes)));
    Assert.That(Text(new IrDoWhile(Block(Set(1), new IrBreak()), _no), _end), Is.EqualTo("\tfor {\n\t\tx = 1\n\t\tbreak\n\t}\n\treturn x"));
    var always = Module(IrType.I32, new IrDoWhile(Block(new IrBreak()), _yes), _end);
    Assert.That(GoDecidedConditions.Run(always), Is.SameAs(always));
  });

  [Test]
  public void ATestSomethingReaches_Stays() {
    var again = new IrIf(R(_t), Block(new IrContinue()), null);
    foreach (var body in new[] { Block(Set(1)), Block(again, new IrBreak()), Block(Block(again), new IrBreak()), Block(new IrContinue()), Block(new IrIf(R(_t), Block(new IrBreak()), null)) }) {
      var module = Module(IrType.I32, new IrDoWhile(body, _call), _end);
      Assert.That(GoDecidedConditions.Run(module), Is.SameAs(module));
    }
  }

  [Test]
  public void AYieldBehindAnEnd_StillMakesAnIterator() => Assert.Multiple(() => {
    var thrown = new IrThrow(new IrNull(IrType.Object(IrExceptionClass.Exception)));
    foreach (IrStmt yielding in new IrStmt[] { new IrYield(R(_x)), new IrYieldBreak(), Block(new IrYield(R(_x))), new IrWhile(R(_t), Block(new IrIf(R(_t), Block(new IrYield(R(_x))), null))) }) {
      var module = new IrModule("M", [Function("f", IrType.Sequence(IrType.I32, true), [_x, _t], thrown, yielding)]);
      Assert.That(GoDecidedConditions.Run(module), Is.SameAs(module));
    }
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

  private static IrGlobalRef Read(IrGlobal global) => new(global);

  private static IrBinary Sum(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  /// <summary>The module decided; valid before and after (#3294).</summary>
  private static IrModule Decided(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty, "before");
    var decided = GoDecidedConditions.Run(module);
    Assert.That(IrVerifier.Verify(decided), Is.Empty, "after");
    return decided;
  }

  /// <summary>A global whose first value changes is a new one: what names the old one would name none of the module (#3294).</summary>
  [Test]
  public void WhatNamesAGlobal_NamesTheNewOne() {
    var size = new IrGlobal("size", IrType.I32, new IrConditional(_yes, I(5), I(6)));
    var plain = new IrGlobal("plain", IrType.I32, I(1));
    var lambda = IrLambda.Of([], IrType.I32, [], Block(new IrReturn(Read(size))));
    var read = Function("read", IrType.I32, [], new IrReturn(Read(size)));
    var write = Function("write", IrType.I32, [_x], new IrGlobalAssign(size, Sum(Read(size), R(_x))), new IrReturn(Read(size)));
    var closure = Function("closure", IrType.I32, [], new IrReturn(new IrInvoke(IrType.I32, lambda, [])));
    var value = Function("value", IrType.I32, [], new IrReturn(new IrBlockValue(Block(new IrGlobalAssign(size, I(7))), Read(size))));
    var spliced = Function("spliced", IrType.I32, [], new IrIf(_yes, Block(new IrGlobalAssign(size, I(8))), null), new IrReturn(new IrConditional(_no, I(0), Read(size))));
    var other = Function("other", IrType.I32, [], new IrGlobalAssign(plain, I(2)), new IrReturn(Read(plain)));
    var step = Function("step", IrType.I32, [], new IrReturn(new IrStep(Read(size), true, false, false)));
    var decided = Decided(new IrModule("M", [read, write, closure, value, spliced, other, step]) { Globals = [size, plain] });
    object? Result(string name, params object[] arguments) => IrInterpreter.Call(decided, name, arguments);
    Assert.Multiple(() => {
      Assert.That(decided.Globals[0].Initializer, Is.EqualTo(I(5)));
      Assert.That(decided.Globals[1], Is.SameAs(plain));
      Assert.That(decided.Functions[5], Is.SameAs(other), "names no global that changed");
      Assert.That(Result("read"), Is.EqualTo(5));
      Assert.That(Result("write", -5), Is.Zero);
      Assert.That(Result("closure"), Is.EqualTo(5));
      Assert.That(Result("value"), Is.EqualTo(7));
      Assert.That(Result("spliced"), Is.EqualTo(8));
      Assert.That(Result("step"), Is.EqualTo(6));
    });
  }

  /// <summary>A later first value that reads such a global changes with it, decided itself or not (#3294).</summary>
  [Test]
  public void ALaterFirstValue_NamesTheNewOne() {
    var size = new IrGlobal("size", IrType.I32, new IrConditional(_yes, I(5), I(6)));
    var twice = new IrGlobal("twice", IrType.I32, Sum(Read(size), Read(size)));
    var chosen = new IrGlobal("chosen", IrType.I32, new IrConditional(_no, I(0), Sum(Read(twice), I(1))));
    var decided = Decided(new IrModule("M", [Function("f", IrType.I32, [], new IrReturn(Sum(Read(twice), Read(chosen))))]) { Globals = [size, twice, chosen] });
    Assert.That(IrInterpreter.Call(decided, "f", []), Is.EqualTo(21));
  }

  /// <summary>A class names the globals of its static fields itself, so the first values stay beside one (#3294).</summary>
  [Test]
  public void BesideAStaticField_TheFirstValuesStay_TheFunctionsAreDecided() {
    var size = new IrGlobal("size", IrType.I32, new IrConditional(_yes, I(5), I(6)));
    var limit = new IrGlobal("limit", IrType.I32, Sum(Read(size), I(1)));
    var type = new IrClassType("Box");
    type.Define([]);
    type.DefineMembers([], [], [], [limit]);
    var decided = Decided(new IrModule("M", [Function("f", IrType.I32, [], new IrReturn(new IrConditional(_yes, Read(limit), I(0))))]) { Globals = [size, limit], Types = [type] });
    Assert.Multiple(() => {
      Assert.That(decided.Globals[0], Is.SameAs(size));
      Assert.That(decided.Globals[1], Is.SameAs(limit));
      Assert.That(((IrReturn)decided.Functions[0].Body.Statements[0]).Value, Is.EqualTo(Read(limit)));
      Assert.That(IrInterpreter.Call(decided, "f", []), Is.EqualTo(6));
    });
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

  private static IrTry Guarded(IrBlock? last, IrStmt handler, params IrStmt[] body) => new(Block(body), [new IrCatch(IrExceptionClass.Exception, null, null, Block(handler))], last);

  // #4819: a jump alone in a try is the jump, in a try of its own as well; what stands behind it is left out.
  [Test]
  public void AJumpAloneInATry_IsTheJump() {
    var (stop, next) = (new IrBreak(), new IrContinue());
    IReadOnlyList<IrStmt> Loop(params IrStmt[] body) => ((IrWhile)Folded(new IrWhile(R(_t), Block(body)), _end).Statements[0]).Body.Statements;
    Assert.That(Loop(Guarded(null, Set(1), stop), Set(2)), Is.EqualTo(new IrStmt[] { stop }));
    Assert.That(Loop(Guarded(null, Set(1), Guarded(null, Set(3), next)), Set(2)), Is.EqualTo(new IrStmt[] { next }));
    Assert.That(Loop(Guarded(null, Set(1), Set(3), stop), Set(2)), Has.Count.EqualTo(2), "what runs in front of the jump may fail");
    Assert.That(Loop(Guarded(null, Set(1), Set(3)), Set(2)), Has.Count.EqualTo(2));
    Assert.That(Loop(Guarded(null, Set(1)), Set(2)), Has.Count.EqualTo(2));
  }

  // #4819: a finally runs on the way out, so its try stays; nothing behind it is reached either.
  [Test]
  public void AJumpAloneInATryWithAFinally_KeepsTheTry() {
    var body = ((IrWhile)Folded(new IrWhile(R(_t), Block(Guarded(Block(Set(4)), Set(1), new IrBreak()), Set(2))), _end).Statements[0]).Body.Statements;
    Assert.That(body, Has.Count.EqualTo(1).And.All.InstanceOf<IrTry>());

    var inner = ((IrWhile)Folded(new IrWhile(R(_t), Block(Guarded(null, Set(1), Guarded(Block(Set(4)), Set(3), new IrBreak())), Set(2))), _end).Statements[0]).Body.Statements;
    Assert.That(inner, Has.Count.EqualTo(2).And.All.Not.InstanceOf<IrBreak>(), "the finally may fail, and the handler around it runs on");
  }

  // #4819: the yield of a handler that never runs is what makes the function an iterator.
  [Test]
  public void AHandlerThatYields_StaysWithItsTry() {
    var body = ((IrWhile)Folded(new IrWhile(R(_t), Block(Guarded(null, new IrYield(R(_x)), new IrBreak()))), _end).Statements[0]).Body.Statements;
    Assert.That(body, Has.Count.EqualTo(1).And.All.InstanceOf<IrTry>());
  }

}
