using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using Polypiler.Cli;

namespace Polypiler.Tests.IR;

/// <summary>
/// O0030, the slice of the expression tree (#264): a conversion to an integer or a comparison of integral
/// float expressions is computed with integers, the same values for every input, and only where every
/// value of the tree lies inside 2^53.
/// </summary>
[TestFixture]
public sealed class IrIntegralFloatsTests {

  private static readonly IrLocal A = new("a", IrType.I32);
  private static readonly IrLocal B = new("b", IrType.U32);
  private static readonly IrLocal W = new("w", IrType.I64);
  private static readonly IrLocal D = new("d", IrType.F64);

  private static readonly int[] Ints = [0, 1, -1, 7, -7, 16, int.MaxValue, int.MinValue, 123456789];
  private static readonly uint[] Uints = [0, 1, 17, uint.MaxValue, 0x80000000];

  private static IrExpr F(IrLocal local) => new IrConvert(IrType.F64, new IrLocalRef(local));
  private static IrConst C(double value) => new(IrType.F64, IrOperators.Bits(IrType.F64, value));
  private static IrBinary Op(IrBinaryOp op, IrExpr left, IrExpr right) => new(op, left, right);

  /// <summary><c>R(a, b)</c>, which returns the expression.</summary>
  private static IrModule Returning(IrType type, IrExpr value) => new("M", [
    new IrFunction("R", true, type, [A, B], [], new IrBlock([new IrReturn(value)]))
  ]);

  /// <summary>The module lowered in both integer types: it verifies and computes what the floats computed, a trap included.</summary>
  private static IrModule Same(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    IrModule? big = null;
    foreach (var integer in new[] { IrType.BigInt, IrType.I64 }) {
      var lowered = IrIntegralFloats.Lower(module, integer);
      Assert.That(IrVerifier.Verify(lowered), Is.Empty, integer.ToString());
      foreach (var a in Ints)
        foreach (var b in Uints)
          Assert.That(Outcome(lowered, a, b), Is.EqualTo(Outcome(module, a, b)), $"{integer}: R({a}, {b})");
      big ??= lowered;
    }

    return big!;
  }

  private static string Outcome(IrModule module, int a, uint b) {
    try {
      return $"{IrInterpreter.Call(module, "R", [a, b])}";
    } catch (Exception exception) when (exception is not AssertionException) {
      return exception.GetType().Name;
    }
  }

  private static bool Integral(IrModule module) => IrTree.Nodes(module.Functions[0].Body).OfType<IrBinary>().All(binary => binary.Left.Type.Kind != IrTypeKind.F64);

  [Test]
  public void ASumOfProducts_ConvertedToAnInteger_IsComputedInIntegers() {
    // (int)(a * 16.0 + b - 3.0), as panama's indices are made.
    var value = Op(IrBinaryOp.Subtract, Op(IrBinaryOp.Add, Op(IrBinaryOp.Multiply, F(A), C(16)), F(B)), C(3));
    var lowered = Same(Returning(IrType.I32, new IrConvert(IrType.I32, value, IrConversion.Trap)));
    Assert.That(Integral(lowered), Is.True);
    Assert.That(IrTree.Nodes(lowered.Functions[0].Body).OfType<IrBigConst>().Select(constant => (long)constant.Value), Is.EqualTo(new long[] { 16, 3 }));
  }

  [Test]
  public void ARemainder_AndANegation_KeepTheSignOfTheDividend() {
    var value = Op(IrBinaryOp.Remainder, new IrUnary(IrUnaryOp.Negate, Op(IrBinaryOp.Add, F(A), C(6))), C(17));
    Assert.That(Integral(Same(Returning(IrType.I32, new IrConvert(IrType.I32, value, IrConversion.Trap)))), Is.True);
    // A divisor of the range [1, 2^32 - 1] cannot be 0, nor one of [-(2^31), -1].
    var unsigned = Op(IrBinaryOp.Remainder, F(A), Op(IrBinaryOp.Add, F(B), C(1)));
    Assert.That(Integral(Same(Returning(IrType.I64, new IrConvert(IrType.I64, unsigned, IrConversion.Trap)))), Is.True);
    var negative = Op(IrBinaryOp.Remainder, F(B), Op(IrBinaryOp.Subtract, C(-1), Op(IrBinaryOp.Remainder, F(B), C(1000))));
    Assert.That(Integral(Same(Returning(IrType.I64, new IrConvert(IrType.I64, negative, IrConversion.Trap)))), Is.True);
  }

  [Test]
  public void AComparison_OfIntegralTrees_ComparesIntegers() {
    foreach (var op in new[] { IrBinaryOp.Equal, IrBinaryOp.NotEqual, IrBinaryOp.Less, IrBinaryOp.LessOrEqual, IrBinaryOp.Greater, IrBinaryOp.GreaterOrEqual }) {
      var lowered = Same(Returning(IrType.Bool, Op(op, Op(IrBinaryOp.Subtract, F(A), C(1)), C(5))));
      Assert.That(Integral(lowered), Is.True, op.ToString());
    }

    // One side a leaf alone is a tree too, the other being an operation.
    Assert.That(Integral(Same(Returning(IrType.Bool, Op(IrBinaryOp.Less, F(B), Op(IrBinaryOp.Multiply, F(A), C(2)))))), Is.True);
  }

  [Test]
  public void ASaturation_TheTypeAlwaysHolds_IsAConversionOfAHeldValue_OneItMayNotHold_StaysAFloats() {
    var small = Op(IrBinaryOp.Remainder, F(A), C(17));
    var saturated = Returning(IrType.I32, new IrConvert(IrType.I32, small, IrConversion.Saturate));
    // A bigint the type holds is checked, a comparison, rather than wrapped, a mask; a machine integer is wrapped, which costs nothing.
    Assert.That(Same(saturated).Functions[0].Body.Statements[0] is IrReturn { Value: IrConvert { Contract: IrConversion.Trap, Operand.Type.Kind: IrTypeKind.BigInt } }, Is.True);
    Assert.That(IrIntegralFloats.Lower(saturated, IrType.I64).Functions[0].Body.Statements[0] is IrReturn { Value: IrConvert { Contract: IrConversion.Wrap } }, Is.True);
    var large = Op(IrBinaryOp.Multiply, F(A), C(16));
    var module = Returning(IrType.I32, new IrConvert(IrType.I32, large, IrConversion.Saturate));
    Assert.That(IrIntegralFloats.Lower(module, IrType.BigInt), Is.SameAs(module));
  }

