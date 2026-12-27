using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// A number clamped to the range of an integer type and converted to it is one saturating conversion (#3670).
/// <c>be-go-saturated-clamps.feature</c> compares what the packages compute with .NET.
/// </summary>
[TestFixture]
public sealed class SaturatedClampTests {

  private static readonly IrLocal _x = L("x", IrType.F64);

  private static readonly IrLocal _single = L("s", IrType.F32);

  private static readonly IrLocal _y = L("y", IrType.F64);

  private static readonly IrLocal _n = L("n", IrType.I32);

  private static IrIntrinsic Call(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrIntrinsic Clamp(IrExpr value, double low, double high)
    => value.Type == IrType.F32 ? Call(IrIntrinsicOp.Clamp, IrType.F32, value, F32((float)low), F32((float)high)) : Call(IrIntrinsicOp.Clamp, IrType.F64, value, F64(low), F64(high));

  private static IrIntrinsic Clamp(IrExpr value, long low, long high) => Call(IrIntrinsicOp.Clamp, value.Type, value, C(value.Type, low), C(value.Type, high));

  private static IrConvert Sat(IrType type, IrExpr value) => new(type, value, IrConversion.Saturate);

  /// <summary>A cast of C#: through <c>i32</c>, as the frontend writes one to a narrow type.</summary>
  private static IrConvert Cast(IrType type, IrExpr value) => new(type, Sat(IrType.I32, value));

  private static IrModule Module(IrExpr value) {
    var module = Returning(value.Type, [_x, _single, _y, _n], value);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return module;
  }

  /// <summary>What the value is rewritten to.</summary>
  private static IrExpr Written(IrExpr value)
    => ((IrReturn)GoSaturatedClamps.Run(Module(value)).Functions.Single(function => function.Name == "f").Body.Statements[^1]).Value!;

  private static void Stays(IrExpr value) {
    var module = Module(value);
    Assert.That(GoSaturatedClamps.Run(module), Is.SameAs(module));
  }

  private static IrBinary By(IrBinaryOp op, IrExpr left, double right) => Bin(op, left, F64(right));

  [Test]
  public void AClampInFrontOfTheConversion_IsLeftOut() => Assert.Multiple(() => {
    Assert.That(Written(Cast(IrType.U8, Clamp(R(_x), 0.0, 255.0))), Is.EqualTo(Sat(IrType.U8, R(_x))));
    Assert.That(Written(Cast(IrType.U8, Clamp(R(_single), 0.0, 255.0))), Is.EqualTo(Sat(IrType.U8, R(_single))));
    Assert.That(Written(Sat(IrType.I32, Clamp(R(_x), 0.0, 255.0))), Is.EqualTo(new IrConvert(IrType.I32, Sat(IrType.U8, R(_x)))));
  });

  [Test]
  public void AClampBehindTheConversion_IsLeftOut() => Assert.Multiple(() => {
    Assert.That(Written(Clamp(Sat(IrType.I32, R(_x)), 0L, 255L)), Is.EqualTo(new IrConvert(IrType.I32, Sat(IrType.U8, R(_x)))));
    Assert.That(Written(new IrConvert(IrType.U8, Clamp(Sat(IrType.I64, R(_x)), 0L, 255L))), Is.EqualTo(Sat(IrType.U8, R(_x))));
    Assert.That(Written(new IrConvert(IrType.U8, Clamp(Sat(IrType.I32, R(_x)), 0L, 255L), IrConversion.Trap)), Is.EqualTo(Sat(IrType.U8, R(_x))), "a checked cast of a number that fits");
  });

  [Test]
  public void MinimaAndMaxima_AreClamps_WithTheConstantOnEitherSide() => Assert.Multiple(() => {
    Assert.That(Written(Cast(IrType.U8, Call(IrIntrinsicOp.Max, IrType.F64, F64(0), Call(IrIntrinsicOp.Min, IrType.F64, R(_x), F64(255))))), Is.EqualTo(Sat(IrType.U8, R(_x))));
    Assert.That(Written(new IrConvert(IrType.U8, Call(IrIntrinsicOp.Min, IrType.I32, C(IrType.I32, 255), Call(IrIntrinsicOp.Max, IrType.I32, Sat(IrType.I32, R(_x)), I(0))))), Is.EqualTo(Sat(IrType.U8, R(_x))));
    Assert.That(Written(new IrConvert(IrType.U8, Call(IrIntrinsicOp.Max, IrType.I32, I(0), Sat(IrType.I32, Call(IrIntrinsicOp.Min, IrType.F64, R(_x), F64(255)))))), Is.EqualTo(Sat(IrType.U8, R(_x))), "one bound on each side of the conversion");
  });

  private static readonly (IrType Type, double Low, double High)[] _limits = [
    (IrType.I8, sbyte.MinValue, sbyte.MaxValue), (IrType.U8, 0, byte.MaxValue), (IrType.I16, short.MinValue, short.MaxValue), (IrType.U16, 0, ushort.MaxValue),
    (IrType.I32, int.MinValue, int.MaxValue), (IrType.U32, 0, uint.MaxValue), (IrType.I64, long.MinValue, long.MaxValue), (IrType.U64, 0, ulong.MaxValue)
  ];

  [Test]
  public void TheLimitsOfEveryIntegerType_AreFound() => Assert.Multiple(() => {
    foreach (var (type, low, high) in _limits)
      Assert.That(Written(Sat(type, Clamp(R(_x), low, high))), Is.EqualTo(Sat(type, R(_x))), type.ToString());
  });

  private static readonly IrIntrinsicOp[] _roundings = [IrIntrinsicOp.Floor, IrIntrinsicOp.Ceiling, IrIntrinsicOp.Truncate, IrIntrinsicOp.RoundEven, IrIntrinsicOp.RoundAway, IrIntrinsicOp.RoundHalfUp];

  [Test]
  public void ARoundingBehindTheClamp_StaysAlone() => Assert.Multiple(() => {
    foreach (var rounding in _roundings) {
      var written = Written(Cast(IrType.U8, Call(rounding, IrType.F64, Clamp(R(_x), 0.0, 255.0))));
      Assert.That(written, Is.EqualTo(Sat(IrType.U8, ((IrConvert)written).Operand)), rounding.ToString());
      Assert.That(((IrConvert)written).Operand is IrIntrinsic { Arguments: [IrLocalRef { Local: var local }] } rounded && rounded.Op == rounding && local == _x, rounding.ToString());
    }
  });

  [Test]
  public void StepsThatKeepTheOrder_CarryTheBounds() => Assert.Multiple(() => {
    var unit = Clamp(R(_x), 0.0, 1.0);
    Assert.That(Written(Cast(IrType.U8, By(IrBinaryOp.Add, By(IrBinaryOp.Multiply, unit, 255), 0.5))), Is.EqualTo(Sat(IrType.U8, By(IrBinaryOp.Add, By(IrBinaryOp.Multiply, R(_x), 255), 0.5))));
    Assert.That(Written(Cast(IrType.U8, Bin(IrBinaryOp.Add, F64(0.5), Bin(IrBinaryOp.Multiply, F64(255), unit)))), Is.EqualTo(Sat(IrType.U8, Bin(IrBinaryOp.Add, F64(0.5), Bin(IrBinaryOp.Multiply, F64(255), R(_x))))));
    Assert.That(Written(Cast(IrType.U8, By(IrBinaryOp.Divide, Clamp(R(_x), 0.0, 510.0), 2))), Is.EqualTo(Sat(IrType.U8, By(IrBinaryOp.Divide, R(_x), 2))));
    Assert.That(Written(Cast(IrType.I8, By(IrBinaryOp.Subtract, Clamp(R(_x), 0.0, 255.0), 128))), Is.EqualTo(Sat(IrType.I8, By(IrBinaryOp.Subtract, R(_x), 128))));
    Assert.That(Written(Cast(IrType.U8, new IrConvert(IrType.F64, Clamp(R(_single), 0.0, 255.0)))), Is.EqualTo(Sat(IrType.U8, new IrConvert(IrType.F64, R(_single)))));
    Assert.That(Written(Cast(IrType.U8, new IrConvert(IrType.F32, Clamp(R(_x), 0.0, 255.0)))), Is.EqualTo(Sat(IrType.U8, new IrConvert(IrType.F32, R(_x)))));
  });

  [Test]
  public void ABound_IsRoundedAsTheStepRounds() {
    // 255.99999 is below 256 as a double; the single next to 255.999999999 is 256, whose cast to a byte is 0.
    var value = Clamp(R(_x), 0.0, 255.999999999);
    Assert.That(Written(Cast(IrType.U8, value)), Is.EqualTo(Sat(IrType.U8, R(_x))));
    Stays(Cast(IrType.U8, new IrConvert(IrType.F32, value)));
  }

  [TestCase(0.0, 254.0), TestCase(0.0, 254.999), TestCase(0.0, 256.0), TestCase(1.0, 255.0), TestCase(-1.0, 255.0)]
  public void BoundsNextToTheLimits_Stay(double low, double high) => Stays(Cast(IrType.U8, Clamp(R(_x), low, high)));

  [TestCase(0.0, 255.999), TestCase(-0.0, 255.0), TestCase(-0.999, 255.0), TestCase(0.999, 255.0)]
  public void BoundsThatTruncateToTheLimits_AreTheLimits(double low, double high)
    => Assert.That(Written(Cast(IrType.U8, Clamp(R(_x), low, high))), Is.EqualTo(Sat(IrType.U8, R(_x))));

  [Test]
  public void BoundsOfIntegersNextToTheLimits_Stay() {
    Stays(Clamp(Sat(IrType.I32, R(_x)), 0L, 254L));
    Stays(Clamp(Sat(IrType.I32, R(_x)), 0L, 256L));
    Stays(Clamp(Sat(IrType.I32, R(_x)), 1L, 255L));
    Stays(new IrConvert(IrType.U8, Clamp(Sat(IrType.I32, R(_x)), -1L, 254L)));
  }

  [Test]
  public void StepsThatMayTurnTheOrder_Stay() {
    var unit = Clamp(R(_x), 0.0, 1.0);
    Stays(Cast(IrType.I8, By(IrBinaryOp.Multiply, Clamp(R(_x), -127.0, 128.0), -1)));
    Stays(Cast(IrType.U8, By(IrBinaryOp.Multiply, Clamp(R(_x), 0.0, 255.0), 0)));
    Stays(Cast(IrType.U8, By(IrBinaryOp.Divide, unit, -1.0)));
    Stays(Cast(IrType.U8, Bin(IrBinaryOp.Subtract, F64(255), Clamp(R(_x), 0.0, 255.0))));
    Stays(Cast(IrType.U8, Bin(IrBinaryOp.Divide, F64(255), Clamp(R(_x), 0.0, 255.0))));
    Stays(Cast(IrType.U8, By(IrBinaryOp.Add, Clamp(R(_x), 0.0, 255.0), double.PositiveInfinity)));
    Stays(Cast(IrType.U8, By(IrBinaryOp.Remainder, Clamp(R(_x), 0.0, 255.0), 300)));
    Stays(Cast(IrType.U8, Bin(IrBinaryOp.Multiply, Clamp(R(_x), 0.0, 255.0), R(_y))));
    Stays(Cast(IrType.U8, new IrUnary(IrUnaryOp.Negate, Clamp(R(_x), -255.0, 0.0))));
    Stays(Cast(IrType.U8, Call(IrIntrinsicOp.Sqrt, IrType.F64, Clamp(R(_x), 0.0, 65025.0))));
  }

  [Test]
  public void WhatTraps_OrIsNoConstant_Stays() {
    Stays(new IrConvert(IrType.U8, Clamp(R(_x), 0.0, 255.0), IrConversion.Trap));
    Stays(Cast(IrType.U8, Clamp(R(_x), 255.0, 0.0)));
    Stays(new IrConvert(IrType.U8, Clamp(Sat(IrType.I32, R(_x)), 255L, 0L)));
    Stays(Cast(IrType.U8, Clamp(R(_x), double.NaN, 255.0)));
    Stays(Cast(IrType.U8, Clamp(R(_x), 0.0, double.NaN)));
    Stays(Cast(IrType.U8, Call(IrIntrinsicOp.Clamp, IrType.F64, R(_x), F64(0), R(_y))));
    Stays(Clamp(Sat(IrType.I32, R(_x)), 0L, 255L) with { Arguments = [Sat(IrType.I32, R(_x)), I(0), R(_n)] });
    Stays(Call(IrIntrinsicOp.Min, IrType.I32, Sat(IrType.I32, R(_x)), R(_n)));
  }

  [Test]
  public void AConversionWithoutAClamp_AndAClampOfAnInteger_Stay() {
    Stays(Cast(IrType.U8, R(_x)));
    Stays(new IrConvert(IrType.I32, Sat(IrType.U8, R(_x))));
    Stays(new IrConvert(IrType.U8, Clamp(R(_n), 0L, 255L)));
    Stays(Clamp(R(_x), 0.0, 255.0));
  }

  [Test]
  public void AConversionOfEcmaScript_SaturatesWhereTheBoundsLieInItsType() {
    Assert.That(Written(new IrConvert(IrType.U8, Call(IrIntrinsicOp.ToInt32, IrType.I32, Clamp(R(_x), 0.0, 255.0)))), Is.EqualTo(Sat(IrType.U8, R(_x))));
    Assert.That(Written(Call(IrIntrinsicOp.ToUint32, IrType.U32, Clamp(R(_x), 0.0, uint.MaxValue))), Is.EqualTo(Sat(IrType.U32, R(_x))));
    Stays(Call(IrIntrinsicOp.ToInt32, IrType.I32, Clamp(R(_x), 0.0, uint.MaxValue)));
    Stays(Call(IrIntrinsicOp.ToUint32, IrType.U32, Clamp(R(_x), -1.0, 255.0)));
    Stays(Clamp(Call(IrIntrinsicOp.ToInt32, IrType.I32, R(_x)), 0L, 255L));
  }

  [Test]
  public void ThePass_IsPartOfO0008() {
    var module = Module(Cast(IrType.U8, Clamp(R(_x), 0.0, 255.0)));
    string Text(TargetPassOptions passes) => string.Join("\n", GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, passes).Files.Select(file => file.Content));
    Assert.Multiple(() => {
      Assert.That(Text(TargetPassOptions.Default), Does.Contain("return plyFloatToUint8Sat(x)\n"));
      Assert.That(Text(TargetPassOptions.None), Does.Contain("plyClampFloat64("));
      Assert.That(Text(new() { Disabled = new HashSet<string> { GoEmitter.KnownBounds.Id } }), Does.Contain("plyClampFloat64("));
      Assert.Throws<ArgumentNullException>(() => GoSaturatedClamps.Run(null!));
    });
  }

}
