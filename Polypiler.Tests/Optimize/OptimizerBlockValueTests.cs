using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// #2019: the rules of the optimizer look into a block value. <see cref="IrShape"/> and
/// <see cref="IrStatements"/> see the reads, writes and calls of its body; a rule applies beside it and
/// inside its value, but never moves, merges or drops one; and every function computes what it computed.
/// </summary>
[TestFixture]
public sealed class OptimizerBlockValueTests {

  private static readonly IrLocal X = new("x", IrType.I32);
  private static readonly IrLocal Y = new("y", IrType.I32);
  private static readonly IrLocal T = new("t", IrType.I32);
  private static readonly IrLocal A = new("a", IrType.I32);
  private static readonly IrLocal U = new("u", IrType.I32);
  private static readonly IrLocal Flag = new("flag", IrType.Bool);
  private static readonly IrGlobal Counter = new("counter", IrType.I32, new IrConst(IrType.I32, 0));

  private static IrExpr I(int value) => new IrConst(IrType.I32, value);

  private static IrExpr R(IrLocal local) => new IrLocalRef(local);

  private static IrExpr Add(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.Add, left, right);

  private static IrExpr Mul(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.Multiply, left, right);

  /// <summary><c>(t = x, x = x + 1, t)</c>: the old value of <c>x</c>, which is one more after it.</summary>
  private static IrBlockValue PostIncrement() => new(new IrBlock([new IrAssign(T, R(X)), new IrAssign(X, Add(R(X), I(1)))]), R(T));

  /// <summary><c>F(flag, a)</c> over <c>x = 5</c> and <c>y = 0</c>, returning <c>x * 100 + y</c>.</summary>
  private static IrModule Module(params IrStmt[] statements) => new("M", [
    new IrFunction("F", true, IrType.I32, [Flag, A], [X, Y, T, U], new IrBlock([
      new IrDeclare(X, I(5)),
      new IrDeclare(Y, I(0)),
      new IrDeclare(T, I(0)),
      .. statements,
      new IrReturn(Add(Mul(R(X), I(100)), R(Y)))
    ]))
  ], []) { Globals = [Counter] };

  /// <summary><c>a &lt; x ? a : x</c>, which O0120 takes for the minimum.</summary>
  private static IrExpr Smaller() => new IrConditional(new IrBinary(IrBinaryOp.Less, R(A), R(X)), R(A), R(X));

  private static IrFunction F(IrModule module) => module.Functions.Single(function => function.Name == "F");

  /// <summary>A prover that takes every candidate: the interpreter, not the proof, checks these tests.</summary>
  private sealed class Trusting : IRecognitionProver {
    public RecognitionProof Prove(string id, IrExpr before, IrExpr after, RuleContext context) => new(true, "trusted");
  }

  /// <summary>A rule that duplicates the left operand of a doubling, whatever it is: it may not take a block value along.</summary>
  private sealed class Doubling() : IrRule("O9998", "x * 2 as x + x") {
    public override bool TryApply(IrExpr expression, RuleContext context, [NotNullWhen(true)] out IrExpr? replacement) {
      replacement = expression is IrBinary { Op: IrBinaryOp.Multiply, Right: IrConst { Value: 2 } } doubling ? Add(doubling.Left, doubling.Left) : null;
      return replacement is not null;
    }
  }

  /// <summary>A rule that swaps two assignments to y and x, whatever they compute: it may not move a block value.</summary>
  private sealed class Swapping() : IrRule("O9999", "y = ...; x = ... swapped") {
    public override bool TryApply(IReadOnlyList<IrStmt> statements, int index, RuleContext context, [NotNullWhen(true)] out StatementRewrite? rewrite) {
      rewrite = index + 1 < statements.Count && statements[index] is IrAssign { Local.Name: "y" } first && statements[index + 1] is IrAssign { Local.Name: "x" } second
        ? new(2, [second, first]) : null;
      return rewrite is not null;
    }
  }

  /// <summary>Optimizes with every result verified, and checks that the module computes what it computed for both flags and a few arguments.</summary>
  private static OptimizationResult Optimized(IrModule module, RuleTable? rules = null) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var result = Optimizer.Run(module, new OptimizerOptions { Verify = true, Prover = new Trusting(), Rules = rules ?? RuleTable.Default });
    Assert.That(IrVerifier.Verify(result.Module), Is.Empty);
    foreach (var flag in new[] { true, false })
      foreach (var a in new[] { -1, 0, 3 })
        Assert.That(IrInterpreter.Call(result.Module, "F", [flag, a]), Is.EqualTo(IrInterpreter.Call(module, "F", [flag, a])), $"F({flag}, {a})");

