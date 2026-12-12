using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Cost;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Optimize.Saturation;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Optimize.Saturation;

/// <summary>O0602, equality saturation (#2229, ADR 0304): the test design of the issue.</summary>
[TestFixture]
public sealed class EqualitySaturationTests {

  private static readonly IrLocal _x = new("x", IrType.U32);
  private static readonly IrLocal _y = new("y", IrType.U32);

  internal static CostModel Profile(string name)
    => new(TargetCostProfile.Parse(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "optimize", "cost", name + ".yaml")), name + ".yaml"));

  /// <summary>A profile in which one operation of a type is a helper and the others cost the default.</summary>
  internal static CostModel Expensive(string operation, IrType type)
    => new(TargetCostProfile.Parse($"profile: p\nunknownTripCount: 16\ndefault: {{ latency: 2, size: 2 }}\noperations:\n  {operation}.{type}:\n    native: {{ latency: 40, size: 8 }}\nloop: {{ overhead: 2 }}\nsource: {{ kind: fixture, issue: \"#2229\" }}\n", "expensive.yaml"));

  private static IrExpr X => new IrLocalRef(_x);

  private static IrConst U(long value) => new(IrType.U32, value);

  private static IrModule Returning(IrExpr value, params IrLocal[] parameters)
    => new("M", [new IrFunction("F", true, value.Type, parameters.Length == 0 ? [_x] : parameters, [], new IrBlock([new IrReturn(value)]))]);

  private static OptimizationResult Optimize(IrModule module, string profile, long? units = null)
    => Optimizer.Run(module, new OptimizerOptions { Costs = Profile(profile), Budget = units is { } budget ? new(0, budget) : OptimizationBudget.Default });

  private static IrExpr Returned(OptimizationResult result) => ((IrReturn)IrAlternatives.Chosen(result.Module.Functions[0]).Body.Statements[^1]).Value!;

  /// <summary>Test design 1 and 2: <c>x * 15</c> is the shift form where a multiply is a helper, a multiply where it is native.</summary>
  [TestCase("narrow", "Sub(Shl(x, 4), x)")]
  [TestCase("wide", "Mul(x, 15)")]
  public void TheExtractedForm_FollowsTheProfile(string profile, string form) {
    var result = Optimize(Returning(new IrBinary(IrBinaryOp.Multiply, X, U(15))), profile);
    Assert.That(SaturationForm.Of(Returned(result)), Is.EqualTo(form));
    Assert.That(result.Applications.Any(application => application.Id == O0602EqualitySaturation.Id), Is.EqualTo(profile == "narrow"));
    if (profile == "narrow")
      Assert.That(result.Remarks.OfType<AppliedRemark>().Single(remark => remark.Rule == O0602EqualitySaturation.Id),
        Has.Property(nameof(AppliedRemark.Detail)).EqualTo("saturated").And.Property(nameof(AppliedRemark.Proof)).EqualTo(SaturationRewrite.Identity));
  }

  /// <summary>Test design 3: a checked multiplication is no region and stays.</summary>
  [Test]
  public void ACheckedMultiplication_IsNotRewritten() {
    var checkedProduct = new IrBinary(IrBinaryOp.MultiplyChecked, new IrLocalRef(new IrLocal("x", IrType.I32)), new IrConst(IrType.I32, 15));
    var local = ((IrLocalRef)checkedProduct.Left).Local;
    var result = Optimize(Returning(checkedProduct, local), "narrow");
    Assert.That(Returned(result), Is.EqualTo(checkedProduct));
    Assert.That(result.Applications, Is.Empty);
  }

  /// <summary>Test design 4: a region holding a load is not saturated; the arithmetic inside the index is.</summary>
  [Test]
  public void ALoad_EndsTheRegion() {
    var array = new IrLocal("a", IrType.Array(IrType.U32));
    var index = new IrLocal("i", IrType.I32);
    var load = new IrArrayLoad(new IrLocalRef(array), new IrLocalRef(index));
    var result = Optimize(Returning(new IrBinary(IrBinaryOp.Multiply, load, U(15)), array, index), "narrow");
    Assert.That(SaturationForm.Of(Returned(result)), Is.EqualTo("Mul(a[i], 15)"));
    Assert.That(SaturationTerms.InRegion(new IrBinary(IrBinaryOp.Multiply, load, U(15))), Is.False);
  }

  /// <summary>Test design 5: a budget too small for the region stops its saturation, keeps a valid form and reports PLY0352.</summary>
  [Test]
  public void AnExhaustedBudget_KeepsTheBestFormSoFarAndStops() {
    IrExpr deep = X;
    for (var level = 0; level < 12; ++level)
      deep = new IrBinary(level % 2 == 0 ? IrBinaryOp.Add : IrBinaryOp.Xor, new IrBinary(IrBinaryOp.Multiply, deep, U(3 + level)), new IrLocalRef(_y));
    var module = Returning(deep, _x, _y);
    var result = Optimize(module, "narrow", units: 400);
    Assert.That(result.Stops, Has.Some.EqualTo(OptimizationStop.Budget(OptimizationStop.SaturationStage, "F")));
    Assert.That(result.Stops.Single(stop => stop.Stage == OptimizationStop.SaturationStage).ToString(), Does.Contain("cheapest form found so far"));
    Assert.That(IrVerifier.Verify(result.Module), Is.Empty);
    SaturationOracle.Agrees(deep, Returned(result), [_x, _y], 4096);
  }

  /// <summary>Test design 6: by 0 the product folds, by 1 it is the value, by 2^31 a shift on a profile without a multiplier.</summary>
  [TestCase(0, "narrow", "0")]
  [TestCase(1, "narrow", "x")]
  [TestCase(1L << 31, "narrow", "Shl(x, 31)")]
  [TestCase(1L << 31, "wide", "Mul(x, 2147483648)")]
  public void AConstantFactor_IsFoldedKeptOrShifted(long factor, string profile, string form)
    => Assert.That(SaturationForm.Of(Returned(Optimize(Returning(new IrBinary(IrBinaryOp.Multiply, X, U(factor))), profile))), Is.EqualTo(form));

  /// <summary>Test design 7: twenty runs give one result.</summary>
  [Test]
  public void TwentyRuns_GiveOneHash() {
    IrExpr value = new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Multiply, X, U(15)), new IrBinary(IrBinaryOp.Multiply, new IrLocalRef(_y), U(9)));
    value = new IrBinary(IrBinaryOp.Xor, value, new IrBinary(IrBinaryOp.ShiftLeft, X, new IrConst(IrType.I32, 3)));
    var module = Returning(value, _x, _y);
    var hashes = Enumerable.Range(0, 20).Select(_ => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SaturationForm.Of(Returned(Optimize(module, "narrow"))))))).Distinct().ToList();
    Assert.That(hashes, Has.Count.EqualTo(1));
  }

  /// <summary>Without a cost model, or switched off, O0602 does not run.</summary>
  [Test]
  public void WithoutACostModelOrSwitchedOff_NothingIsSaturated() {
    var module = Returning(new IrBinary(IrBinaryOp.Multiply, X, U(15)));
    Assert.That(Optimizer.Run(module, new OptimizerOptions()).Applications, Is.Empty);
    Assert.That(Optimizer.Run(module, new OptimizerOptions { Costs = Profile("narrow"), Disabled = new HashSet<string> { "O0602" } }).Applications, Is.Empty);
    Assert.That(Optimizer.Run(module, new OptimizerOptions { Costs = Profile("narrow"), Level = OptimizationLevel.None }).Applications, Is.Empty);
  }

  /// <summary>The replacement keeps the region as the original part of an alternative (ADR 0400).</summary>
  [Test]
  public void TheReplacement_KeepsTheRegionAsItsOriginal() {
    var product = new IrBinary(IrBinaryOp.Multiply, X, U(15));
    var result = Optimizer.Run(Returning(product), new OptimizerOptions { Costs = Profile("narrow"), KeepAlternatives = true });
    var returned = ((IrReturn)result.Module.Functions[0].Body.Statements[0]).Value;
    Assert.That(returned, Is.TypeOf<IrAlternative>());
    Assert.That(((IrAlternative)returned!).Original, Is.EqualTo(product));
  }

  /// <summary>
  /// Every region the identities change computes what it computed, for every value of the low 16 bits of
  /// its variable and half as many random values of 32 or 64 bits (the IR computes on integers of 32 and
  /// 64 bits only).
  /// </summary>
  [Category("Slow"), Category("Exhaustive")]
  [TestCase(IrTypeKind.U32)]
  [TestCase(IrTypeKind.I32)]
  [TestCase(IrTypeKind.U64)]
  [TestCase(IrTypeKind.I64)]
  public void EveryExtractedRegion_AgreesForEveryValueAt16Bits(IrTypeKind kind) => Regions(kind, 1 << 16);

  /// <summary>The slice of the check above the fast tier runs: every value of the low 10 bits at 32 bits.</summary>
  [Test]
  public void EveryExtractedRegion_AgreesForEveryValueAt10Bits() => Regions(IrTypeKind.U32, 1 << 10);

  private static void Regions(IrTypeKind kind, int values) {
    var type = kind switch { IrTypeKind.U32 => IrType.U32, IrTypeKind.I32 => IrType.I32, IrTypeKind.U64 => IrType.U64, _ => IrType.I64 };
    var x = new IrLocal("x", type);
    IrExpr K(long value) => new IrConst(type, IrOperators.Wrap(type, value));
    IrExpr V() => new IrLocalRef(x);
    IrExpr S(int count) => new IrConst(IrType.I32, count);
    var regions = new List<IrExpr>();
    foreach (var factor in new long[] { 0, 1, 2, 3, 5, 7, 9, 15, 17, 255, 257, 0x7FFF, 0x8000, 0xFFFF })
      regions.Add(new IrBinary(IrBinaryOp.Multiply, V(), K(factor)));
    regions.Add(new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Multiply, V(), K(3)), new IrBinary(IrBinaryOp.Multiply, V(), K(5))));
    regions.Add(new IrBinary(IrBinaryOp.Subtract, new IrBinary(IrBinaryOp.Multiply, V(), K(9)), V()));
    regions.Add(new IrBinary(IrBinaryOp.Add, V(), V()));
    regions.Add(new IrBinary(IrBinaryOp.Add, V(), new IrBinary(IrBinaryOp.Multiply, V(), K(6))));
    {
      foreach (var count in new[] { 0, 1, 4, 15, 16, 31, 33 })
        regions.Add(new IrBinary(IrBinaryOp.ShiftLeft, V(), S(count)));
      foreach (var factor in new long[] { 0x80000000, 0xFFFFFFFF, 0x7FFFFFFF, 0x10001, 65535, 65537 })
        regions.Add(new IrBinary(IrBinaryOp.Multiply, V(), K(factor)));
      regions.Add(new IrBinary(IrBinaryOp.Xor, new IrBinary(IrBinaryOp.And, V(), K(0x0F0F)), new IrBinary(IrBinaryOp.Or, K(3), V())));
      regions.Add(new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.ShiftLeft, V(), S(3)), new IrBinary(IrBinaryOp.ShiftLeft, V(), S(1))));
    }

    Assert.That(regions.Select(region => IrOperators.Accepts(((IrBinary)region).Op, ((IrBinary)region).Left.Type, ((IrBinary)region).Right.Type)), Is.All.True);
    var changed = 0;
    foreach (var expensive in new[] { "Multiply", "ShiftLeft" })
      foreach (var region in regions) {
        var result = O0602EqualitySaturation.Run(new IrFunction("F", true, type, [x], [], new IrBlock([new IrReturn(region)])), Expensive(expensive, type), Objective.Balanced, 1_000_000);
        var extracted = IrAlternatives.Chosen(((IrReturn)result.Function.Body.Statements[0]).Value!);
        changed += result.Regions.Count;
        SaturationOracle.Agrees(region, extracted, [x], values, enumerate: true);
        SaturationOracle.Agrees(region, extracted, [x], values / 2);
      }

    Assert.That(changed, Is.GreaterThan(regions.Count / 2));
  }

}

