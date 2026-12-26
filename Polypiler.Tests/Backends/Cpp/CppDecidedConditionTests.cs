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
      Assert.That(Text(Declares(1), _end), Is.EqualTo("  std::int32_t y = 1;\n  x = x ^ y;\n  return x;"));
      Assert.That(Text(Declares(1), Declares(2), _end), Is.EqualTo("  {\n    std::int32_t y = 1;\n    x = x ^ y;\n  }\n  {\n    std::int32_t y = 2;\n    x = x ^ y;\n  }\n  return x;"));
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

  /// <summary>The branches the writer leaves out, whether the pass ran or not.</summary>
  [Test]
  public void AnEmptyBranch_IsNotWritten_WhereTheOtherTestSaysAsMuch() {
    string Written(IrExpr condition, IrBlock then, IrBlock? otherwise) => Text(TargetPassOptions.None, new IrIf(condition, then, otherwise), _end).Replace("\n  return x;", "", StringComparison.Ordinal);
    var above = Bin(IrBinaryOp.Greater, R(_x), I(0));
    Assert.Multiple(() => {
      Assert.That(Written(R(_t), Block(Set(1)), Block()), Is.EqualTo("  if (t) {\n    x = 1;\n  }"));
      Assert.That(Written(R(_t), Block(), Block(Set(1))), Is.EqualTo("  if (!t) {\n    x = 1;\n  }"));
      Assert.That(Written(Not(R(_t)), Block(), Block(Set(1))), Is.EqualTo("  if (t) {\n    x = 1;\n  }"));
      Assert.That(Written(above, Block(), Block(Set(1), Set(2))), Is.EqualTo("  if (!(x > 0)) {\n    x = 1;\n    x = 2;\n  }"));
      Assert.That(Written(_call, Block(), Block()), Is.EqualTo("  if (g(x)) {\n  }"));
      Assert.That(Written(R(_t), Block(), Block(new IrIf(above, Block(Set(1)), Block(Set(2))))), Is.EqualTo("  if (t) {\n  } else if (x > 0) {\n    x = 1;\n  } else {\n    x = 2;\n  }"));
      Assert.That(Written(R(_t), Block(Set(1)), Block(new IrIf(above, Block(), Block(Set(2))))), Is.EqualTo("  if (t) {\n    x = 1;\n  } else if (!(x > 0)) {\n    x = 2;\n  }"));
    });
  }

}
