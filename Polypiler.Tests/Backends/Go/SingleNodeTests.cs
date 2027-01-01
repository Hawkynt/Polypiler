using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Every node of a module in one place in front of the writer (<see cref="GoSingleNodes"/>), so that a read
/// proven in one place is not checked for what is open in another. <c>be-go-null.feature</c> compares what the
/// packages compute with node.
/// </summary>
[TestFixture]
public sealed class SingleNodeTests {

  private const string Check = "len(plyNotNilUint8s(d))";

  private static readonly IrLocal _d = L("d", IrType.Array(IrType.U8));
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _s = L("s", IrType.I32);

  private static IrExpr Length => new IrArrayLength(R(_d));

  private static IrStmt Add(IrExpr value) => new IrAssign(_s, Bin(IrBinaryOp.Add, R(_s), value));

  /// <summary>A function of an array that may be <c>null</c>, which nothing has shown to be one where the body starts.</summary>
  private static IrModule Module(params IrStmt[] body)
    => new("M", [Function("f", IrType.I32, [_d, _n], [new IrDeclare(_s, I(0)), new IrIf(new IrIsNull(R(_d)), Block(new IrAssign(_n, I(1))), null), .. body, new IrReturn(R(_s))])]);

  private static int Checks(IrModule module) => Regex.Count(Emit(module), Regex.Escape(Check));

  /// <summary>The nodes and statements that stand in more than one place; constants do not count.</summary>
  private static List<object> Shared(IrModule module) {
    var places = new List<object>();
    void Block(IrBlock block) => block.Statements.ToList().ForEach(Statement);
    void Statement(IrStmt statement) {
      if (statement is IrBlock block) {
        Block(block);
        return;
      }

      places.Add(statement);
      IrTree.Expressions(statement).ToList().ForEach(Value);
      IrTree.Blocks(statement).ToList().ForEach(Block);
    }

    void Value(IrExpr value) {
      if (value is IrConst)
        return;

      places.Add(value);
      if (value is IrLambda lambda)
        Block(lambda.Body);
      if (value is IrBlockValue inner)
        Block(inner.Body);
      IrTree.Operands(value).ToList().ForEach(Value);
    }

    module.Functions.ToList().ForEach(function => Block(function.Body));
    return [.. places.GroupBy(place => place, ReferenceEqualityComparer.Instance).Where(group => group.Count() > 1).Select(group => group.Key!)];
  }

