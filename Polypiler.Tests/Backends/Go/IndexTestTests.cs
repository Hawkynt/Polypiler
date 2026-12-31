using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Tests of an index that always hold, <c>i &gt;= 0 &amp;&amp; i &lt; n</c> in a loop from 0 up to <c>n</c> (#4246). The
/// packages are built and run in <c>tests/features/lang/go/be-go-text-loops.feature</c>.
/// </summary>
[TestFixture]
public sealed class IndexTestTests {

  private static readonly IrLocal _s = L("s", IrType.String);

  private static readonly IrLocal _n = L("n", IrType.I32);

  private static readonly IrLocal _x = L("x", IrType.I32);

  private static readonly IrLocal _i = L("i", IrType.I32);

  private static readonly IrLocal _length = L("length", IrType.I32);

  private static readonly IrExpr _call = new IrCall("g", IrType.I32, []);

  private static readonly IrStmt _held = new IrDeclare(_length, Length(_s));

  private static IrIntrinsic Length(IrLocal text) => new(IrIntrinsicOp.StrLength, IrType.I32, [R(text)]);

  private static IrBinary Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);

  private static IrExpr Plus(IrExpr left, long right) => Bin(IrBinaryOp.Add, left, I(right));

  /// <summary><c>index &gt;= 0 &amp;&amp; index &lt; length</c>.</summary>
  private static IrBinary Inside(IrExpr index, IrExpr end) => Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.GreaterOrEqual, index, I(0)), Less(index, end));

  private static IrStmt If(IrExpr test) => new IrIf(test, Block(new IrAssign(_x, Plus(R(_x), 1))), null);

  private static IrStmt[] Loop(IrExpr start, IrExpr bound, params IrStmt[] body)
    => [new IrDeclare(_i, start), new IrFor(Less(R(_i), bound), Block(body), Block(new IrAssign(_i, Plus(R(_i), 1))))];

  private static IrModule Module(params IrStmt[] body)
    => new("M", [Function("f", IrType.I32, [_s, _n, _x], [.. body, new IrReturn(R(_x))]), new IrFunction("g", false, IrType.I32, [], [], Block(new IrReturn(I(1))))]);

  private static IrModule Run(params IrStmt[] body) => GoKnownBounds.WithoutTests(Module(body));

  /// <summary>What is left of the only test of an <c>if</c>: nothing, the start, the end or both.</summary>
  private static string Left(params IrStmt[] body) {
    var nodes = Run(body).Functions[0].Body;
    IEnumerable<IrStmt> All(IrBlock block) => block.Statements.SelectMany(statement => (statement is IrBlock inner ? [inner] : IrTree.Blocks(statement)).SelectMany(All).Prepend(statement));
    return All(nodes).OfType<IrIf>().Single(test => test.Then.Statements is [IrAssign]).Condition switch {
      IrConst { Value: 1 } => "none",
      IrBinary { Op: IrBinaryOp.LogicalAnd } => "both",
      IrBinary { Op: IrBinaryOp.GreaterOrEqual } => "start",
      IrBinary { Op: IrBinaryOp.Less } => "end",
      var other => other.ToString()
    };
  }

  [Test]
  public void WhatTheLoopHasAnswered_IsNotAsked() => Assert.Multiple(() => {
    Assert.That(Left([_held, .. Loop(I(0), R(_length), If(Inside(R(_i), R(_length))))]), Is.EqualTo("none"));
    Assert.That(Left([_held, .. Loop(I(0), R(_length), If(Less(R(_i), R(_length))))]), Is.EqualTo("none"));
    Assert.That(Left(Loop(I(0), R(_n), If(Inside(R(_i), R(_n))))), Is.EqualTo("none"), "an end that is no length");
  });

  /// <summary>One side of each: on the limit, just inside and just outside.</summary>
  [Test]
  public void EachSide_IsAskedAlone() => Assert.Multiple(() => {
    Assert.That(Left([_held, .. Loop(I(0), R(_length), If(Inside(Plus(R(_i), 1), R(_length))))]), Is.EqualTo("end"), "the next one");
    Assert.That(Left([_held, .. Loop(I(-1), R(_length), If(Inside(R(_i), R(_length))))]), Is.EqualTo("start"), "from -1");
    Assert.That(Left([_held, .. Loop(I(1), R(_length), If(Inside(R(_i), R(_length))))]), Is.EqualTo("none"), "from 1");
    Assert.That(Left([_held, .. Loop(I(0), R(_n), If(Inside(R(_i), R(_length))))]), Is.EqualTo("end"), "up to another number");
    Assert.That(Left([_held, .. Loop(I(0), R(_n), If(Less(R(_i), R(_length))))]), Is.EqualTo("end"));
    Assert.That(Left([_held, new IrDeclare(_i, _call), If(Inside(R(_i), R(_length)))]), Is.EqualTo("both"));
  });

  [Test]
  public void IntervalsAlone_AnswerIt() => Assert.Multiple(() => {
    Assert.That(Left(If(Inside(Bin(IrBinaryOp.And, R(_n), I(15)), I(16)))), Is.EqualTo("none"));
    Assert.That(Left(If(Inside(Bin(IrBinaryOp.And, R(_n), I(16)), I(16)))), Is.EqualTo("end"));
    Assert.That(Left(If(Inside(Bin(IrBinaryOp.And, R(_n), I(15)), I(15)))), Is.EqualTo("end"));
  });

  [Test]
  public void AnIndexThatCalls_IsEvaluated() => Assert.Multiple(() => {
    var masked = Bin(IrBinaryOp.And, _call, I(15));
    Assert.That(Left(If(Inside(masked, I(16)))), Is.EqualTo("both"));
    Assert.That(Left(_held, If(Less(masked, R(_length)))), Is.EqualTo("end"));
  });

  [Test]
  public void WhatIsNoTestOfAnIndex_Stays() {
    void Stays(IrExpr test, string why) {
      var module = Module([_held, .. Loop(I(0), R(_length), If(test))]);
      Assert.That(GoKnownBounds.WithoutTests(module), Is.SameAs(module), why);
    }

    Assert.Multiple(() => {
      Stays(Less(R(_i), R(_n)), "a number is no length");
      Stays(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.GreaterOrEqual, R(_i), I(1)), Less(R(_i), R(_n))), "from 1");
      Stays(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.GreaterOrEqual, R(_i), I(0)), Less(R(_x), R(_n))), "two numbers");
      Stays(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.GreaterOrEqual, R(_i), I(0)), Bin(IrBinaryOp.LessOrEqual, R(_i), R(_n))), "one more");
      Stays(Bin(IrBinaryOp.LogicalOr, Bin(IrBinaryOp.GreaterOrEqual, R(_i), I(0)), Less(R(_i), R(_n))), "either");
      var module = Module([_held, .. Loop(I(0), R(_length))]);
      Assert.That(GoKnownBounds.WithoutTests(module), Is.SameAs(module), "the condition of the loop");
    });
  }

  [Test]
  public void ALengthWrittenSince_IsAskedFor()
    => Assert.That(Left([_held, .. Loop(I(0), R(_length), new IrAssign(_length, _call), If(Less(R(_i), R(_length))))]), Is.EqualTo("end"));

  [Test]
  public void AModule_IsNeeded() => Assert.Throws<ArgumentNullException>(() => GoKnownBounds.WithoutTests(null!));

}
