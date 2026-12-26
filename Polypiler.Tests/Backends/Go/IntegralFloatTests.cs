using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// O0030 in Go (#3097): arithmetic of JavaScript numbers that only ever hold whole numbers written with
/// integers, and arithmetic of 64 bits wrapped to 32 written as arithmetic of 32 bits. The packages are
/// built and run in <c>tests/features/lang/go/be-go-integral-floats.feature</c>.
/// </summary>
[TestFixture]
public sealed class IntegralFloatTests {

  private const string Source = """
    const T = [3, 1, 4, 1, 5, 9, 2, 6, 5, 3, 5, 8, 9, 7, 9, 3, 2];
    function a(i) { return (i * 13 + 16) % 17; }
    export function f(i) { i = i | 0; return T[a(i + 9)]; }
    export function g(x) { const p = (x | 0) % 17; return 1 / p; }
    export function next(i) { return T[(i | 0) + 1]; }
    """;

  private static readonly Lazy<IrModule> _module = new(() => JavaScriptFrontend.Import("Whole.mjs", Source).Module! with { Name = "Whole" });

  private static readonly IrLocal _a = L("a", IrType.I32);
  private static readonly IrLocal _b = L("b", IrType.I32);
  private static readonly IrLocal _u = L("u", IrType.U32);

  private static IrModule LegalizedModule(IrModule module, TargetPassOptions? passes = null)
    => GoEmitter.Legalize(module, () => PrecomputedImplementations.Module, GoProfile.Default, FloatMode.Accurate, null, passes);

  private static bool Narrows(IrModule legalized) => legalized.Functions.Any(function => function.Name == "a$integral");

  private static IrExpr Wide(IrLocal local) => new IrConvert(IrType.I64, R(local));

  private static string Wrapped(IrExpr value) => Body(IrType.I32, [_a, _b, _u], new IrConvert(IrType.I32, value));

  [Test]
  public void AnIndexOfWholeNumbers_IsComputedWithIntegers_WhatShowsTheSignOfItsZeroIsNot() {
    var text = string.Join("\n", GoFixtures.Translate(_module.Value).Files!.Select(file => file.Content));
    Assert.That(text, Does.Contain("aIntegral(").And.Contain("math.Mod(float64("));
    var legalized = LegalizedModule(_module.Value);
    Assert.That(legalized.Functions.Single(function => function.Name == "g").Locals.Single(local => local.Name == "p").Type, Is.EqualTo(IrType.F64));
  }

  /// <summary>The number after the largest is no index: Go tests the sum of 64 bits, which is not cut to 32 (#3461).</summary>
  [Test]
  public void AnIndexOfUnknownRange_IsNotCut()
    => Assert.That(string.Join("\n", GoFixtures.Translate(_module.Value).Files!.Select(file => file.Content)), Does.Match(@"\[int64\([a-z]+\)[^\]]*\]").And.Not.Contain("plyConvInt64ToInt32("));

  [Test]
  public void TheOptions_SwitchThePassOff() {
    Assert.That(GoEmitter.IntegralFloats, Is.EqualTo(new PassEntry("O0030", "integral float narrowing", PassStage.Target, PassKind.Optional)));
    Assert.That(Narrows(LegalizedModule(_module.Value)), Is.True);
    Assert.That(Narrows(LegalizedModule(_module.Value, TargetPassOptions.Default)), Is.True);
    Assert.That(Narrows(LegalizedModule(_module.Value, TargetPassOptions.None)), Is.False);
    Assert.That(Narrows(LegalizedModule(_module.Value, new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } })), Is.False);
    Assert.That(Narrows(LegalizedModule(_module.Value, new TargetPassOptions { Disabled = new HashSet<string> { "O0501" } })), Is.True);
  }

  [TestCase("--opt", "default", true)]
  [TestCase("--opt", "none", false)]
  [TestCase("--disable-opt", "O0030", false)]
  public void TheCommandLine_SwitchesThePass(string option, string value, bool narrowed)
    => Assert.That(Narrows(TranslateCommand.Legalize(_module.Value, new Dictionary<string, string> { ["--to"] = "go", [option] = value })), Is.EqualTo(narrowed));

  [Test]
  public void ALegalizedModule_IsLegalizedToItself() {
    var module = JavaScriptFrontend.Import("Most.mjs", "export function most(a, b) { a = a | 0; b = b | 0; return Math.max(a, b) | 0; }").Module!;
    var once = LegalizedModule(module);
    Assert.That(IrText.Of(LegalizedModule(once)), Is.EqualTo(IrText.Of(once)));
  }

  [Test]
  public void NoModule_IsRefused() => Assert.That(() => LegalizedModule(null!), Throws.ArgumentNullException);

  [TestCase(IrBinaryOp.Add, "+")]
  [TestCase(IrBinaryOp.Subtract, "-")]
  [TestCase(IrBinaryOp.Multiply, "*")]
  [TestCase(IrBinaryOp.And, "&")]
  [TestCase(IrBinaryOp.Or, "|")]
  [TestCase(IrBinaryOp.Xor, "^")]
  public void ArithmeticOf64Bits_WrappedTo32_IsArithmeticOf32(IrBinaryOp op, string written)
    => Assert.That(Wrapped(Bin(op, Wide(_a), Wide(_b))), Does.Contain($"return a {written} b\n"));

  [Test]
  public void ATree_WithConstantsInTheRange_IsArithmeticOf32() {
    Assert.That(Wrapped(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, Wide(_a), C(IrType.I64, 4)), C(IrType.I64, int.MaxValue))), Does.Contain("return a*4 + 2147483647\n"));
    Assert.That(Wrapped(Bin(IrBinaryOp.Add, Wide(_a), C(IrType.I64, int.MinValue))), Does.Contain("return a + -2147483648\n"));
  }

  [Test]
  public void WhatNeeds64Bits_KeepsThem() {
    Assert.That(Wrapped(Bin(IrBinaryOp.Add, Wide(_a), C(IrType.I64, int.MaxValue + 1L))), Does.Contain("return int32(int64(a) + 2147483648)"));
    Assert.That(Wrapped(Bin(IrBinaryOp.Add, Wide(_a), Wide(_u))), Does.Contain("return a + int32(u)"), "the low 32 bits need no more");
    Assert.That(Wrapped(Bin(IrBinaryOp.Remainder, Bin(IrBinaryOp.Multiply, Wide(_a), Wide(_b)), C(IrType.I64, 17))), Does.Contain("return int32(int64(a) * int64(b) % 17)"));
    Assert.That(Body(IrType.I32, [_a, _b], new IrConvert(IrType.I32, Bin(IrBinaryOp.Add, Wide(_a), Wide(_b)), IrConversion.Trap)), Does.Contain("return plyConvInt64ToInt32(int64(a) + int64(b))"));
  }

}