  /// <summary>The module after the pass: well typed, printed as before and without a shared node.</summary>
  private static IrModule Separated(IrModule module) {
    Assert.That(Shared(module), Is.Not.Empty, "the case shares nothing");
    var separated = GoSingleNodes.Run(module);
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(separated), Is.Empty);
      Assert.That(IrPrinter.Print(separated), Is.EqualTo(IrPrinter.Print(module)));
      Assert.That(Shared(separated), Is.Empty);
    });
    return separated;
  }

  [Test]
  public void ALengthReadTwice_IsCheckedWhereNothingShowsTheArrayOnly() {
    var length = Length;
    Assert.That(Checks(Module(Add(length), Add(length))), Is.EqualTo(1));
  }

  [Test]
  public void ALengthReadTwice_IsWrittenAsTwoReadsOfTheirOwn() {
    var length = Length;
    Assert.That(Emit(Module(Add(length), Add(length))), Is.EqualTo(Emit(Module(Add(Length), Add(Length)))));
  }

  [Test]
  public void AReadNothingShows_KeepsItsCheckInEveryPlace() {
    var length = Length;
    IrStmt Either() => new IrIf(Bin(IrBinaryOp.Less, R(_n), I(5)), Block(Add(length)), Block(Add(length)));
    Assert.That(Checks(Module(Either())), Is.EqualTo(2));
  }

  [Test]
  public void AModuleThatSharesNothing_StaysTheOneItIs() {
    var module = Module(Add(Length), Add(Length), new IrIf(Bin(IrBinaryOp.Less, R(_n), I(5)), Block(Block(Add(Length))), null));
    Assert.That(GoSingleNodes.Run(module), Is.SameAs(module));
  }

  [Test]
  public void AConstant_StaysOne() {
    var five = I(5);
    var module = Module(Add(five), Add(five), Add(Bin(IrBinaryOp.Multiply, five, five)));
    Assert.That(GoSingleNodes.Run(module), Is.SameAs(module));
  }

  [Test]
  public void AFunctionThatSharesNothing_StaysBesideOneThatDoes() {
    var length = Length;
    var module = Module(Add(length), Add(length));
    var alone = Function("g", IrType.I32, [_n], new IrReturn(R(_n)));
    var separated = GoSingleNodes.Run(module with { Functions = [.. module.Functions, alone] });
    Assert.That(separated.Functions[1], Is.SameAs(alone));
    Assert.That(separated.Functions[0], Is.Not.SameAs(module.Functions[0]));
  }

  [Test]
  public void ANodeTwoFunctionsShare_IsCopied() {
    var read = R(_n);
    Separated(new("M", [Function("f", IrType.I32, [_n], new IrReturn(read)), Function("g", IrType.I32, [_n], new IrReturn(read))]));
  }

  private static IEnumerable<TestCaseData> Places() {
    static TestCaseData Case(string name, Func<IrStmt[]> body) => new TestCaseData(body).SetArgDisplayNames(name);
    yield return Case("a leaf in one value", () => { var read = R(_n); return [Add(Bin(IrBinaryOp.Multiply, read, read))]; });
    yield return Case("a tree in one value", () => { var twice = Bin(IrBinaryOp.Multiply, R(_n), I(2)); return [Add(Bin(IrBinaryOp.Subtract, twice, twice))]; });
    yield return Case("a tree three times", () => { var length = Length; return [Add(length), Add(length), Add(length)]; });
    yield return Case("a tree and a part of it", () => { var read = R(_n); var twice = Bin(IrBinaryOp.Multiply, read, I(2)); return [Add(twice), Add(read), Add(twice)]; });
    yield return Case("a statement", () => { var add = Add(I(1)); return [add, add]; });
    yield return Case("a block", () => { var block = Block(Add(R(_n))); return [new IrIf(Bin(IrBinaryOp.Less, R(_n), I(5)), block, block)]; });
    yield return Case("a break", () => {
      var leave = new IrBreak();
      return [new IrWhile(Bin(IrBinaryOp.Less, R(_s), I(5)), Block(new IrIf(Bin(IrBinaryOp.Less, R(_n), I(5)), Block(leave), null), Add(I(1)), leave))];
    });
    yield return Case("a condition and the body of a loop", () => {
      var step = Bin(IrBinaryOp.Add, R(_s), I(1));
      return [new IrWhile(Bin(IrBinaryOp.Less, step, I(5)), Block(new IrAssign(_s, step)))];
    });
    yield return Case("the body of a block value", () => { var read = R(_n); return [Add(new IrBlockValue(Block(Add(read)), Bin(IrBinaryOp.Add, read, I(1))))]; });
    yield return Case("a block value", () => { var value = new IrBlockValue(Block(Add(R(_n))), I(1)); return [Add(value), Add(value)]; });
  }

  [TestCaseSource(nameof(Places))]
  public void WhateverStandsTwice_IsCopiedAndComputesTheSame(Func<IrStmt[]> body) {
    var module = Module(body());
    var separated = Separated(module);
    foreach (var n in new[] { -1, 0, 4, 5, 9 })
      Assert.That(Outcome(separated, n), Is.EqualTo(Outcome(module, n)), $"n = {n}");
  }

  private static object? Outcome(IrModule module, int n) => IrInterpreter.Call(module, "f", [new byte[] { 1, 2, 3 }, n]);

  [Test]
  public void TheBodyOfAClosure_IsSeparatedAsWell() {
    var type = IrType.Function(new IrFunctionType([IrType.I32], IrType.I32));
    var (of, value) = (L("of", type), L("v", IrType.I32));
    var read = R(value);
    var lambda = new IrLambda(type, [], [value], [], Block(new IrReturn(Bin(IrBinaryOp.Multiply, read, read))));
    var module = new IrModule("M", [Function("f", IrType.I32, [_n], new IrDeclare(of, lambda), new IrReturn(new IrInvoke(IrType.I32, R(of), [R(_n)])))]);
    Assert.That(((IrLambda)((IrDeclare)Separated(module).Functions[0].Body.Statements[0]).Initializer!).Parameters, Is.EqualTo(lambda.Parameters));
  }

}
