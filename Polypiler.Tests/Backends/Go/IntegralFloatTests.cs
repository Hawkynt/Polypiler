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

  private static IrExpr Number(IrExpr integer) => new IrConvert(IrType.F64, integer);

  private static IrExpr F(double value) => new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(value));

  /// <summary>The package of a function that returns the ECMA-262 text of a number.</summary>
  private static string TextOf(IrExpr number, params IrLocal[] parameters)
    => Emit(LegalizedModule(Returning(IrType.String, parameters, new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [number]))));

  private static readonly TestCaseData[] _wholeTexts = [
    new TestCaseData(Bin(IrBinaryOp.Add, Number(R(_a)), F(1)), "strconv.FormatInt(int64(a)+1, 10)").SetArgDisplayNames("sum"),
    new TestCaseData(Bin(IrBinaryOp.Subtract, Number(R(_a)), Number(R(_u))), "strconv.FormatInt(int64(a)-int64(u), 10)").SetArgDisplayNames("difference"),
    new TestCaseData(new IrUnary(IrUnaryOp.Negate, Number(R(_a))), "strconv.FormatInt(-int64(a), 10)").SetArgDisplayNames("negation, which may be -0"),
    new TestCaseData(Number(R(_u)), "strconv.FormatInt(int64(u), 10)").SetArgDisplayNames("u32"),
    // 2^32 * 2097151 is below 2^53.
    new TestCaseData(Bin(IrBinaryOp.Multiply, Number(R(_u)), F(2097151)), "strconv.FormatInt(int64(u)*2097151, 10)").SetArgDisplayNames("product below 2^53")
  ];

  /// <summary>The text of a number that can only be whole is that of the integer (#4025).</summary>
  [TestCaseSource(nameof(_wholeTexts))]
  public void TheTextOfAWholeNumber_IsThatOfTheInteger(IrExpr number, string written)
    => Assert.That(TextOf(number, _a, _u), Does.Contain(written).And.Not.Contain("plyFormatEcma").And.Not.Contain("float64"));

  private static readonly TestCaseData[] _otherTexts = [
    new TestCaseData(Bin(IrBinaryOp.Multiply, Number(R(_u)), F(2097153))).SetArgDisplayNames("product beyond 2^53"),
    new TestCaseData(Bin(IrBinaryOp.Add, Number(R(_a)), F(1.5))).SetArgDisplayNames("fraction"),
    new TestCaseData(Bin(IrBinaryOp.Add, Number(R(_a)), F(double.NaN))).SetArgDisplayNames("NaN"),
    new TestCaseData(Bin(IrBinaryOp.Add, Number(R(_a)), F(double.PositiveInfinity))).SetArgDisplayNames("infinity"),
    new TestCaseData(Bin(IrBinaryOp.Divide, Number(R(_a)), F(2))).SetArgDisplayNames("quotient"),
    new TestCaseData(Number(R(L("w", IrType.I64)))).SetArgDisplayNames("i64"),
    new TestCaseData(R(L("x", IrType.F64))).SetArgDisplayNames("f64")
  ];

  /// <summary>The text of any other number is the helper's, and the number is computed as before.</summary>
  [TestCaseSource(nameof(_otherTexts))]
  public void TheTextOfAnyOtherNumber_IsTheHelpers(IrExpr number)
    => Assert.That(TextOf(number, _a, _u, L("w", IrType.I64), L("x", IrType.F64)), Does.Contain("return plyFormatEcma(").And.Not.Contain("strconv.FormatInt("));

  [TestCase("const k = (n & 7) * 3; const m = k + 1; return 'n' + m;", false)]
  [TestCase("let k = (n & 7) * 3; for (const c of [1, 2]) k = k + c; return 'n' + k;", true)]
  public void AVariableOfWholeNumbers_IsAnIntegerForItsText(string body, bool grows) {
    var module = JavaScriptFrontend.Import("Count.mjs", "export function count(n) { " + body + " }").Module!;
    Assert.That(string.Join("\n", GoFixtures.Translate(module).Files!.Select(file => file.Content)), grows ? Does.Contain("+ plyFormatEcma(k)") : Does.Contain("strconv.FormatInt(").And.Not.Contain("plyFormatEcma").And.Not.Contain("float64"));
  }

  [Test]
  public void DotNetsTextOfAWholeNumber_KeepsTheSignOfItsZero()
    => Assert.That(Emit(LegalizedModule(Returning(IrType.String, [_a], new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [new IrUnary(IrUnaryOp.Negate, Number(R(_a)))])))), Does.Contain("return plyFormatDotNet("));

  [Test]
  public void TheTextOfAWholeNumber_IsSwitchedOffWithO0030() {
    var module = Returning(IrType.String, [_a], new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [Bin(IrBinaryOp.Add, Number(R(_a)), F(1))]));
    IrType Written(TargetPassOptions? passes) => LegalizedModule(module, passes).Functions[0].Body.Statements.SelectMany(IrTree.Expressions).OfType<IrIntrinsic>().Single().Arguments[0].Type;
    Assert.That(Written(null), Is.EqualTo(IrType.I64));
    Assert.That(Written(TargetPassOptions.None), Is.EqualTo(IrType.F64));
    Assert.That(Written(new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } }), Is.EqualTo(IrType.F64));
  }

  /// <summary>The text of a number the program itself cuts to an integer is not mistaken for one the pass asked for.</summary>
  [TestCase(IrConversion.Trap)]
  [TestCase(IrConversion.Saturate)]
  public void TheTextOfACutNumber_StaysThatOfTheCutNumber(IrConversion contract) {
    var x = L("x", IrType.F64);
    var texts = new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [
      new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [new IrConvert(IrType.I64, R(x), contract)]),
      new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [R(x)])
    ]);
    Assert.That(Emit(LegalizedModule(Returning(IrType.String, [x], texts))), Does.Match(@"strconv\.FormatInt\(plyFloatToInt64\w+\(x\), 10\) \+ plyFormatEcma\(x\)"));
  }

}