    return result;
  }

  [Test]
  public void ARule_AppliesNextToABlockValue_AndLeavesItAsItIs() {
    var block = PostIncrement();
    var condition = new IrBinary(IrBinaryOp.LogicalAnd, R(Flag), new IrBinary(IrBinaryOp.Greater, block, I(2)));
    var result = Optimized(Module(new IrAssign(Y, Smaller()), new IrIf(condition, new IrBlock([new IrAssign(Y, I(1))]), null)));
    var body = F(result.Module).Body;
    Assert.That(body.Statements.OfType<IrAssign>().First(assign => assign.Local == Y).Value, Is.TypeOf<IrIntrinsic>().With.Property("Op").EqualTo(IrIntrinsicOp.Min));
    Assert.That(IrTree.Nodes(body).OfType<IrBlockValue>().Single(), Is.SameAs(block), "the block value is unchanged");
    Assert.That(result.Applications.Select(application => (application.Id, application.Function)), Is.EqualTo(new[] { ("O0120", "F") }));
  }

  [Test]
  public void ARule_AppliesInsideTheValueOfABlockValue() {
    var block = new IrBlockValue(new IrBlock([new IrAssign(X, Add(R(X), R(A)))]), Add(R(X), Smaller()));
    var result = Optimized(Module(new IrAssign(Y, Mul(block, I(3)))));
    var value = IrTree.Nodes(F(result.Module).Body).OfType<IrBlockValue>().Single();
    Assert.That(value.Body, Is.SameAs(block.Body), "the body is the same statements");
    Assert.That(value.Value, Is.TypeOf<IrBinary>().With.Property("Right").TypeOf<IrIntrinsic>(), "the minimum in the value is recognized");
  }

  /// <summary>A rewrite that would duplicate a block value or move one past its neighbour is not taken; the same rewrite without one is.</summary>
  [Test]
  public void ARewrite_ThatWouldTakeABlockValueAlong_IsNotTaken() {
    var rules = new RuleTable([new Doubling(), new Swapping()]);
    var block = PostIncrement();
    var held = Optimized(Module(new IrAssign(Y, Mul(block, I(2))), new IrAssign(X, Add(R(X), I(10)))), rules);
    Assert.That(held.Applications, Is.Empty);
    Assert.That(IrTree.Nodes(F(held.Module).Body).OfType<IrBlockValue>().Single(), Is.SameAs(block));
    var plain = Optimized(Module(new IrAssign(Y, Mul(R(A), I(2))), new IrAssign(X, Add(R(A), I(10)))), rules);
    Assert.That(plain.Applications.Select(application => application.Id), Is.EquivalentTo(new[] { "O9998", "O9999" }));
  }

  /// <summary>Test design, error path: a single-use temporary is not substituted into a body that writes it.</summary>
  [Test]
  public void ATemporary_IsNotSubstitutedIntoABodyThatWritesIt() {
    var block = new IrBlockValue(new IrBlock([new IrAssign(T, Add(R(T), I(1)))]), R(T));
    Optimized(Module(new IrAssign(T, R(A)), new IrAssign(Y, Mul(block, I(2)))));
  }

  [Test]
  public void ABlockValueThatOnlyReads_KeepsTheFunctionsResult() {
    var block = new IrBlockValue(new IrBlock([new IrDeclare(U, Add(R(A), I(1)))]), Add(R(U), Smaller()));
    Optimized(Module(new IrAssign(T, R(A)), new IrAssign(Y, Add(block, R(T)))));
  }

  [Test]
  public void AnEmptyBody_AndNestedBlockValues_KeepTheFunctionsResult() {
    var inner = new IrBlockValue(new IrBlock([new IrAssign(X, Add(R(X), I(1)))]), R(X));
    var outer = new IrBlockValue(new IrBlock([new IrAssign(T, inner)]), Add(R(T), I(0)));
    var empty = new IrBlockValue(new IrBlock([]), Smaller());
    var result = Optimized(Module(new IrAssign(Y, Add(outer, empty))));
    Assert.That(IrTree.Nodes(F(result.Module).Body).OfType<IrBlockValue>().Count(), Is.EqualTo(3));
  }

  [Test]
  public void ABodyThatCallsOrWritesAGlobal_KeepsTheFunctionsResult() {
    var bump = new IrFunction("Bump", false, IrType.I32, [], [], new IrBlock([
      new IrGlobalAssign(Counter, Add(new IrGlobalRef(Counter), I(1))), new IrReturn(new IrGlobalRef(Counter))
    ]));
    var calls = new IrBlockValue(new IrBlock([new IrExprStmt(new IrCall("Bump", IrType.I32, []))]), new IrGlobalRef(Counter));
    var writes = new IrBlockValue(new IrBlock([new IrGlobalAssign(Counter, I(7))]), new IrGlobalRef(Counter));
    var module = Module(new IrAssign(Y, Add(calls, Mul(writes, I(1)))), new IrAssign(X, new IrGlobalRef(Counter)));
    Optimized(module with { Functions = [.. module.Functions, bump] });
  }

  [Test]
  public void TheShapeOfAnExpression_SeesTheBodyOfABlockValue() {
    var call = new IrCall("G", IrType.I32, [R(A)]);
    var block = new IrBlockValue(new IrBlock([new IrExprStmt(call), new IrAssign(X, Add(R(X), I(1)))]), R(T));
    var expression = Add(block, R(Y));
    Assert.That(IrShape.Operands(block), Is.EqualTo(new[] { R(T) }));
    Assert.That(IrShape.Nodes(expression), Has.Member(call), "a call in the body counts");
    Assert.That(IrShape.Nodes(expression).ToList().IndexOf(call), Is.LessThan(IrShape.Nodes(expression).ToList().IndexOf(R(T))), "the body runs before the value");
    Assert.That(IrShape.Reads(expression, A), Is.True);
    Assert.That(IrShape.Locals(expression), Is.EquivalentTo(new[] { A, X, T, Y }));
    Assert.That(IrShape.IsSideEffectFree(new IrBlockValue(new IrBlock([]), I(1))), Is.False);
    Assert.That(IrShape.Size(expression), Is.EqualTo(IrShape.Nodes(expression).Count()));
    var rebuilt = (IrBlockValue)IrShape.With(block, [R(Y)]);
    Assert.That((rebuilt.Body, rebuilt.Value), Is.EqualTo((block.Body, R(Y))));
  }

  [Test]
  public void TheStatements_SeeWhatABodyWrites() {
    var block = new IrBlockValue(new IrBlock([new IrAssign(X, I(1)), new IrIf(R(Flag), new IrBlock([new IrAssign(T, I(2))]), null)]), R(T));
    var statement = new IrAssign(Y, block);
    Assert.That(IrStatements.Writes(statement), Is.EquivalentTo(new[] { Y, X, T }));
    Assert.That(IrStatements.Mentions(statement, X), Is.True);
    Assert.That(IrStatements.Mentions(statement, A), Is.False);
    Assert.That(IrStatements.Executed(statement).OfType<IrAssign>().Select(assign => assign.Local), Is.EqualTo(new[] { Y, X, T }));
    Assert.That(IrStatements.Jumps(statement), Is.False);
    var context = new RuleContext(F(Module(new IrDeclare(new IrLocal("k", IrType.I32), I(1)), statement)), RuleTarget.Neutral);
    Assert.That(context.IsStable(X), Is.False, "x is written in the body");
  }

  [Test]
  public void ASubstitution_ReachesIntoTheBody_OrIsRefusedWhereTheBodyWritesTheVariable() {
    var reads = new IrBlockValue(new IrBlock([new IrAssign(X, Add(R(A), I(1))), new IrIf(R(Flag), new IrBlock([new IrAssign(T, R(A))]), null)]), R(A));
    var substituted = (IrBlockValue)IrShape.Substitute(reads, A, I(9));
    Assert.That(IrShape.Reads(substituted, A), Is.False);
    Assert.That(substituted.Value, Is.EqualTo(I(9)));
    var writes = new IrBlockValue(new IrBlock([new IrAssign(A, I(1))]), R(A));
    Assert.That(() => IrShape.Substitute(Add(writes, I(1)), A, I(9)), Throws.InvalidOperationException.With.Message.Contains("'a'"));
    var untouched = new IrBlockValue(new IrBlock([new IrAssign(X, I(1))]), R(X));
    Assert.That(IrShape.Substitute(untouched, A, I(9)), Is.EqualTo(untouched));
  }

  /// <summary>Every function of the JavaScript block-value source computes, after the rules, what node computes for it.</summary>
  [Test]
  public void TheJavaScriptBlockValues_ComputeTheSame_AfterTheRules() {
    const string source = """
      let calls = 0;
      function f(t) { calls = calls + 1; return t; }
      export function drain(n) { let i = 0; let k = 0; while ((k = i * 2) < n) { i = i + 1; } return i * 100 + k; }
      export function comma(a) { let x = 0; const y = (x = a + 1, x * 3); return y + x; }
      export function inCall(a) { let x = 1; return Math.max(x, (x = a, x + 1)) * 10 + x; }
      export function folded(a) { let x = 0; const y = 2 + 3; const z = (x = a * 1, x + y); return z + x; }
      """;
    var imported = JavaScriptFrontend.Import("bv.mjs", source);
    Assert.That(imported.Diagnostics, Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    var result = Optimizer.Run(module, new OptimizerOptions { Verify = true, Prover = new Trusting() });
    var calls = new (string Function, double Argument, double Expected)[] {
      ("drain", 7.0, 408), ("drain", 0.0, 0), ("comma", 4.0, 20), ("inCall", 0.0, 10), ("inCall", 5.0, 65), ("folded", 2.0, 9)
    };
    foreach (var (function, argument, expected) in calls)
      Assert.That(IrInterpreter.Call(result.Module, function, [argument]), Is.EqualTo(expected), $"{function}({argument})");
  }

}
