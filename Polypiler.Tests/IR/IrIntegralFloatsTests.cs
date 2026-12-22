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
  public void ASaturation_TheTypeAlwaysHolds_IsAWrap_OneItMayNotHold_StaysAFloats() {
    var small = Op(IrBinaryOp.Remainder, F(A), C(17));
    var lowered = Same(Returning(IrType.I32, new IrConvert(IrType.I32, small, IrConversion.Saturate)));
    Assert.That(lowered.Functions[0].Body.Statements[0] is IrReturn { Value: IrConvert { Contract: IrConversion.Wrap } }, Is.True);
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
      new IrUnary(IrUnaryOp.Negate, new IrLocalRef(D))
    };
    foreach (var value in cases) {
      var module = new IrModule("M", [new IrFunction("R", true, IrType.I64, [A, B, W, D], [], new IrBlock([new IrReturn(new IrConvert(IrType.I64, value, IrConversion.Trap))]))]);
      Assert.That(IrVerifier.Verify(module), Is.Empty);
      Assert.That(IrIntegralFloats.Lower(module, IrType.BigInt), Is.SameAs(module), $"{value}");
    }

    // A leaf alone converted, a comparison of two leaves, a float result and a conversion to a bigint save nothing.
    foreach (var (type, value) in new (IrType, IrExpr)[] {
      (IrType.I32, new IrConvert(IrType.I32, F(A), IrConversion.Trap)),
      (IrType.Bool, Op(IrBinaryOp.Less, F(A), F(B))),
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

  [Test]
  public void TheIntegerType_IsABigIntOrA64BitInteger_AndTheModuleIsRequired() {
    var module = Returning(IrType.I32, new IrConvert(IrType.I32, Op(IrBinaryOp.Add, F(A), C(1)), IrConversion.Trap));
    Assert.That(() => IrIntegralFloats.Lower(module, IrType.I32), Throws.ArgumentException);
    Assert.That(() => IrIntegralFloats.Lower(null!, IrType.BigInt), Throws.ArgumentNullException);
    Assert.That(() => IrIntegralFloats.Lower(module, null!), Throws.ArgumentNullException);
    Assert.That(IrIntegralFloats.Lower(module, IrType.I64).Functions[0].Body.Statements[0] is IrReturn { Value: IrConvert { Operand.Type.Kind: IrTypeKind.I64 } }, Is.True);
  }

}