/// <summary>Checks that two expressions over the same locals agree, by evaluating both independently of the optimizer.</summary>
internal static class SaturationOracle {

  /// <summary>Both expressions give the same value at <paramref name="count"/> values of the locals: random ones, or with <paramref name="enumerate"/> the first local counting up from 0.</summary>
  public static void Agrees(IrExpr before, IrExpr after, IReadOnlyList<IrLocal> locals, int count, bool enumerate = false) {
    var random = new Random(602);
    for (var at = 0; at < count; ++at) {
      var values = locals.Select((local, index) => new IrConst(local.Type, IrOperators.Wrap(local.Type, index == 0 && enumerate ? at : random.NextInt64()))).ToList();
      var expected = Evaluate(before, locals, values);
      var actual = Evaluate(after, locals, values);
      if (actual != expected)
        Assert.Fail($"{SaturationForm.Of(before)} gives {expected}, {SaturationForm.Of(after)} gives {actual} at {string.Join(", ", values.Select(value => value.Value))}");
    }
  }

  /// <summary>The value of a region at given values of its locals, computed here from the semantics of the IR, independently of the optimizer.</summary>
  private static long Evaluate(IrExpr expression, IReadOnlyList<IrLocal> locals, IReadOnlyList<IrConst> values) {
    switch (IrAlternatives.Chosen(expression)) {
      case IrConst constant:
        return IrOperators.Wrap(constant.Type, constant.Value);
      case IrLocalRef reference:
        return values[locals.ToList().FindIndex(local => ReferenceEquals(local, reference.Local))].Value;
      case IrConvert conversion:
        return IrOperators.Wrap(conversion.Type, Evaluate(conversion.Operand, locals, values));
      case IrUnary unary:
        var operand = Evaluate(unary.Operand, locals, values);
        return IrOperators.Wrap(unary.Type, unary.Op == IrUnaryOp.Negate ? unchecked(-operand) : ~operand);
      case IrBinary binary:
        var type = binary.Type;
        var left = Evaluate(binary.Left, locals, values);
        var right = Evaluate(binary.Right, locals, values);
        var count = (int)(right & (type.Bits == 64 ? 63 : 31));
        var unsigned = type.Bits == 64 ? unchecked((ulong)left) : unchecked((ulong)left) & ((1UL << type.Bits) - 1);
        return IrOperators.Wrap(type, binary.Op switch {
          IrBinaryOp.Add => unchecked(left + right),
          IrBinaryOp.Subtract => unchecked(left - right),
          IrBinaryOp.Multiply => unchecked(left * right),
          IrBinaryOp.And => left & right,
          IrBinaryOp.Or => left | right,
          IrBinaryOp.Xor => left ^ right,
          IrBinaryOp.ShiftLeft => unchecked((long)(unsigned << count)),
          IrBinaryOp.ShiftRight when type.IsSigned => left >> count,
          IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical => unchecked((long)(unsigned >> count)),
          var op => throw new NotSupportedException(op.ToString())
        });
      case var other:
        throw new NotSupportedException(other.GetType().Name);
    }
  }

}

