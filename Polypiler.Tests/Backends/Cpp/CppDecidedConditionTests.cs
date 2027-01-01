using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Conditions that are a constant truth value are not written in C++, nor what they switch off (#3451). The
/// programs are built and run in <c>tests/features/lang/cpp/be-cpp-decided-conditions.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppDecidedConditionTests {

  private static readonly IrLocal _x = L("x", IrType.I32);
  private static readonly IrLocal _y = L("y", IrType.I32);
  private static readonly IrLocal _t = L("t", IrType.Bool);
  private static readonly IrConst _yes = B(true);
  private static readonly IrConst _no = B(false);
  private static readonly IrExpr _call = new IrCall("g", IrType.Bool, [R(_x)]);
  private static readonly IrExpr _trap = Bin(IrBinaryOp.Equal, Bin(IrBinaryOp.Divide, I(1), R(_x)), I(1));
  private static readonly IrReturn _end = new(R(_x));

  private static IrBinary And(IrExpr left, IrExpr right) => new(IrBinaryOp.LogicalAnd, left, right);

  private static IrBinary Or(IrExpr left, IrExpr right) => new(IrBinaryOp.LogicalOr, left, right);

  private static IrUnary Not(IrExpr value) => new(IrUnaryOp.LogicalNot, value);

  private static IrAssign Set(long value) => new(_x, I(value));

  /// <summary><c>f(x, t)</c> with a body, and <c>g(x)</c>, which writes a global: a call of it has an effect.</summary>
  private static IrModule Module(IrType result, params IrStmt[] body) {
    var calls = new IrGlobal("calls", IrType.I32, I(0));
    return new("M", [Function("f", result, [_x, _t], body), Function("g", IrType.Bool, [_x], new IrGlobalAssign(calls, R(_x)), new IrReturn(Bin(IrBinaryOp.Greater, R(_x), I(0))))]) { Globals = [calls] };
  }

  private static IrModule Decided(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty, "before");
    var decided = CppDecidedConditions.Decide(module);
    Assert.That(IrVerifier.Verify(decided), Is.Empty, "after");
    return decided;
  }

  private static IReadOnlyList<IrStmt> Decided(params IrStmt[] body) => Decided(Module(IrType.I32, body)).Functions[0].Body.Statements;

  private static IrExpr Decided(IrExpr value) => ((IrReturn)Decided(Module(value.Type, new IrReturn(value))).Functions[0].Body.Statements.Single()).Value!;

  /// <summary>The C++ of the body of <c>f</c>, legalized as <c>translate</c> does.</summary>
  private static string Text(TargetPassOptions? passes, params IrStmt[] body) {
    var legalized = CppEmitter.Legalize(Module(IrType.I32, body), () => PrecomputedImplementations.Module, passes: passes);
    Assert.That(IrVerifier.Verify(legalized), Is.Empty);
    var source = CppEmitter.Emit(legalized).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
    var start = source.LastIndexOf("std::int32_t f(", StringComparison.Ordinal);
    return source[start..source.IndexOf("\n}\n", start, StringComparison.Ordinal)].Split(" {\n", 2)[1];
  }

  private static string Text(params IrStmt[] body) => Text(null, body);

  [Test]
  public void AnOperandThatIsConstant_IsNotTested() => Assert.Multiple(() => {
    Assert.That(Decided(Not(_yes)), Is.EqualTo(_no));
    Assert.That(Decided(Not(_no)), Is.EqualTo(_yes));
    foreach (var value in new[] { R(_t), _call, _trap }) {
      Assert.That(Decided(And(_yes, value)), Is.SameAs(value));
      Assert.That(Decided(And(value, _yes)), Is.SameAs(value));
      Assert.That(Decided(Or(_no, value)), Is.SameAs(value));
      Assert.That(Decided(Or(value, _no)), Is.SameAs(value));
      Assert.That(Decided(And(_no, value)), Is.EqualTo(_no));
      Assert.That(Decided(Or(_yes, value)), Is.EqualTo(_yes));
    }
  });

  [Test]
  public void AnAnswerThatIsConstant_StillRunsWhatCallsOrMayTrap() => Assert.Multiple(() => {
    Assert.That(Decided(And(R(_t), _no)), Is.EqualTo(_no));
    Assert.That(Decided(Or(R(_t), _yes)), Is.EqualTo(_yes));
    foreach (var value in new[] { _call, _trap }) {
      Assert.That(Decided(And(value, _no)), Is.EqualTo(And(value, _no)));
      Assert.That(Decided(Or(value, _yes)), Is.EqualTo(Or(value, _yes)));
    }
  });

  [Test]
  public void AComparisonOfConstants_IsItsAnswer() => Assert.Multiple(() => {
    foreach (var (op, below, same, above) in new[] {
      (IrBinaryOp.Equal, _no, _yes, _no), (IrBinaryOp.NotEqual, _yes, _no, _yes), (IrBinaryOp.Less, _yes, _no, _no),
      (IrBinaryOp.LessOrEqual, _yes, _yes, _no), (IrBinaryOp.Greater, _no, _no, _yes), (IrBinaryOp.GreaterOrEqual, _no, _yes, _yes)
    }) {
      Assert.That(Decided(Bin(op, I(-1), I(0))), Is.EqualTo(below), $"{op} below");
      Assert.That(Decided(Bin(op, I(0), I(0))), Is.EqualTo(same), $"{op} same");
      Assert.That(Decided(Bin(op, I(1), I(0))), Is.EqualTo(above), $"{op} above");
    }

    Assert.That(Decided(Bin(IrBinaryOp.Greater, U(uint.MaxValue), U(1))), Is.EqualTo(_yes), "unsigned");
    Assert.That(Decided(Bin(IrBinaryOp.Equal, F64(double.NaN), F64(double.NaN))), Is.EqualTo(_no), "no number equals itself");
    Assert.That(Decided(Bin(IrBinaryOp.Equal, F64(-0.0), F64(0))), Is.EqualTo(_yes), "both zeros");
  });

  [Test]
  public void WhatIsNoConditionOnAConstant_IsLeftAlone() => Assert.Multiple(() => {
    foreach (var value in new IrExpr[] { Not(R(_t)), And(R(_t), R(_t)), Bin(IrBinaryOp.Add, I(1), I(0)), new IrConditional(R(_t), I(1), I(2)), Bin(IrBinaryOp.Equal, R(_x), I(0)) })
      Assert.That(Decided(value), Is.SameAs(value));

    var module = Module(IrType.I32, new IrIf(R(_t), Block(Set(1)), null), _end);
    Assert.That(CppDecidedConditions.Decide(module), Is.SameAs(module));
  });

  [Test]
  public void AChoiceOnAConstant_IsItsAlternative_AlsoInsideACall() => Assert.Multiple(() => {
    Assert.That(Decided(new IrConditional(Not(_no), R(_x), I(0))), Is.EqualTo(R(_x)));
    Assert.That(Decided(new IrConditional(_no, R(_x), I(0))), Is.EqualTo(I(0)));
    Assert.That(((IrCall)Decided(new IrCall("g", IrType.Bool, [new IrConditional(And(_yes, _yes), I(4), I(5))]))).Arguments, Is.EqualTo(new[] { I(4) }));
  });

  [Test]
  public void AnIfOnAConstant_IsTheBranchItTakes() => Assert.Multiple(() => {
    Assert.That(Text(new IrIf(_yes, Block(Set(1)), null), _end), Is.EqualTo("  x = 1;\n  return x;"));
    Assert.That(Text(new IrIf(_yes, Block(Set(1)), Block(Set(2))), _end), Is.EqualTo("  x = 1;\n  return x;"));
    Assert.That(Text(new IrIf(_no, Block(Set(1)), Block(Set(2))), _end), Is.EqualTo("  x = 2;\n  return x;"));
    Assert.That(Text(new IrIf(_no, Block(Set(1)), null), _end), Is.EqualTo("  return x;"));
    Assert.That(Text(new IrIf(R(_t), Block(Set(1)), Block(new IrIf(_no, Block(Set(2)), null))), _end), Is.EqualTo("  if (t) {\n    x = 1;\n  }\n  return x;"));
    Assert.That(Text(Block(Block(), Block(Block())), _end), Is.EqualTo("  return x;"));
  });

  [Test]
  public void AVariableOfTheBranch_IsDeclaredAroundIt_WhereNoOtherHasItsName() {
    IrIf Declares(long value) => new(_yes, Block(new IrDeclare(_y, I(value)), new IrAssign(_x, Bin(IrBinaryOp.Xor, R(_x), R(_y)))), null);
    Assert.Multiple(() => {
      Assert.That(Text(Declares(1), _end), Is.EqualTo("  std::int32_t y = 1;\n  x ^= y;\n  return x;"));
      Assert.That(Text(Declares(1), Declares(2), _end), Is.EqualTo("  {\n    std::int32_t y = 1;\n    x ^= y;\n  }\n  {\n    std::int32_t y = 2;\n    x ^= y;\n  }\n  return x;"));
    });
  }

  /// <summary>The names a parameter, a loop, a handler, a resource and a closure bring are taken as well.</summary>
  [Test]
  public void ANameTakenElsewhere_KeepsTheBranchABlock() {
    var branch = new IrIf(_yes, Block(new IrDeclare(_y, I(1)), new IrAssign(_x, R(_y))), null);
    var items = L("l", IrType.List(IrType.I32));
    var caught = L("e", IrType.Object(IrExceptionClass.Exception));
    var sequence = L("q", IrType.Sequence(IrType.I32, true));
    IrStmt[] others = [
      new IrForEachCollection(R(items), EnumerationMode.Live, _y, null, Block(Set(3))),
      new IrForEachSequence(_y, R(sequence), Block(Set(3))),
      new IrUsing(_y, I(0), new IrMethod("Dispose", "Dispose", false), Block(Set(3))),
      new IrExprStmt(new IrInvoke(IrType.I32, IrLambda.Of([], IrType.I32, [_y], Block(new IrDeclare(_y, I(2)), new IrReturn(R(_y)))), []))
    ];
    IrBlock Body(IrLocal[] parameters, params IrStmt[] body)
      => CppDecidedConditions.Decide(new("M", [Function("f", IrType.Void, parameters, body)])).Functions[0].Body;
    Assert.Multiple(() => {
      Assert.That(Body([_x], branch).Statements[0], Is.InstanceOf<IrDeclare>(), "free");
      Assert.That(Body([_x, _y], branch).Statements[0], Is.InstanceOf<IrBlock>(), "parameter");
      foreach (var other in others)
        Assert.That(Body([_x, items, sequence], branch, other).Statements[0], Is.InstanceOf<IrBlock>(), other.GetType().Name);

      var handler = new IrIf(_yes, Block(new IrDeclare(caught, new IrNull(caught.Type))), null);
      Assert.That(Body([_x], handler, new IrTry(Block(Set(1)), [new IrCatch(IrExceptionClass.Exception, caught, null, Block(Set(2)))], null)).Statements[0], Is.InstanceOf<IrBlock>());
    });
  }

  [Test]
  public void WhatFollowsABranchThatLeaves_IsNotWritten() => Assert.Multiple(() => {
    Assert.That(Text(new IrIf(_yes, Block(new IrReturn(I(1))), null), Set(2), _end), Is.EqualTo("  return 1;"));
    Assert.That(Text(new IrIf(_no, Block(new IrReturn(I(1))), null), Set(2), _end), Is.EqualTo("  x = 2;\n  return x;"));
  });

  [Test]
  public void ALoopThatNeverRuns_IsNotWritten_OneThatAlwaysDoesStays() => Assert.Multiple(() => {
    Assert.That(Decided(new IrWhile(_no, Block(Set(1))), _end), Is.EqualTo(new[] { _end }));
    Assert.That(Decided(new IrFor(And(_no, R(_t)), Block(Set(1)), Block(Set(2))), _end), Is.EqualTo(new[] { _end }));
    Assert.That(Decided(new IrWhile(_yes, Block(Set(1))))[0], Is.InstanceOf<IrWhile>());
    Assert.That(Decided(new IrFor(_yes, Block(Set(1)), Block(Set(2))))[0], Is.InstanceOf<IrFor>());
  });

  [Test]
  public void EveryBodyOfAFunction_IsSeen() {
    var never = new IrIf(_no, Block(Set(1)), null);
    Assert.Multiple(() => {
      Assert.That(((IrFor)Decided(new IrFor(R(_t), Block(never), Block(Set(2))), _end)[0]).Body.Statements, Is.Empty);
      Assert.That(((IrSwitch)Decided(new IrSwitch(R(_x), [new IrSwitchSection([1], false, Block(never))]), _end)[0]).Sections[0].Body.Statements, Is.Empty);
      Assert.That(((IrTry)Decided(new IrTry(Block(never), [], Block(Set(2))), _end)[0]).Body.Statements, Is.Empty);
      Assert.That(((IrBlock)Decided(Block(never), _end)[0]).Statements, Is.Empty);
      Assert.That(((IrBlockValue)Decided(new IrBlockValue(Block(never), I(1)))).Body.Statements, Is.Empty);
      Assert.That(((IrBlockValue)Decided(new IrBlockValue(Block(Set(3)), new IrConditional(_yes, I(1), I(2))))).Value, Is.EqualTo(I(1)));
    });
  }

  /// <summary>A variable only the code left out names lives in no cell the closure shares any more.</summary>
  [Test]
  public void AClosure_CapturesWhatIsLeft() {
    var lambda = IrLambda.Of([], IrType.I32, [], Block(new IrIf(_no, Block(new IrReturn(R(_x))), null), new IrReturn(I(3))));
    var decided = (IrLambda)((IrInvoke)Decided(new IrInvoke(IrType.I32, lambda, []))).Callee;
    Assert.That(lambda.Captures, Is.EqualTo(new[] { _x }));
    Assert.That(decided.Captures, Is.Empty);
    Assert.That(decided.Body.Statements, Has.Count.EqualTo(1));
  }

  [Test]
  public void AVariableOnlyTheCodeLeftOutReads_IsNotDeclared_UnlessItsValueDoesSomething() => Assert.Multiple(() => {
    var reads = new IrIf(_no, Block(new IrAssign(_x, R(_y))), null);
    Assert.That(Text(new IrDeclare(_y, I(4)), reads, _end), Is.EqualTo("  return x;"));
    var flag = L("flag", IrType.Bool);
    Assert.That(Text(new IrDeclare(flag, _call), new IrIf(And(_no, R(flag)), Block(Set(1)), null), _end), Does.Contain("g(x)"));
  });

  /// <summary>O0005 does not see what a block value assigns, so a function that holds one keeps its variables.</summary>
  [Test]
  public void AVariableABlockValueAssigns_StaysDeclared() {
    var module = Module(IrType.I32, new IrDeclare(_y, I(0)), new IrReturn(new IrBlockValue(Block(new IrAssign(_y, I(1))), R(_x))));
    Assert.That(CppDecidedConditions.Tidy(module).Functions[0].Body.Statements, Has.Count.EqualTo(2));
    Assert.That(Text([.. module.Functions[0].Body.Statements]), Is.EqualTo("  return x;"), "the legalization puts the assignment in front of the statement, where nothing reads it");
  }

  /// <summary>A constructor that does nothing is dead code to call, but the call says how the object is made.</summary>
  [TestCase("public class Base { } public class Derived : Base { public int N; public Derived(int n) { this.N = n; } } public static class P { public static int F(int n) => new Derived(n).N; }", "Base()")]
  [TestCase("public class Failure : System.Exception { public int N; public Failure(int n) { this.N = n; } } public static class P { public static int F(int n) => new Failure(n).N; }", null)]
  [TestCase("public class Twice { public int N; public Twice() { } public Twice(int n) : this() { this.N = n; } } public static class P { public static int F(int n) => new Twice(n).N; }", "Twice()")]
  public void ACallOfAnotherConstructor_Stays(string source, string? call) {
    var legalized = Legalize(ImportCSharp(source), CppProfile.Cpp20);
    Assert.That(IrVerifier.Verify(legalized), Is.Empty);
    if (call is not null)
      Assert.That(CppEmitter.Emit(legalized).Select(file => file.Content), Has.Some.Contains($") : {call} {{"));
    Assert.That(Eval(legalized, legalized.Functions.Single(function => function.Name.EndsWith('F')).Name, 4), Is.EqualTo(4));
  }

  [Test]
  public void ThePass_CanBeSwitchedOff() {
    IrStmt[] body = [new IrIf(Or(R(_t), _no), Block(Set(1)), null), _end];
    Assert.Multiple(() => {
      Assert.That(Text(TargetPassOptions.Default, body), Does.Not.Contain("false"));
      Assert.That(Text(new TargetPassOptions { Disabled = new HashSet<string> { "O0001" } }, body), Does.Not.Contain("false"));
      Assert.That(Text(TargetPassOptions.None, body), Does.Contain("t || false"));
      Assert.That(Text(new TargetPassOptions { Disabled = new HashSet<string> { CppEmitter.DecidedConditions.Id } }, body), Does.Contain("t || false"));
    });
  }

  private static IrExpr? Compared(IrBinaryOp op, IrType type, long constant, IrExpr? left = null) {
    var comparison = Bin(op, left ?? R(L("v", type)), new IrConst(type, constant));
    return CppWideRanges.Answer(comparison) is { } answer ? B(answer) : null;
  }

  /// <summary>On the least and the most number of each type, and one inside of them (#4267).</summary>
  [Test]
  public void AComparisonWithTheEndOfAType_IsAnswered_OneInsideOfItIsNot() => Assert.Multiple(() => {
    foreach (var (type, least, most) in new[] {
      (IrType.U8, 0L, 255L), (IrType.I8, -128, 127), (IrType.U16, 0, 65535), (IrType.I16, -32768, 32767),
      (IrType.U32, 0, uint.MaxValue), (IrType.I32, int.MinValue, int.MaxValue), (IrType.U64, 0, -1), (IrType.I64, long.MinValue, long.MaxValue)
    }) {
      Assert.That(Compared(IrBinaryOp.Less, type, least), Is.EqualTo(_no), $"{type} < least");
      Assert.That(Compared(IrBinaryOp.GreaterOrEqual, type, least), Is.EqualTo(_yes), $"{type} >= least");
      Assert.That(Compared(IrBinaryOp.Greater, type, most), Is.EqualTo(_no), $"{type} > most");
      Assert.That(Compared(IrBinaryOp.LessOrEqual, type, most), Is.EqualTo(_yes), $"{type} <= most");
      foreach (var (op, value) in new[] {
        (IrBinaryOp.LessOrEqual, least), (IrBinaryOp.Greater, least), (IrBinaryOp.Less, least + 1), (IrBinaryOp.Equal, least), (IrBinaryOp.NotEqual, least),
        (IrBinaryOp.GreaterOrEqual, most), (IrBinaryOp.Less, most), (IrBinaryOp.Greater, most - 1), (IrBinaryOp.Equal, most), (IrBinaryOp.NotEqual, most)
      })
        Assert.That(Compared(op, type, value), Is.Null, $"{type} {op} {value}");
    }
  });

  [Test]
  public void AWidenedNumber_HasTheRangeOfWhatItWas() {
    IrExpr Wide(IrType type, params IrType[] through) => through.Aggregate((IrExpr)R(L("v", type)), (value, next) => new IrConvert(next, value));
    Assert.Multiple(() => {
      Assert.That(Compared(IrBinaryOp.Less, IrType.I32, 0, Wide(IrType.U8, IrType.I32)), Is.EqualTo(_no));
      Assert.That(Compared(IrBinaryOp.Equal, IrType.I32, -1, Wide(IrType.U8, IrType.I32)), Is.EqualTo(_no));
      Assert.That(Compared(IrBinaryOp.NotEqual, IrType.I32, 256, Wide(IrType.U8, IrType.I32)), Is.EqualTo(_yes));
      Assert.That(Compared(IrBinaryOp.Equal, IrType.I32, 255, Wide(IrType.U8, IrType.I32)), Is.Null);
      Assert.That(Compared(IrBinaryOp.Greater, IrType.I32, 255, Wide(IrType.U8, IrType.U16, IrType.I32)), Is.EqualTo(_no), "twice");
      Assert.That(Compared(IrBinaryOp.Greater, IrType.U32, 127, Wide(IrType.I8, IrType.U32)), Is.Null, "-1 is a large number");
      Assert.That(Compared(IrBinaryOp.Less, IrType.I8, 0, Wide(IrType.U8, IrType.I8)), Is.Null, "200 is a number below zero");
      Assert.That(Compared(IrBinaryOp.Less, IrType.I32, 0, Wide(IrType.F64, IrType.I32)), Is.Null, "of a float");
      Assert.That(CppWideRanges.Answer(Bin(IrBinaryOp.Less, F64(1), F64(0))), Is.Null, "floats");
      Assert.That(CppWideRanges.Answer(Bin(IrBinaryOp.Add, U(1), U(2))), Is.Null, "no comparison");
    });
  }

  [Test]
  public void ABranchTheTypesDecide_IsNotWritten() {
    var word = new IrConvert(IrType.U32, R(_x));
    Assert.Multiple(() => {
      Assert.That(Text(new IrIf(Bin(IrBinaryOp.Less, word, U(0)), Block(Set(1)), null), _end), Is.EqualTo("  return x;"));
      Assert.That(Text(new IrIf(Bin(IrBinaryOp.Less, word, U(0)), Block(Set(1)), Block(Set(2))), _end), Is.EqualTo("  x = 2;\n  return x;"));
      Assert.That(Text(new IrIf(Or(Bin(IrBinaryOp.Less, word, U(0)), R(_t)), Block(Set(1)), null), _end), Is.EqualTo("  if (t) {\n    x = 1;\n  }\n  return x;"));
      Assert.That(Text(new IrIf(Bin(IrBinaryOp.LessOrEqual, word, U(0)), Block(Set(1)), null), _end), Does.Contain("if ("));
      Assert.That(Text(TargetPassOptions.None, new IrIf(Bin(IrBinaryOp.Less, word, U(0)), Block(Set(1)), null), _end), Does.Contain("if (false)"));
    });
  }

  /// <summary>A counter only the test read is written and never read, which g++ warns of in the head of a loop as well.</summary>
  [Test]
  public void ACounterOnlyADecidedTestReads_IsMarked() {
    var down = L("d", IrType.U32);
    var loop = new IrFor(And(Bin(IrBinaryOp.GreaterOrEqual, R(down), U(0)), Bin(IrBinaryOp.Less, R(_x), I(12))), Block(new IrAssign(_x, Bin(IrBinaryOp.Add, R(_x), I(1)))), Block(new IrAssign(down, Bin(IrBinaryOp.Subtract, R(down), U(1)))));
    Assert.That(Text(new IrDeclare(down, U(4)), loop, _end), Does.StartWith("  for ([[maybe_unused]] std::uint32_t d = 4u; x < 12; --d) {\n"));
  }

  /// <summary>What the operands do is done in front of the branch, in their order.</summary>
  [Test]
  public void WhatADecidedTestDoes_IsStillDone() {
    IrExpr Called(long value) => new IrConvert(IrType.I32, new IrCall("h", IrType.U8, [I(value)]));
    var log = new IrGlobal("log", IrType.I32, I(0));
    IrModule Of(IrExpr test, IrBlock? otherwise) => new("M", [
      Function("f", IrType.I32, [_x], new IrIf(test, Block(Set(1)), otherwise), new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, new IrGlobalRef(log), I(10)), R(_x)))),
      Function("h", IrType.U8, [_y], new IrGlobalAssign(log, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, new IrGlobalRef(log), I(10)), R(_y))), new IrReturn(new IrConvert(IrType.U8, R(_y))))
    ]) { Globals = [log] };
    Assert.Multiple(() => {
      foreach (var (test, otherwise, count, result) in new (IrExpr, IrBlock?, int, int)[] {
        (Bin(IrBinaryOp.Less, Called(3), I(0)), null, 1, 37),
        (Bin(IrBinaryOp.Less, Called(3), I(0)), Block(Set(2)), 1, 32),
        (Bin(IrBinaryOp.GreaterOrEqual, Called(3), I(0)), Block(Set(2)), 1, 31),
        (Bin(IrBinaryOp.Greater, new IrConvert(IrType.I64, Called(3)), new IrConvert(IrType.I64, Called(4))), null, 0, 347)
      }) {
        var module = Of(test, otherwise);
        var decided = Decided(module);
        Assert.That(decided.Functions[0].Body.Statements.OfType<IrExprStmt>().Count(), Is.EqualTo(count));
        Assert.That(decided.Functions[0].Body.Statements.OfType<IrIf>().Count(), Is.EqualTo(1 - count));
        Assert.That(Eval(module, "f", 7), Is.EqualTo(result), "before");
        Assert.That(Eval(decided, "f", 7), Is.EqualTo(result), "after");
      }
    });
  }

  /// <summary>g++ warns of a conversion and of an element nobody reads (#4267).</summary>
  [Test]
  public void AValueNobodyReads_HasNoConversion_UnlessItMayTrap() {
    var items = L("a", IrType.Array(IrType.I32));
    var called = new IrCall("n", IrType.F64, [R(_x)]);
    var module = new IrModule("M", [
      Function("f", IrType.Void, [_x],
        new IrExprStmt(new IrConvert(IrType.F64, new IrConvert(IrType.I32, called, IrConversion.Saturate))),
        new IrExprStmt(new IrConvert(IrType.F64, new IrConvert(IrType.I32, called, IrConversion.Trap))),
        new IrDeclare(items, new IrNewArray(items.Type, I(2))),
        new IrExprStmt(new IrArrayLoad(R(items), I(1))),
        new IrExprStmt(new IrArrayLoad(R(items), R(_x)))),
      Function("n", IrType.F64, [_x], new IrReturn(new IrConvert(IrType.F64, R(_x))))
    ]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var source = CppEmitter.Emit(module).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
    var lines = source[source.LastIndexOf("void f(", StringComparison.Ordinal)..].Split('\n').Select(line => line.Trim()).ToList();
    Assert.Multiple(() => {
      Assert.That(lines[1], Is.EqualTo("n(x);"));
      Assert.That(lines[2], Does.Match(@"^ply_\w+<.*>\(n\(x\)\);$"));
      Assert.That(lines[4], Is.EqualTo("static_cast<void>(a[1]);"));
      Assert.That(lines[5], Is.EqualTo("ply_at(a, x);"));
    });
  }

  private static IrStrConst Word(string text) => new(text);

  private static IrIntrinsic IsText(IrExpr left, IrExpr right) => new(IrIntrinsicOp.StrEquals, IrType.Bool, [left, right]);

  /// <summary>A choice between two texts compared with a text is its condition (#4880), which still runs where it calls or may trap.</summary>
  [Test]
  public void AChoiceBetweenTwoTexts_ComparedWithAText_IsItsCondition() => Assert.Multiple(() => {
    foreach (var condition in new[] { R(_t), _call, _trap }) {
      var choice = new IrConditional(condition, Word("object"), Word("string"));
      Assert.That(Decided(IsText(choice, Word("object"))), Is.SameAs(condition));
      Assert.That(Decided(IsText(Word("object"), choice)), Is.SameAs(condition));
      Assert.That(Decided(IsText(choice, Word("string"))), Is.EqualTo(Not(condition)));
      Assert.That(Decided(IsText(Word("string"), choice)), Is.EqualTo(Not(condition)));
      Assert.That(Decided(Not(IsText(new IrConditional(Not(condition), Word("object"), Word("string")), Word("string")))), Is.EqualTo(Not(condition)), "no double negation");
    }
  });

  [Test]
  public void AlternativesThatAnswerAlike_LeaveTheConditionOnlyWithoutAnEffect() => Assert.Multiple(() => {
    foreach (var (one, other, answer) in new[] { ("a", "b", _no), ("c", "c", _yes) }) {
      Assert.That(Decided(IsText(new IrConditional(R(_t), Word(one), Word(other)), Word("c"))), Is.EqualTo(answer));
      foreach (var condition in new[] { _call, _trap }) {
        var kept = IsText(new IrConditional(condition, Word(one), Word(other)), Word("c"));
        Assert.That(Decided(kept), Is.SameAs(kept));
      }
    }
  });

  [Test]
  public void AChoiceOfOtherTexts_IsCompared() {
    var name = L("name", IrType.String);
    var (choice, chosen) = (new IrConditional(R(_t), Word("a"), Word("b")), new IrConditional(R(_t), R(name), Word("b")));
    Assert.Multiple(() => {
      foreach (var kept in new[] { IsText(chosen, Word("a")), IsText(new IrConditional(R(_t), Word("a"), R(name)), Word("a")), IsText(choice, R(name)), IsText(R(name), choice), IsText(R(name), Word("a")), IsText(choice, choice) }) {
        var module = new IrModule("M", [Function("f", IrType.Bool, [_t, name], new IrReturn(kept))]);
        Assert.That(Decided(module), Is.SameAs(module));
      }
    });
  }

  /// <summary>The branches the writer leaves out, whether the pass ran or not.</summary>
  [Test]
  public void AnEmptyBranch_IsNotWritten_WhereTheOtherTestSaysAsMuch() {
    string Written(IrExpr condition, IrBlock then, IrBlock? otherwise) => Text(TargetPassOptions.None, new IrIf(condition, then, otherwise), _end).Replace("\n  return x;", "", StringComparison.Ordinal);
    var above = Bin(IrBinaryOp.Greater, R(_x), I(0));
    Assert.Multiple(() => {
      Assert.That(Written(R(_t), Block(Set(1)), Block()), Is.EqualTo("  if (t) {\n    x = 1;\n  }"));
      Assert.That(Written(R(_t), Block(), Block(Set(1))), Is.EqualTo("  if (!t) {\n    x = 1;\n  }"));
      Assert.That(Written(Not(R(_t)), Block(), Block(Set(1))), Is.EqualTo("  if (t) {\n    x = 1;\n  }"));
      Assert.That(Written(above, Block(), Block(Set(1), Set(2))), Is.EqualTo("  if (x <= 0) {\n    x = 1;\n    x = 2;\n  }"));
      Assert.That(Written(_call, Block(), Block()), Is.EqualTo("  if (g(x)) {\n  }"));
      Assert.That(Written(R(_t), Block(), Block(new IrIf(above, Block(Set(1)), Block(Set(2))))), Is.EqualTo("  if (t) {\n  } else if (x > 0) {\n    x = 1;\n  } else {\n    x = 2;\n  }"));
      Assert.That(Written(R(_t), Block(Set(1)), Block(new IrIf(above, Block(), Block(Set(2))))), Is.EqualTo("  if (t) {\n    x = 1;\n  } else if (x <= 0) {\n    x = 2;\n  }"));
    });
  }

}