  [Test]
  public void WhatMayRoundOrIsNoIntegralTree_StaysAsItIs() {
    var cases = new List<IrExpr> {
      // 2^53: the next integer is no double.
      Op(IrBinaryOp.Add, Op(IrBinaryOp.Multiply, F(A), C(4194304)), C(1)),
      Op(IrBinaryOp.Add, C(9007199254740992), F(A)),
      // A fraction, an infinity, a NaN.
      Op(IrBinaryOp.Add, F(A), C(0.5)),
      Op(IrBinaryOp.Add, F(A), C(double.PositiveInfinity)),
      Op(IrBinaryOp.Add, F(A), C(double.NaN)),
      // A division, and a remainder whose divisor may be 0.
      Op(IrBinaryOp.Divide, F(A), C(2)),
      Op(IrBinaryOp.Remainder, F(A), F(B)),
      Op(IrBinaryOp.Remainder, F(A), Op(IrBinaryOp.Subtract, F(B), C(1))),
      // A leaf that is no integer of 32 bits made a float, and an operator outside the tree.
      Op(IrBinaryOp.Add, F(W), C(1)),
      Op(IrBinaryOp.Add, new IrLocalRef(D), C(1)),
      Op(IrBinaryOp.Add, new IrConvert(IrType.F64, new IrConvert(IrType.F32, new IrLocalRef(A))), C(1)),
      new IrUnary(IrUnaryOp.Negate, new IrLocalRef(D)),
      // A choice with a branch that is none.
      Op(IrBinaryOp.Add, new IrConditional(new IrBinary(IrBinaryOp.Less, F(A), C(0)), F(A), C(0.5)), C(1)),
      Op(IrBinaryOp.Add, new IrConditional(new IrBinary(IrBinaryOp.Less, F(A), C(0)), C(0.5), F(A)), C(1))
    };
    foreach (var value in cases) {
      var module = new IrModule("M", [new IrFunction("R", true, IrType.I64, [A, B, W, D], [], new IrBlock([new IrReturn(new IrConvert(IrType.I64, value, IrConversion.Trap))]))]);
      Assert.That(IrVerifier.Verify(module), Is.Empty);
      Assert.That(IrIntegralFloats.Lower(module, IrType.BigInt), Is.SameAs(module), $"{value}");
    }

    // A float result, a conversion to a bigint and a leaf the type may not hold save nothing.
    foreach (var (type, value) in new (IrType, IrExpr)[] {
      (IrType.U32, new IrConvert(IrType.U32, F(A), IrConversion.Trap)),
      (IrType.F64, Op(IrBinaryOp.Add, F(A), C(1))),
      (IrType.BigInt, new IrConvert(IrType.BigInt, Op(IrBinaryOp.Add, F(A), C(1)), IrConversion.Trap)),
      (IrType.Bool, Op(IrBinaryOp.Less, Op(IrBinaryOp.Add, F(A), C(0.5)), C(1))),
      (IrType.Bool, Op(IrBinaryOp.Less, C(1), Op(IrBinaryOp.Add, F(A), C(0.5))))
    }) {
      var module = Returning(type, value);
      Assert.That(IrVerifier.Verify(module), Is.Empty, $"{value}");
      Assert.That(IrIntegralFloats.Lower(module, IrType.BigInt), Is.SameAs(module), $"{value}");
    }
  }

  [Test]
  public void AnIntegerMadeAFloat_AndBack_IsTheInteger_AndTwoCompareAsIntegers() {
    var back = Same(Returning(IrType.I32, new IrConvert(IrType.I32, F(A), IrConversion.Trap)));
    Assert.That(back.Functions[0].Body.Statements[0] is IrReturn { Value: IrLocalRef }, Is.True);
    var widened = Same(Returning(IrType.I64, new IrConvert(IrType.I64, F(B), IrConversion.Saturate)));
    Assert.That(widened.Functions[0].Body.Statements[0] is IrReturn { Value: IrConvert { Contract: IrConversion.Wrap, Operand: IrLocalRef } }, Is.True);
    Assert.That(Integral(Same(Returning(IrType.Bool, Op(IrBinaryOp.Less, F(A), F(B))))), Is.True);
  }

  [Test]
  public void TreesInNestedStatements_AndInTheirOperands_AreFound_ButNotInALambda() {
    var t = new IrLocal("t", IrType.I32);
    var tree = new IrConvert(IrType.I32, Op(IrBinaryOp.Add, F(A), C(1)), IrConversion.Trap);
    var lambda = IrLambda.Of([], IrType.I32, [], new IrBlock([new IrReturn(tree)]));
    var module = new IrModule("M", [new IrFunction("R", true, IrType.I32, [A, B], [t], new IrBlock([
      new IrDeclare(t, I(0)),
      new IrIf(new IrBinary(IrBinaryOp.Less, R(t), I(1)), new IrBlock([new IrBlock([new IrAssign(t, Add(tree, I(2)))])]), null),
      new IrExprStmt(lambda),
      new IrReturn(R(t))
    ]))]);
    var lowered = Same(module);
    Assert.That(IrTree.Nodes(lowered.Functions[0].Body).OfType<IrLambda>().Single(), Is.SameAs(lambda));
    Assert.That(IrTree.Nodes(lowered.Functions[0].Body).OfType<IrBigConst>(), Has.Exactly(1).Items);

    // An integral tree inside the leaf of another is lowered as well.
    var inner = new IrConvert(IrType.I32, Op(IrBinaryOp.Multiply, F(A), C(3)), IrConversion.Trap);
    var outer = new IrConvert(IrType.I32, Op(IrBinaryOp.Add, new IrConvert(IrType.F64, inner), C(1)), IrConversion.Trap);
    Assert.That(IrTree.Nodes(Same(Returning(IrType.I32, outer)).Functions[0].Body).OfType<IrBigConst>(), Has.Exactly(2).Items);

    static IrExpr R(IrLocal local) => new IrLocalRef(local);
    static IrConst I(long value) => new(IrType.I32, value);
    static IrBinary Add(IrExpr left, IrExpr right) => new(IrBinaryOp.Add, left, right);
  }