/// <summary>An expression in the notation of the feature: <c>Sub(Shl(x, 4), x)</c>.</summary>
public static class SaturationForm {

  /// <summary>The expression, its alternatives as their chosen part.</summary>
  public static string Of(IrExpr expression) => IrAlternatives.Chosen(expression) switch {
    IrConst constant => constant.Type.IsSigned ? constant.Value.ToString(CultureInfo.InvariantCulture) : unchecked((ulong)constant.Value).ToString(CultureInfo.InvariantCulture),
    IrLocalRef reference => reference.Local.Name,
    IrArrayLoad load => $"{Of(load.Array)}[{Of(load.Index)}]",
    IrBinary binary => $"{Name(binary.Op)}({Of(binary.Left)}, {Of(binary.Right)})",
    IrUnary unary => $"{unary.Op}({Of(unary.Operand)})",
    IrConvert conversion => $"({conversion.Type}){Of(conversion.Operand)}",
    IrIntrinsic intrinsic => $"{intrinsic.Op}({string.Join(", ", intrinsic.Arguments.Select(Of))})",
    var other => other.GetType().Name
  };

  private static string Name(IrBinaryOp op) => op switch {
    IrBinaryOp.Subtract => "Sub",
    IrBinaryOp.Multiply => "Mul",
    IrBinaryOp.MultiplyChecked => "MulChecked",
    IrBinaryOp.ShiftLeft => "Shl",
    IrBinaryOp.ShiftRight => "Shr",
    IrBinaryOp.ShiftRightLogical => "ShrLogical",
    var other => other.ToString()
  };

}

/// <summary>
/// The differential measurement of #2229: every function of the prototype fixtures whose parameters and
/// result are integers of 32 or 64 bits computes the same at <c>--opt none</c> and at <c>--opt default</c>
/// with the cost model of either test profile, on random inputs from the seed 602 - half of them small,
/// so that loops bounded by an argument end - within a step budget of the interpreter.
/// </summary>
[TestFixture, Category("Slow"), Category("Exhaustive")]
public sealed class EqualitySaturationDifferentialTests {

  private static IEnumerable<string> Fixtures()
    => new[] { "recognize", "bits" }.SelectMany(folder => Directory.EnumerateFiles(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "prototype", folder), "*.cs"))
      .Concat(new[] { "Operators.cs", "Numbers.cs", "Statements.cs", "Crc32.cs", "Fnv1a.cs", "Adler32.cs" }.Select(name => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "prototype", name)))
      .Order(StringComparer.Ordinal)
      .Select(path => Path.GetRelativePath(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "prototype"), path));

  [TestCaseSource(nameof(Fixtures))]
  public void TheFixture_ComputesTheSameWithAndWithoutSaturation(string fixture) {
    var imported = Polypiler.Core.Frontends.CSharp.CSharpFrontend.Import(Path.GetFileName(fixture), File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "prototype", fixture)));
    Assert.That(imported.Module, Is.Not.Null);
    var none = imported.Module!;
    if (none.Globals.Count > 0)
      Assert.Ignore($"{fixture} has globals, which a call within a step budget does not initialise.");

    var optimized = new[] { "narrow", "wide" }.Select(profile => IrAlternatives.Chosen(Optimizer.Run(none, new OptimizerOptions { Costs = EqualitySaturationTests.Profile(profile) }).Module)).ToList();
    var random = new Random(602);
    var compared = 0;
    foreach (var function in none.Functions.Where(function => function.IsPublic && function.ReturnType.IsWideInteger && !function.ReturnType.IsEnum
      && function.Parameters.All(parameter => parameter.Type.IsWideInteger && !parameter.Type.IsEnum))) {
      for (var run = 0; run < Runs; ++run) {
        // Half the inputs small, so that loops bounded by an argument end; half anywhere in the type.
        var arguments = function.Parameters.Select(parameter => Host(parameter.Type, run % 2 == 0 ? random.NextInt64(-64, 65) : random.NextInt64(long.MinValue, long.MaxValue))).ToArray();
        if (Outcome(none, function.Name, arguments, Steps) is not { } expected)
          continue;

        foreach (var module in optimized)
          Assert.That(Outcome(module, function.Name, arguments, 4 * Steps), Is.EqualTo(expected), $"{function.Name}({string.Join(", ", arguments)})");
        ++compared;
      }
    }

    if (compared == 0)
      Assert.Ignore($"{fixture} has no function of integers that ends within {Steps} steps on the inputs drawn.");
  }

  private const int Runs = 2_000;

  private const long Steps = 100_000;

  private static object Host(IrType type, long value) => type.Kind switch {
    IrTypeKind.I32 => unchecked((int)value),
    IrTypeKind.U32 => unchecked((uint)value),
    IrTypeKind.I64 => value,
    _ => unchecked((ulong)value)
  };

  /// <summary>What a call gives, by its value or the exception it throws; <see langword="null"/> where it needs more than the steps.</summary>
  private static string? Outcome(IrModule module, string function, object[] arguments, long steps) {
    try {
      return Convert.ToString(IrInterpreter.Call(module, function, arguments, steps), CultureInfo.InvariantCulture) ?? "null";
    } catch (IrBudgetException) {
      return null;
    } catch (IrException exception) {
      return exception.GetType().Name;
    }
  }

}