  /// <summary>Python's legalization runs it as O0030 by default, not at <c>--opt none</c> and not when it is switched off.</summary>
  [Test]
  public void PythonsLegalization_RunsItAsO0030_UnlessSwitchedOff() {
    var module = Returning(IrType.I32, new IrConvert(IrType.I32, Op(IrBinaryOp.Add, F(A), C(1)), IrConversion.Trap));
    int Big(TargetPassOptions? passes) {
      var legalized = PythonEmitter.Legalize(module, () => PrecomputedImplementations.Module, PythonProfile.Default, FloatMode.Accurate, null, passes);
      return IrTree.Nodes(legalized.Functions.Single(function => function.Name == "R").Body).OfType<IrBigConst>().Count();
    }

    Assert.That(Big(null), Is.EqualTo(1));
    Assert.That(Big(TargetPassOptions.Default), Is.EqualTo(1));
    Assert.That(Big(TargetPassOptions.None), Is.Zero);
    Assert.That(Big(new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } }), Is.Zero);
    Assert.That(PythonEmitter.IntegralFloats.Id, Is.EqualTo("O0030"));
  }

  private static IrLocal Float(string name) => new(name, IrType.F64);
  private static IrExpr Read(IrLocal local) => new IrLocalRef(local);
  private static IrExpr ToI32(IrExpr value) => new IrConvert(IrType.I32, value, IrConversion.Trap);
  private static IrBinary Less(IrExpr left, IrExpr right) => new(IrBinaryOp.Less, left, right);

  /// <summary>The types the lowering gave the variables of the first function.</summary>
  private static string Typed(IrModule module, IrType integer)
    => string.Join(" ", IrIntegralFloats.Lower(module, integer).Functions[0].Locals.Select(local => $"{local.Name}:{local.Type}"));

  [Test]
  public void AVariable_OnlyIntegralTreesWrite_IsAnInteger_ItsLoopToo() {
    // p = (a * 5) % 17; n = 0; while (n < 20) { p = (p + 1) % 17; n = n + 1; } return (int)(p * 2 + 1);
    var (p, n, q) = (Float("p"), Float("n"), Float("q"));
    var module = new IrModule("M", [new IrFunction("R", true, IrType.I32, [A, B], [p, n, q], new IrBlock([
      new IrDeclare(p, Op(IrBinaryOp.Remainder, Op(IrBinaryOp.Multiply, F(A), C(5)), C(17))),
      new IrDeclare(n, null),
      new IrExprStmt(IrLambda.Of([], IrType.I32, [], new IrBlock([new IrReturn(new IrConst(IrType.I32, 1))]))),
      new IrBlock([new IrDeclare(q, null), new IrAssign(q, Read(p))]),
      new IrAssign(n, C(0)),
      new IrWhile(Less(Read(n), C(20)), new IrBlock([
        new IrAssign(p, Op(IrBinaryOp.Remainder, Op(IrBinaryOp.Add, Read(p), C(1)), C(17))),
        new IrIf(Less(Read(p), C(3)), new IrBlock([new IrAssign(n, Op(IrBinaryOp.Add, Read(n), C(1)))]), new IrBlock([new IrAssign(n, Op(IrBinaryOp.Add, Read(n), C(2)))]))
      ])),
      new IrReturn(ToI32(Op(IrBinaryOp.Add, Op(IrBinaryOp.Multiply, Read(p), C(2)), C(1))))
    ]))]);
    // p settles at [-16, 16]; n grows with every round, until it leaves the web.
    Assert.That(Integral(Same(module)), Is.False);
    Assert.That(Typed(module, IrType.BigInt), Is.EqualTo("p:bigint n:f64 q:bigint"));
    Assert.That(Typed(module, IrType.I64), Is.EqualTo("p:i32 n:f64 q:i32"));
    var returned = IrIntegralFloats.Lower(module, IrType.BigInt).Functions[0].Body.Statements[^1];
    Assert.That(returned is IrReturn { Value: IrConvert { Contract: IrConversion.Trap, Operand.Type.Kind: IrTypeKind.BigInt } }, Is.True);
  }

  [Test]
  public void AVariable_ThatIsWrittenOtherwise_OrHoldsAFloat_StaysAFloat() {
    var p = Float("p");
    IrModule Module(params IrStmt[] statements) => new("M", [new IrFunction("R", true, IrType.I32, [A, B], [p], new IrBlock([
      new IrDeclare(p, F(A)), .. statements, new IrReturn(ToI32(Op(IrBinaryOp.Add, Read(p), C(1))))
    ]))]);
    var captured = IrLambda.Of([], IrType.Void, [], new IrBlock([new IrAssign(p, C(0.5))]));
    foreach (var module in new[] {
      Module(new IrAssign(p, C(0.5))),
      Module(new IrExprStmt(new IrStep(Read(p), true, false, false))),
      Module(new IrExprStmt(new IrInvoke(IrType.Void, captured, []))),
      Module(new IrFor(new IrConst(IrType.Bool, 0), new IrBlock([]), new IrBlock([])) { PerIteration = [p] }),
      Module(new IrForEachSequence(p, new IrConst(IrType.I32, 0), new IrBlock([]))),
      Module(new IrAssign(p, Op(IrBinaryOp.Divide, Read(p), C(2))))
    }) {
      Assert.That(Typed(module, IrType.BigInt), Is.EqualTo("p:f64"));
      Assert.That(IrVerifier.Verify(IrIntegralFloats.Lower(module, IrType.BigInt)), Is.Empty.Or.Not.Empty);
    }

    // A variable whose integer another variable is already takes a name of its own (#3344), and a variable inside a block value written there stays.
    var big = new IrLocal("p", IrType.BigInt);
    var clash = new IrModule("M", [new IrFunction("R", true, IrType.I32, [A, B], [p, big], new IrBlock([
      new IrDeclare(big, new IrBigConst(1)), new IrDeclare(p, F(A)), new IrReturn(ToI32(Op(IrBinaryOp.Add, Read(p), C(1))))
    ]))]);
    Assert.That(Typed(clash, IrType.BigInt), Is.EqualTo("p2:bigint p:bigint"));
    Assert.That(Typed(clash, IrType.I64), Is.EqualTo("p:i32 p:bigint"));
    var valued = new IrModule("M", [new IrFunction("R", true, IrType.I32, [A, B], [p], new IrBlock([
      new IrDeclare(p, F(A)),
      new IrExprStmt(new IrBlockValue(new IrBlock([new IrAssign(p, C(0.25))]), new IrConst(IrType.I32, 0))),
      new IrReturn(ToI32(Op(IrBinaryOp.Add, Read(p), C(1))))
    ]))]);
    Assert.That(Typed(valued, IrType.BigInt), Is.EqualTo("p:f64"));
  }

  /// <summary>
  /// Happy path, boundary and equivalence classes of #3344 (Cipher's cross.js KeccakF, whose lane index <c>i = 2 * x</c> shares its name
  /// with the counter <c>i</c> of another loop): a variable whose integer would be another local or a parameter is narrowed under the
  /// first name of a number from 2 up that the function has nowhere; one without a clash keeps its name.
  /// </summary>
  [Test]
  public void AVariable_WhoseIntegerAnotherVariableIs_IsNarrowedUnderANameOfItsOwn() {
    var (p, counter, taken) = (Float("p"), new IrLocal("p", IrType.I32), Float("p2"));
    var module = new IrModule("M", [new IrFunction("R", true, IrType.I32, [A, B], [p, counter, taken], new IrBlock([
      new IrDeclare(counter, new IrConst(IrType.I32, 3)), new IrDeclare(taken, C(0.5)), new IrDeclare(p, F(A)),
      new IrReturn(ToI32(Op(IrBinaryOp.Add, Op(IrBinaryOp.Add, Read(p), F(counter)), Op(IrBinaryOp.Multiply, Read(taken), C(2)))))
    ]))]);
    Same(module);
    Assert.That(Typed(module, IrType.I64), Is.EqualTo("p3:i32 p:i32 p2:f64"));
    Assert.That(Typed(module, IrType.BigInt), Is.EqualTo("p:bigint p:i32 p2:f64"));

    var a = Float("a");
    var parameter = new IrModule("M", [new IrFunction("R", true, IrType.I32, [A, B], [a], new IrBlock([
      new IrDeclare(a, F(A)), new IrReturn(ToI32(Op(IrBinaryOp.Add, Read(a), C(1))))
    ]))]);
    Same(parameter);
    Assert.That(Typed(parameter, IrType.I64), Is.EqualTo("a2:i32"));

    var alone = new IrModule("M", [new IrFunction("R", true, IrType.I32, [A, B], [p], new IrBlock([
      new IrDeclare(p, F(A)), new IrReturn(ToI32(Op(IrBinaryOp.Add, Read(p), C(1))))
    ]))]);
    Assert.That(Typed(alone, IrType.I64), Is.EqualTo("p:i32"));
  }

  [Test]
  public void AFunction_OfIntegralResults_GainsAnIntegerCopy_ThatTheProvenCallsCall() {
    // Index(i) = (i * 13 + 16) % 17, as panama's; R calls it with a tree, with its own result and with a fraction.
    var i = Float("i");
    var index = new IrFunction("Index", false, IrType.F64, [i], [], new IrBlock([
      new IrIf(Less(Read(i), C(-1000)), new IrBlock([new IrReturn(C(-1))]), null),
      new IrBlock([new IrReturn(Op(IrBinaryOp.Remainder, Op(IrBinaryOp.Add, Op(IrBinaryOp.Multiply, Read(i), C(13)), C(16)), C(17)))])
    ]));
    IrExpr Index(IrExpr argument) => new IrCall("Index", IrType.F64, [argument]);
    var (j, n) = (Float("j"), new IrLocal("n", IrType.U8));
    var scaled = new IrFunction("Scaled", false, IrType.F64, [j, n], [], new IrBlock([new IrReturn(Op(IrBinaryOp.Multiply, Read(j), F(n)))]));
    var module = new IrModule("M", [
      new IrFunction("R", true, IrType.I32, [A, B], [], new IrBlock([
        new IrIf(Less(Index(C(0.5)), C(0)), new IrBlock([new IrReturn(new IrConst(IrType.I32, -1))]), null),
        new IrBlock([new IrIf(Less(new IrCall("Scaled", IrType.F64, [F(A), new IrConst(IrType.U8, 3)]), C(0)), new IrBlock([new IrReturn(new IrConst(IrType.I32, -2))]), null)]),
        new IrReturn(ToI32(Op(IrBinaryOp.Add, Index(Op(IrBinaryOp.Add, F(A), C(9))), Index(Index(F(B))))))
      ])),
      index, scaled
    ]);
    var lowered = Same(module);
    Assert.That(lowered.Functions.Select(function => $"{function.Name}:{function.ReturnType}"),
      Is.EqualTo(new[] { "R:i32", "Index:f64", "Index$integral:bigint", "Scaled:f64", "Scaled$integral:bigint" }));
    var calls = IrTree.Nodes(lowered.Functions[0].Body).OfType<IrCall>().Select(call => call.Function).ToList();
    // The call of a call is proven on its argument as the source wrote it, a float result; the inner call, whose
    // result may be a negative zero (a remainder of what may be negative), passes it where its sign is seen.
    Assert.That(calls, Is.EqualTo(new[] { "Index", "Scaled$integral", "Index$integral", "Index", "Index" }));
    Assert.That(IrIntegralFloats.Lower(module, IrType.I64).Functions[2].Parameters.Single().Type, Is.EqualTo(IrType.I64));
    Assert.That(IrIntegralFloats.Lower(module, IrType.I64).Functions[2].ReturnType, Is.EqualTo(IrType.I32));
  }

  [Test]
  public void AVariable_ReadAsAFloat_KeepsTheFloat() {
    // p = (a % 17) * -1, which is -0 for a = 0 or a multiple of 17, as 1 / p shows; as a conversion it is the integer 0.
    var (p, x) = (Float("p"), Float("x"));
    IrModule Module(IrType type, IrExpr result) => new("M", [new IrFunction("R", true, type, [A, B], [p, x], new IrBlock([
      new IrDeclare(p, Op(IrBinaryOp.Multiply, Op(IrBinaryOp.Remainder, F(A), C(17)), C(-1))),
      new IrDeclare(x, C(0.5)),
      new IrReturn(result)
    ]))]);
    foreach (var result in new IrExpr[] { Op(IrBinaryOp.Divide, C(1), Read(p)), Op(IrBinaryOp.Add, Read(p), C(1)) }) {
      var seen = Module(IrType.F64, result);
      Assert.That(Typed(seen, IrType.BigInt), Is.EqualTo("p:f64 x:f64"));
      Same(seen);
    }

    // Compared with a float, p is a float too; converted or compared with an integral tree, it is none.
    Assert.That(Typed(Module(IrType.Bool, Less(Read(p), Read(x))), IrType.BigInt), Is.EqualTo("p:f64 x:f64"));
    var valued = new IrBlockValue(new IrBlock([]), Op(IrBinaryOp.Add, Read(p), C(1)));
    foreach (var result in new IrExpr[] { ToI32(Op(IrBinaryOp.Add, Read(p), C(1))), Less(Read(p), C(1)), ToI32(valued) }) {
      var unseen = Module(result.Type, result);
      Assert.That(Typed(unseen, IrType.BigInt), Is.EqualTo("p:bigint x:f64"));
      Same(unseen);
    }
  }

  [Test]
  public void AVariable_WhoseValueReadsAFloat_KeepsTheFloat() {
    var (p, x) = (Float("p"), Float("x"));
    var module = new IrModule("M", [new IrFunction("R", true, IrType.I32, [A, B], [x, p], new IrBlock([
      new IrDeclare(x, C(0.5)), new IrDeclare(p, Op(IrBinaryOp.Add, Read(x), C(1))), new IrReturn(ToI32(Read(p)))
    ]))]);
    Assert.That(Typed(module, IrType.BigInt), Is.EqualTo("x:f64 p:f64"));
  }

  [Test]
  public void ANegativeZero_IsFoundWhereverItMayArise() {
    // G(i) returns the value, R divides by it: a copy whose result may be -0 is not called there.
    var i = Float("i");
    foreach (var (value, zero) in new (IrExpr, bool)[] {
      (C(-0.0), true), (C(0), false), (new IrUnary(IrUnaryOp.Negate, Read(i)), true), (new IrUnary(IrUnaryOp.Negate, Op(IrBinaryOp.Add, Read(i), C(1))), false),
      (Op(IrBinaryOp.Subtract, C(-0.0), Read(i)), true), (Op(IrBinaryOp.Subtract, Read(i), C(3)), false), (Op(IrBinaryOp.Add, C(-0.0), C(-0.0)), true),
      (Op(IrBinaryOp.Add, C(-0.0), Read(i)), false), (Op(IrBinaryOp.Remainder, Read(i), C(3)), false), (Op(IrBinaryOp.Remainder, C(-4), C(3)), true),
      (Op(IrBinaryOp.Multiply, Read(i), C(3)), false), (Op(IrBinaryOp.Multiply, Read(i), C(-3)), true), (Op(IrBinaryOp.Multiply, C(-3), Read(i)), true),
      (new IrConditional(Less(Read(i), C(5)), C(-0.0), C(1)), true), (new IrConditional(Less(Read(i), C(5)), C(2), C(1)), false),
      (Op(IrBinaryOp.Multiply, new IrConvert(IrType.F64, new IrConst(IrType.U8, 0)), Read(i)), false),
      // -0 times a positive number is -0 too.
      (Op(IrBinaryOp.Multiply, C(-0.0), C(3)), true), (Op(IrBinaryOp.Multiply, Read(i), Op(IrBinaryOp.Add, C(-0.0), C(-0.0))), true)
    }) {
      var module = new IrModule("M", [
        new IrFunction("R", true, IrType.F64, [A, B], [], new IrBlock([new IrReturn(Op(IrBinaryOp.Divide, C(1), new IrCall("G", IrType.F64, [F(B)])))])),
        new IrFunction("G", false, IrType.F64, [i], [], new IrBlock([new IrReturn(value)]))
      ]);
      var called = IrTree.Nodes(Same(module).Functions[0].Body).OfType<IrCall>().Single().Function;
      Assert.That(called, Is.EqualTo(zero ? "G" : "G$integral"), $"{value}");
    }
  }

  [Test]
  public void ACopy_WhoseResultMayBeANegativeZero_IsCalledOnlyWhereTheSignIsUnseen() {
    var i = Float("i");
    var negated = new IrFunction("G", false, IrType.F64, [i], [], new IrBlock([new IrReturn(new IrUnary(IrUnaryOp.Negate, Read(i)))]));
    IrExpr G(IrExpr argument) => new IrCall("G", IrType.F64, [argument]);
    var module = new IrModule("M", [
      new IrFunction("R", true, IrType.F64, [A, B], [], new IrBlock([
        new IrIf(Less(G(F(B)), C(-5)), new IrBlock([new IrReturn(C(1))]), null),
        new IrReturn(Op(IrBinaryOp.Divide, C(1), G(F(B))))
      ])),
      negated
    ]);
    var lowered = Same(module);
    Assert.That(IrTree.Nodes(lowered.Functions[0].Body).OfType<IrCall>().Select(call => call.Function), Is.EqualTo(new[] { "G$integral", "G" }));
    // A parameter that may be a negative zero, read where its sign is seen, gives no copy.
    var divided = new IrFunction("G", false, IrType.F64, [i], [], new IrBlock([
      new IrIf(Less(Op(IrBinaryOp.Divide, C(1), Read(i)), C(0)), new IrBlock([new IrReturn(C(1))]), null),
      new IrReturn(Read(i))
    ]));
    var signed = new IrModule("M", [
      new IrFunction("R", true, IrType.I32, [A, B], [], new IrBlock([new IrReturn(ToI32(G(new IrUnary(IrUnaryOp.Negate, F(B)))))])),
      divided
    ]);
    Assert.That(IrIntegralFloats.Lower(signed, IrType.BigInt).Functions, Has.Count.EqualTo(2));
    Same(signed);
  }

  [Test]
  public void AFunction_NotEveryCallerOfWhichIsKnown_OrWithoutAnIntegralResult_GainsNoCopy() {
    var (i, t) = (Float("i"), Float("t"));
    IrModule Module(IrFunction callee, params IrStmt[] more) => new("M", [
      new IrFunction("R", true, IrType.I32, [A, B], [], new IrBlock([.. more, new IrReturn(ToI32(new IrCall(callee.Name, IrType.F64, [F(A)])))])),
      callee
    ]);
    IrFunction Callee(IrType result, IrExpr value, params IrStmt[] before) => new("G", false, result, [i], [t], new IrBlock([.. before, new IrReturn(value)]));
    var halved = Callee(IrType.F64, Op(IrBinaryOp.Divide, Read(i), C(2)));
    var recursive = Callee(IrType.F64, new IrCall("G", IrType.F64, [Read(i)]));
    var written = Callee(IrType.F64, Read(i), new IrAssign(i, C(1)));
    var referenced = Module(Callee(IrType.F64, Read(i)), new IrExprStmt(new IrFunctionRef(IrType.Function(new IrFunctionType([IrType.F64], IrType.F64)), "G")));
    var untyped = Callee(IrType.I32, ToI32(Read(i)));
    var floatOnly = new IrModule("M", [
      new IrFunction("R", true, IrType.F64, [A, B, D], [], new IrBlock([new IrReturn(new IrCall("G", IrType.F64, [new IrLocalRef(D)]))])),
      Callee(IrType.F64, Read(i))
    ]);
    foreach (var module in new[] { Module(halved), Module(recursive), Module(written), referenced, Module(untyped), floatOnly })
      Assert.That(IrIntegralFloats.Lower(module, IrType.BigInt).Functions.Select(function => function.Name), Has.No.Member("G$integral"));
  }

  [Test]
  public void AMethod_ThatDoesNotReadItsReceiver_GainsACopy_ForTheCallsOnTheCallersReceiver() {
    var box = new IrClassType("Box");
    box.Define([]);
    var index = new IrMethod("Index", "Box__index", false);
    var twice = new IrMethod("Twice", "Box__twice", true);
    var virtualIndex = new IrMethod("Virtual", "Box__virtual", false) { Dispatch = IrDispatch.Virtual };
    var reading = new IrMethod("Reading", "Box__reading", false);
    var use = new IrMethod("Use", "Box__use", false);
    box.DefineMembers([], [index, twice, virtualIndex, reading, use], [], []);
    var self = new IrLocal("self", IrType.Object(box));
    var other = new IrLocal("other", IrType.Object(box));
    var i = Float("i");
    var remainder = Op(IrBinaryOp.Remainder, Op(IrBinaryOp.Add, Op(IrBinaryOp.Multiply, Read(i), C(13)), C(16)), C(17));
    IrFunction Method(string name, bool receives, IrExpr result) => new(name, false, IrType.F64, receives ? [self, i] : [i], [], new IrBlock([new IrReturn(result)]));
    IrExpr Call(IrMethod method, IrExpr? target, IrExpr argument) => new IrMethodCall(IrType.F64, method, target, [argument]);
    var argument = Op(IrBinaryOp.Add, F(A), C(1));
    var module = new IrModule("M", [
      Method("Box__index", true, remainder),
      Method("Box__twice", false, Op(IrBinaryOp.Multiply, Read(i), C(2))),
      Method("Box__virtual", true, remainder),
      new IrFunction("Box__reading", false, IrType.F64, [self, i], [], new IrBlock([
        new IrIf(new IrIsNull(Read(self)), new IrBlock([new IrReturn(C(0))]), null), new IrReturn(remainder)
      ])),
      new IrFunction("Box__use", false, IrType.I32, [self, A, other], [], new IrBlock([
        new IrReturn(ToI32(Op(IrBinaryOp.Add, Op(IrBinaryOp.Add, Call(index, Read(self), argument), Call(index, Read(other), argument)),
          Op(IrBinaryOp.Add, Call(twice, null, argument), Op(IrBinaryOp.Add,
            new IrMethodCall(IrType.F64, virtualIndex, Read(self), [argument]) { Kind = IrMethodCallKind.Virtual }, Call(reading, Read(self), argument))))))
      ]))
    ]) { Types = [box] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lowered = IrIntegralFloats.Lower(module, IrType.BigInt);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    Assert.That(lowered.Functions.Select(function => function.Name), Is.EqualTo(new[] {
      "Box__index", "Box__index$integral", "Box__twice", "Box__twice$integral", "Box__virtual", "Box__reading", "Box__use"
    }));
    var calls = IrTree.Nodes(lowered.Functions[^1].Body).Select(node => node switch { IrCall call => call.Function, IrMethodCall call => call.Method.Name, _ => null }).OfType<string>();
    // The call on another object stays a method call: its receiver is evaluated, and may be null.
    Assert.That(calls, Is.EqualTo(new[] { "Box__index$integral", "Index", "Box__twice$integral", "Virtual", "Reading" }));
    Assert.That(lowered.Functions[1].Parameters.Select(parameter => parameter.Type), Is.EqualTo(new[] { IrType.BigInt }));
  }

  [Test]
  public void TheNameOfACopy_IsOneTheModuleHasNot_AndTheCallsInLambdasAndBlockValues_StayAsTheyAre() {
    var i = Float("i");
    var g = new IrFunction("G", false, IrType.F64, [i], [], new IrBlock([new IrReturn(Op(IrBinaryOp.Add, Read(i), C(1)))]));
    var taken = new IrFunction("G$integral", false, IrType.I32, [], [], new IrBlock([new IrReturn(new IrConst(IrType.I32, 0))]));
    IrExpr G(IrExpr argument) => new IrCall("G", IrType.F64, [argument]);
    var lambda = IrLambda.Of([], IrType.I32, [], new IrBlock([new IrReturn(ToI32(G(F(A))))]));
    var module = new IrModule("M", [
      new IrFunction("R", true, IrType.I32, [A, B], [], new IrBlock([
        new IrReturn(Add(Add(ToI32(G(F(B))), new IrInvoke(IrType.I32, lambda, [])), new IrBlockValue(new IrBlock([new IrExprStmt(G(F(A)))]), ToI32(G(F(A))))))
      ])),
      g, taken
    ]);
    var lowered = Same(module);
    Assert.That(lowered.Functions.Select(function => function.Name), Is.EqualTo(new[] { "R", "G", "G$integral2", "G$integral" }));
    var calls = IrTree.Nodes(lowered.Functions[0].Body).OfType<IrCall>().Select(call => call.Function);
    Assert.That(calls, Is.EqualTo(new[] { "G$integral2", "G", "G$integral2", "G$integral2" }));

    static IrExpr Add(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.Add, left, right);
  }

  [Test]
  public void EveryOtherWriteOfAVariable_AndEveryOtherNameOfAFunction_KeepsTheFloat() {
    var p = Float("p");
    var resource = new IrLocal("r", IrType.Object(new IrClassType("Resource")));
    IrModule Module(params IrStmt[] statements) => new("M", [new IrFunction("R", true, IrType.I32, [A, B], [p, resource], new IrBlock([
      new IrDeclare(p, F(A)), .. statements, new IrReturn(ToI32(Op(IrBinaryOp.Add, Read(p), C(1))))
    ]))]);
    var empty = new IrBlock([]);
    foreach (var written in new[] {
      Module(new IrExprStmt(new IrBind(p, C(1)))),
      Module(new IrExprStmt(new IrRef(Read(p)))),
      Module(new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.AddressOf, IrType.I64, [Read(p)]))),
      Module(new IrForEachCollection(Read(resource), EnumerationMode.Checked, p, null, empty)),
      Module(new IrForEachCollection(Read(resource), EnumerationMode.Checked, null, p, empty), new IrForEachCollection(Read(resource), EnumerationMode.Checked, null, null, empty)),
      Module(new IrUsing(resource, new IrNull(resource.Type), new IrMethod("Dispose", "Dispose", false), empty), new IrAssign(p, C(0.5)))
    })
      Assert.That(Typed(written, IrType.BigInt), Does.StartWith("p:f64"));

    // A copy is refused for an accessor, a function a bound method names, a parameter whose integer the function has, and a result in a block value.
    var box = new IrClassType("Box");
    box.Define([]);
    var getter = new IrMethod("Get", "Box__get", true) { Kind = IrMethodKind.Getter };
    var bound = new IrMethod("Bound", "Box__bound", true);
    box.DefineMembers([], [getter, bound], [], []);
    var i = Float("i");
    var big = new IrLocal("i", IrType.BigInt);
    IrExpr Twice() => Op(IrBinaryOp.Multiply, Read(i), C(2));
    IrExpr Call(string function) => new IrCall(function, IrType.F64, [F(A)]);
    var module = new IrModule("M", [
      new IrFunction("R", true, IrType.I32, [A, B], [], new IrBlock([
        new IrExprStmt(new IrBoundMethod(IrType.Function(new IrFunctionType([IrType.F64], IrType.F64)), null, bound)),
        new IrReturn(ToI32(Op(IrBinaryOp.Add, Op(IrBinaryOp.Add, new IrMethodCall(IrType.F64, getter, null, [F(A)]), new IrMethodCall(IrType.F64, bound, null, [F(A)])),
          Op(IrBinaryOp.Add, Call("Clash"), Call("Valued")))))
      ])),
      new IrFunction("Box__get", false, IrType.F64, [i], [], new IrBlock([new IrReturn(Twice())])),
      new IrFunction("Box__bound", false, IrType.F64, [i], [], new IrBlock([new IrReturn(Twice())])),
      new IrFunction("Clash", false, IrType.F64, [i], [big], new IrBlock([new IrDeclare(big, new IrBigConst(0)), new IrReturn(Twice())])),
      new IrFunction("Valued", false, IrType.F64, [i], [], new IrBlock([
        new IrExprStmt(new IrBlockValue(new IrBlock([new IrReturn(C(1))]), new IrConst(IrType.I32, 0))), new IrReturn(Twice())
      ]))
    ]) { Types = [box] };
    Assert.That(IrIntegralFloats.Lower(module, IrType.BigInt).Functions.Select(function => function.Name), Has.None.EndsWith("$integral"));
    Assert.That(IrIntegralFloats.Lower(module, IrType.I64).Functions.Select(function => function.Name), Has.Member("Clash$integral"));
  }

  [Test]
  public void TheIntegerType_IsABigIntOrA64BitInteger_AndTheModuleIsRequired() {
    var module = Returning(IrType.I32, new IrConvert(IrType.I32, Op(IrBinaryOp.Add, F(A), C(1)), IrConversion.Trap));
    Assert.That(() => IrIntegralFloats.Lower(module, IrType.I32), Throws.ArgumentException);
    Assert.That(() => IrIntegralFloats.Lower(null!, IrType.BigInt), Throws.ArgumentNullException);
    Assert.That(() => IrIntegralFloats.Lower(module, null!), Throws.ArgumentNullException);
    Assert.That(IrIntegralFloats.Lower(module, IrType.I64).Functions[0].Body.Statements[0] is IrReturn { Value: IrConvert { Operand.Type.Kind: IrTypeKind.I64 } }, Is.True);
  }

  private static readonly IrLocal I = new("i", IrType.I32);
  private static readonly IrLocal P = new("p", IrType.F64);

  private static IrConst Int(IrLocal local, long value) => new(local.Type, value);
  private static IrStmt Plus(IrLocal local, long by) => new IrAssign(local, Op(IrBinaryOp.Add, Read(local), Int(local, by)));
  private static IrStmt Minus(IrLocal local, long by) => new IrAssign(local, Op(IrBinaryOp.Subtract, Read(local), Int(local, by)));

  /// <summary>One pass of a loop: <c>p = (i * 5) % 17; G(p);</c>, which may pass G a negative zero where <c>i</c> may be negative.</summary>
  private static IrStmt[] Pass(IrLocal counter, IrExpr? call = null) => [
    new IrAssign(P, Op(IrBinaryOp.Remainder, Op(IrBinaryOp.Multiply, F(counter), C(5)), C(17))),
    new IrExprStmt(call ?? new IrCall("G", IrType.F64, [Read(P)]))
  ];

  /// <summary><c>R(a, b)</c> with a counter, its loops and <c>return (int)p</c>; G adds one.</summary>
  private static IrModule Counted(IrLocal counter, params IrStmt[] statements) => new("M", [
    new IrFunction("R", true, IrType.I32, [A, B], [counter, P], new IrBlock([new IrDeclare(P, C(0)), .. statements, new IrReturn(ToI32(Read(P)))])),
    new IrFunction("G", false, IrType.F64, [D], [], new IrBlock([new IrReturn(Op(IrBinaryOp.Add, Read(D), C(1)))]))
  ]);

  private static IrStmt While(IrExpr condition, params IrStmt[] body) => new IrWhile(condition, new IrBlock(body));

  [Test]
  public void ACounter_ThatOnlyConstantsAndTheStepsOfItsLoopsWrite_HasTheIntervalTheirBoundsGive() {
    var wide = new IrLocal("i", IrType.U64);
    var upTo = Counted(I, new IrDeclare(I, Int(I, 0)), While(Less(Read(I), Int(I, 17)), [.. Pass(I), Plus(I, 1)]));
    var counted = new Dictionary<string, IrModule> {
      ["while i < 17, i = i + 1"] = upTo,
      ["while i <= 16, i = 1 + i"] = Counted(I, new IrDeclare(I, Int(I, 0)),
        While(Op(IrBinaryOp.LessOrEqual, Read(I), Int(I, 16)), [.. Pass(I), new IrAssign(I, Op(IrBinaryOp.Add, Int(I, 1), Read(I)))])),
      ["for i < 17, step i = i + 2"] = Counted(I, new IrDeclare(I, Int(I, 0)),
        new IrFor(Less(Read(I), Int(I, 17)), new IrBlock(Pass(I)), new IrBlock([Plus(I, 2)]))),
      ["for i < 17, step i++"] = Counted(I, new IrDeclare(I, Int(I, 0)),
        new IrFor(Less(Read(I), Int(I, 17)), new IrBlock(Pass(I)), new IrBlock([new IrExprStmt(new IrStep(Read(I), true, false, false))]))),
      ["while 0 < i, i = i - 1, from 16"] = Counted(I, new IrDeclare(I, Int(I, 16)), While(Less(Int(I, 0), Read(I)), [.. Pass(I), Minus(I, 1)])),
      ["for i >= 1, step i--, from 16"] = Counted(I, new IrDeclare(I, Int(I, 16)),
        new IrFor(Op(IrBinaryOp.GreaterOrEqual, Read(I), Int(I, 1)), new IrBlock(Pass(I)), new IrBlock([new IrExprStmt(new IrStep(Read(I), false, false, false))]))),
      ["while i < a, a bound of its type"] = Counted(I, new IrDeclare(I, Int(I, 0)), While(Less(Read(I), new IrLocalRef(A)), [.. Pass(I), Plus(I, 1)])),
      ["two loops, each declaring it, and a constant written"] = Counted(I,
        new IrBlock([new IrDeclare(I, Int(I, 0)), While(Less(Read(I), Int(I, 4)), [.. Pass(I), Plus(I, 1)])]),
        new IrBlock([new IrDeclare(I, Int(I, 5)), new IrAssign(I, Int(I, 3)), While(Less(Read(I), Int(I, 9)), [.. Pass(I), Plus(I, 1)])])),
      ["a u64 counter"] = Counted(wide, new IrDeclare(wide, Int(wide, 0)), While(Less(Read(wide), Int(wide, 17)), [.. Pass(wide), Plus(wide, 1)])),
      ["while 16 >= i"] = Counted(I, new IrDeclare(I, Int(I, 0)), While(Op(IrBinaryOp.GreaterOrEqual, Int(I, 16), Read(I)), [.. Pass(I), Plus(I, 1)])),
      ["while 17 > i, beside another variable stepped and declared"] = Counted(I, new IrDeclare(I, Int(I, 0)),
        new IrExprStmt(new IrStep(new IrLocalRef(new IrLocal("k", IrType.I32)), true, false, false)),
        While(Op(IrBinaryOp.Greater, Int(I, 17), Read(I)), [new IrBlock([new IrDeclare(new IrLocal("k", IrType.I32), new IrConst(IrType.I32, 1))]), .. Pass(I), Plus(I, 1)])),
      ["while 1 <= i, from 16"] = Counted(I, new IrDeclare(I, Int(I, 16)), While(Op(IrBinaryOp.LessOrEqual, Int(I, 1), Read(I)), [.. Pass(I), Minus(I, 1)]))
    };
    foreach (var (name, module) in counted)
      Assert.That(Typed(module, IrType.BigInt), Does.EndWith("p:bigint"), name);
    Assert.That(Integral(Same(upTo)), Is.True);

    var other = new IrLocal("o", IrType.Object(new IrClassType("O")));
    var captured = IrLambda.Of([], IrType.I32, [], new IrBlock([new IrReturn(Read(I))]));
    var unknown = new Dictionary<string, IrModule> {
      ["from -1"] = Counted(I, new IrDeclare(I, Int(I, -1)), While(Less(Read(I), Int(I, 17)), [.. Pass(I), Plus(I, 1)])),
      ["from a"] = Counted(I, new IrDeclare(I, new IrLocalRef(A)), While(Less(Read(I), Int(I, 17)), [.. Pass(I), Plus(I, 1)])),
      ["declared alone"] = Counted(I, new IrDeclare(I, null), While(Less(Read(I), Int(I, 17)), [.. Pass(I), Plus(I, 1)])),
      ["never written"] = Counted(I, While(Less(Read(I), Int(I, 17)), Pass(I))),
      ["doubled"] = Counted(I, new IrDeclare(I, Int(I, 1)), While(Less(Read(I), Int(I, 17)), [.. Pass(I), new IrAssign(I, Op(IrBinaryOp.Multiply, Read(I), Int(I, 2)))])),
      ["stepped by itself"] = Counted(I, new IrDeclare(I, Int(I, 1)), While(Less(Read(I), Int(I, 17)), [.. Pass(I), new IrAssign(I, Op(IrBinaryOp.Add, Read(I), Read(I)))])),
      ["stepped first"] = Counted(I, new IrDeclare(I, Int(I, 0)), While(Less(Read(I), Int(I, 17)), [Plus(I, 1), .. Pass(I)])),
      ["stepped twice in its loop"] = Counted(I, new IrDeclare(I, Int(I, 0)),
        While(Less(Read(I), Int(I, 17)), [.. Pass(I), new IrIf(Less(Read(I), Int(I, 3)), new IrBlock([Plus(I, 1)]), null), Plus(I, 1)])),
      ["stepped in an expression"] = Counted(I, new IrDeclare(I, Int(I, 0)),
        new IrExprStmt(new IrCall("G", IrType.F64, [new IrConvert(IrType.F64, new IrStep(Read(I), true, false, false))])), While(Less(Read(I), Int(I, 17)), [.. Pass(I), Plus(I, 1)])),
      ["up and down"] = Counted(I, new IrDeclare(I, Int(I, 0)),
        While(Less(Read(I), Int(I, 17)), [.. Pass(I), Plus(I, 1)]), While(Op(IrBinaryOp.Greater, Read(I), Int(I, 0)), [.. Pass(I), Minus(I, 1)])),
      ["up, tested from above"] = Counted(I, new IrDeclare(I, Int(I, 0)), While(Op(IrBinaryOp.Greater, Read(I), Int(I, -5)), [.. Pass(I), Plus(I, 1)])),
      ["declared again in its loop"] = Counted(I, new IrDeclare(I, Int(I, 0)),
        While(Less(Read(I), Int(I, 17)), [new IrBlock([new IrDeclare(I, Int(I, 2))]), .. Pass(I), Plus(I, 1)])),
      ["while i >= the least i32, going down"] = Counted(I, new IrDeclare(I, Int(I, 0)),
        While(Op(IrBinaryOp.GreaterOrEqual, Read(I), Int(I, int.MinValue)), [.. Pass(I), Minus(I, 1)])),
      ["while 17 == i"] = Counted(I, new IrDeclare(I, Int(I, 0)), While(Op(IrBinaryOp.Equal, Int(I, 17), Read(I)), [.. Pass(I), Plus(I, 1)])),
      ["while i != 17"] = Counted(I, new IrDeclare(I, Int(I, 0)), While(Op(IrBinaryOp.NotEqual, Read(I), Int(I, 17)), [.. Pass(I), Plus(I, 1)])),
      ["while a < 17"] = Counted(I, new IrDeclare(I, Int(I, 0)), While(Less(new IrLocalRef(A), Int(I, 17)), [.. Pass(I), Plus(I, 1)])),
      ["while i <= the largest i32"] = Counted(I, new IrDeclare(I, Int(I, 0)), While(Op(IrBinaryOp.LessOrEqual, Read(I), Int(I, int.MaxValue)), [.. Pass(I), Plus(I, 1)])),
      ["while i - 1 < 17"] = Counted(I, new IrDeclare(I, Int(I, 0)), While(Less(Op(IrBinaryOp.Subtract, Read(I), Int(I, 1)), Int(I, 17)), [.. Pass(I), Plus(I, 1)])),
      ["while b < 17, of another type"] = Counted(I, new IrDeclare(I, Int(I, 0)), While(Less(new IrConvert(IrType.I64, Read(I)), new IrConst(IrType.I64, 17)), [.. Pass(I), Plus(I, 1)])),
      ["while a condition no comparison"] = Counted(I, new IrDeclare(I, Int(I, 0)), While(new IrConst(IrType.Bool, 0), [.. Pass(I), Plus(I, 1)])),
      ["stepped outside a loop"] = Counted(I, new IrDeclare(I, Int(I, 0)), Plus(I, 1), While(Less(Read(I), Int(I, 17)), Pass(I))),
      ["captured"] = Counted(I, new IrDeclare(I, Int(I, 0)), new IrExprStmt(new IrInvoke(IrType.I32, captured, [])), While(Less(Read(I), Int(I, 17)), [.. Pass(I), Plus(I, 1)])),
      ["bound"] = Counted(I, new IrDeclare(I, Int(I, 0)), new IrExprStmt(new IrBind(I, Int(I, 2))), While(Less(Read(I), Int(I, 17)), [.. Pass(I), Plus(I, 1)])),
      ["referenced"] = Counted(I, new IrDeclare(I, Int(I, 0)), new IrExprStmt(new IrRef(Read(I))), While(Less(Read(I), Int(I, 17)), [.. Pass(I), Plus(I, 1)])),
      ["its address taken"] = Counted(I, new IrDeclare(I, Int(I, 0)), new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.AddressOf, IrType.Pointer(IrType.I32), [Read(I)])),
        While(Less(Read(I), Int(I, 17)), [.. Pass(I), Plus(I, 1)])),
      ["the element of a sequence"] = Counted(I, new IrDeclare(I, Int(I, 0)), new IrForEachSequence(I, Int(I, 0), new IrBlock([])), While(Less(Read(I), Int(I, 17)), [.. Pass(I), Plus(I, 1)])),
      ["the element of a collection"] = Counted(I, new IrDeclare(I, Int(I, 0)), new IrForEachCollection(Int(I, 0), EnumerationMode.Checked, I, null, new IrBlock([])),
        While(Less(Read(I), Int(I, 17)), [.. Pass(I), Plus(I, 1)])),
      ["a resource"] = Counted(I, new IrUsing(I, Int(I, 0), new IrMethod("Dispose", "Dispose", false), new IrBlock([])), While(Less(Read(I), Int(I, 17)), [.. Pass(I), Plus(I, 1)])),
      ["passed to a method of another object"] = Counted(I, new IrDeclare(I, Int(I, -1)),
        While(Less(Read(I), Int(I, 17)), [.. Pass(I, new IrMethodCall(IrType.F64, new IrMethod("G", "G", false), new IrLocalRef(other), [Read(P)])), Plus(I, 1)]))
    };
    foreach (var (name, module) in unknown)
      Assert.That(Typed(module, IrType.BigInt), Does.EndWith("p:f64"), name);
  }

  [Test]
  public void AQuotient_ThatLeavesNoRemainder_IsComputedInIntegers() {
    var x = Op(IrBinaryOp.Remainder, F(A), C(1000));
    IrExpr Halved(IrExpr value) => Op(IrBinaryOp.Divide, value, C(2));
    var exact = new IrExpr[] {
      Halved(Op(IrBinaryOp.Multiply, x, Op(IrBinaryOp.Add, x, C(1)))),
      Halved(Op(IrBinaryOp.Multiply, x, Op(IrBinaryOp.Subtract, x, C(3)))),
      Halved(Op(IrBinaryOp.Multiply, Op(IrBinaryOp.Add, x, C(1)), x)),
      Halved(Op(IrBinaryOp.Multiply, Op(IrBinaryOp.Add, C(1), x), x)),
      Op(IrBinaryOp.Divide, Op(IrBinaryOp.Multiply, x, C(6)), C(-3)),
      Op(IrBinaryOp.Divide, Op(IrBinaryOp.Remainder, Op(IrBinaryOp.Multiply, x, C(4)), C(8)), C(4)),
      Halved(Op(IrBinaryOp.Divide, Op(IrBinaryOp.Multiply, x, C(12)), C(3))),
      Halved(new IrConditional(Less(new IrLocalRef(A), new IrConst(IrType.I32, 0)), Op(IrBinaryOp.Multiply, x, C(2)), C(4))),
      Halved(new IrUnary(IrUnaryOp.Negate, Op(IrBinaryOp.Multiply, x, C(2)))),
      Halved(Op(IrBinaryOp.Subtract, Op(IrBinaryOp.Multiply, x, C(2)), C(0))),
      Halved(Op(IrBinaryOp.Multiply, Op(IrBinaryOp.Multiply, x, C(2)), Op(IrBinaryOp.Add, Op(IrBinaryOp.Multiply, x, C(2)), C(1))))
    };
    foreach (var value in exact)
      Assert.That(Integral(Same(Returning(IrType.I32, ToI32(value)))), Is.True, DataFlowText(value));

    var inexact = new IrExpr[] {
      Halved(Op(IrBinaryOp.Multiply, x, Op(IrBinaryOp.Add, x, C(2)))),
      Halved(Op(IrBinaryOp.Multiply, x, Op(IrBinaryOp.Add, x, C(0.5)))),
      Halved(Op(IrBinaryOp.Multiply, x, Op(IrBinaryOp.Add, F(B), C(1)))),
      Halved(Op(IrBinaryOp.Multiply, x, Op(IrBinaryOp.Multiply, x, C(1)))),
      Halved(Op(IrBinaryOp.Multiply, x, C(3))),
      Op(IrBinaryOp.Divide, Op(IrBinaryOp.Multiply, x, C(2)), C(0)),
      Op(IrBinaryOp.Divide, Op(IrBinaryOp.Multiply, x, C(2)), C(0.5)),
      Op(IrBinaryOp.Divide, Op(IrBinaryOp.Multiply, x, C(2)), F(B)),
      Halved(Op(IrBinaryOp.Divide, x, C(3)))
    };
    foreach (var value in inexact) {
      var module = Returning(IrType.I32, ToI32(value));
      Assert.That(IrIntegralFloats.Lower(module, IrType.BigInt), Is.SameAs(module), DataFlowText(value));
    }

    // A quotient by a negative divisor is -0 where the dividend is +0, and one by a positive divisor where it is -0: passed on, it stays a float.
    var y = Op(IrBinaryOp.Remainder, F(B), C(1000));
    IrModule Passed(IrExpr value) => new("M", [
      new IrFunction("R", true, IrType.I32, [A, B], [P], new IrBlock([
        new IrDeclare(P, value), new IrExprStmt(new IrCall("G", IrType.F64, [Read(P)])), new IrReturn(ToI32(Read(P)))
      ])),
      new IrFunction("G", false, IrType.F64, [D], [], new IrBlock([new IrReturn(Read(D))]))
    ]);
    Assert.That(Typed(Passed(Halved(Op(IrBinaryOp.Multiply, y, Op(IrBinaryOp.Add, y, C(1))))), IrType.BigInt), Is.EqualTo("p:bigint"));
    Assert.That(Typed(Passed(Op(IrBinaryOp.Divide, Op(IrBinaryOp.Multiply, y, C(2)), C(-2))), IrType.BigInt), Is.EqualTo("p:f64"));
    Assert.That(Typed(Passed(Halved(Op(IrBinaryOp.Multiply, x, C(2)))), IrType.BigInt), Is.EqualTo("p:f64"));
    Assert.That(Typed(Passed(Op(IrBinaryOp.Divide, Op(IrBinaryOp.Multiply, y, C(2)), C(1))), IrType.BigInt), Is.EqualTo("p:bigint"));
  }

  [Test]
  public void AVariable_PassedToAFunctionThatGainsNoCopy_StaysAFloat_SoASecondLoweringChangesNothing() {
    // G gains a copy, H writes its parameter and Ext is no function of the module: only what goes to G is an integer.
    var q = Float("q");
    var value = Op(IrBinaryOp.Remainder, F(B), C(1000));
    IrModule Passing(string callee) => new("M", [
      new IrFunction("R", true, IrType.I32, [A, B], [P, q], new IrBlock([
        new IrDeclare(P, value), new IrDeclare(q, value),
        new IrExprStmt(new IrCall("G", IrType.F64, [Read(P)])), new IrExprStmt(new IrCall(callee, IrType.F64, [Read(q)])),
        new IrReturn(ToI32(Op(IrBinaryOp.Add, Read(P), Read(q))))
      ])),
      new IrFunction("G", false, IrType.F64, [D], [], new IrBlock([new IrReturn(Read(D))])),
      new IrFunction("H", false, IrType.F64, [D], [], new IrBlock([new IrAssign(D, Op(IrBinaryOp.Add, Read(D), C(0.5))), new IrReturn(Read(D))]))
    ]);
    foreach (var callee in new[] { "H", "Ext" }) {
      var module = Passing(callee);
      Assert.That(Typed(module, IrType.BigInt), Is.EqualTo("p:bigint q:f64"), callee);
      var once = IrIntegralFloats.Lower(module, IrType.BigInt);
      Assert.That(Polypiler.Prototype.Testing.IrText.Of(IrIntegralFloats.Lower(once, IrType.BigInt)), Is.EqualTo(Polypiler.Prototype.Testing.IrText.Of(once)), callee);
    }

    Assert.That(Typed(Passing("G"), IrType.BigInt), Is.EqualTo("p:bigint q:bigint"));
  }

  [Test]
  public void ToInt32_AndToUint32_OfAnIntegralValue_AreWraps() {
    var x = Op(IrBinaryOp.Add, Op(IrBinaryOp.Multiply, F(A), C(3)), C(1));
    foreach (var (op, type) in new[] { (IrIntrinsicOp.ToInt32, IrType.I32), (IrIntrinsicOp.ToUint32, IrType.U32) }) {
      var lowered = Same(Returning(type, new IrIntrinsic(op, type, [x])));
      Assert.That(lowered.Functions[0].Body.Statements[0] is IrReturn { Value: IrConvert { Contract: IrConversion.Wrap, Operand.Type.Kind: IrTypeKind.BigInt } }, Is.True, op.ToString());
    }

    // Of a value the type holds the wrap changes nothing: a bigint is checked instead, a machine integer still wrapped.
    var held = Returning(IrType.I32, new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [Op(IrBinaryOp.Remainder, F(A), C(17))]));
    Assert.That(Same(held).Functions[0].Body.Statements[0] is IrReturn { Value: IrConvert { Contract: IrConversion.Trap, Operand.Type.Kind: IrTypeKind.BigInt } }, Is.True);
    Assert.That(IrIntegralFloats.Lower(held, IrType.I64).Functions[0].Body.Statements[0] is IrReturn { Value: IrConvert { Contract: IrConversion.Wrap } }, Is.True);

    // A variable read by ToInt32 alone is an integer; ToInt32 of a float that is no integral tree stays.
    var read = new IrModule("M", [new IrFunction("R", true, IrType.I32, [A, B], [P], new IrBlock([
      new IrDeclare(P, Op(IrBinaryOp.Multiply, F(A), C(3))), new IrReturn(new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [Read(P)]))
    ]))]);
    Assert.That(Typed(read, IrType.BigInt), Is.EqualTo("p:bigint"));
    Same(read);
    var halved = Returning(IrType.I32, new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [Op(IrBinaryOp.Multiply, F(A), C(0.5))]));
    Assert.That(IrIntegralFloats.Lower(halved, IrType.BigInt), Is.SameAs(halved));
  }

  private static string DataFlowText(IrExpr value) => value.ToString() ?? "";

}
