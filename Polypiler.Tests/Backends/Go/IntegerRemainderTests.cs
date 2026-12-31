using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Remainders of doubles that only hold whole numbers as remainders of integers (#4168): in an index, where Go panics for a
/// divisor of 0 as the conversion of the NaN does, and anywhere the divisor is above 0. The packages are built and run in
/// <c>tests/features/lang/go/be-go-exact-indexes.feature</c>.
/// </summary>
[TestFixture]
public sealed class IntegerRemainderTests {

  private static readonly IrLocal _a = L("a", IrType.Array(IrType.I32));
  private static readonly IrLocal _b = L("b", IrType.Array(IrType.U8));
  private static readonly IrLocal _s = L("s", IrType.List(IrType.I32));
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _d = L("d", IrType.I32);
  private static readonly IrLocal _u = L("u", IrType.U32);
  private static readonly IrLocal _x = L("x", IrType.F64);

  private static readonly IrGlobal _held = new("held", IrType.I32, I(5));

  private static readonly IrFunction _next = Function("next", IrType.I32, [_n], new IrGlobalAssign(_held, R(_n)), new IrReturn(R(_n))) with { IsPublic = false };

  private static IrExpr Next => new IrCall("next", IrType.I32, [R(_n)]);

  private static IrConvert Float(IrExpr number) => new(IrType.F64, number);

  private static IrConvert Float(IrLocal number) => Float(R(number));

  private static IrBinary Mod(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Remainder, left, right);

  private static IrBinary Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrBinary Times(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Multiply, left, right);

  private static IrConvert Checked(IrExpr number, IrType? type = null) => new(type ?? IrType.I32, number, IrConversion.Trap);

  private static IrIntrinsic Word(IrExpr number, bool isSigned = true) => new(isSigned ? IrIntrinsicOp.ToInt32 : IrIntrinsicOp.ToUint32, isSigned ? IrType.I32 : IrType.U32, [number]);

  private static IrExpr Length(IrLocal array) => new IrArrayLength(R(array));

  private static IrExpr At(IrExpr index) => new IrArrayLoad(R(_a), Checked(index));

  private static IrModule Module(IrType result, params IrStmt[] body) => new("M", [Function("f", result, [_a, _b, _s, _n, _d, _u, _x], body), _next]) { Globals = [_held] };

  private static string Optimized(IrModule module, TargetPassOptions? passes = null)
    => string.Join("\n", GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, passes ?? TargetPassOptions.Default).Files.Select(file => file.Content));

  private static string BodyOf(IrModule module, TargetPassOptions? passes = null) {
    var text = Optimized(module, passes);
    var start = text.IndexOf('\n', text.IndexOf("func F(", StringComparison.Ordinal)) + 1;
    return text[start..text.IndexOf("\n}\n", start, StringComparison.Ordinal)].Replace("\n\t", "\n", StringComparison.Ordinal)[1..];
  }

  private static string Value(IrExpr value, TargetPassOptions? passes = null) => BodyOf(Module(value.Type, new IrReturn(value)), passes);

  private static string Done(IrStmt statement) => BodyOf(Module(IrType.Void, statement));

  // ---- An index -------------------------------------------------------------------------------

  [Test]
  public void AnIndexByALength_IsGosRemainder() => Assert.Multiple(() => {
    Assert.That(Value(At(Mod(Float(_n), Float(Length(_a))))), Is.EqualTo("return a[n%int32(len(a))]"));
    Assert.That(Value(At(Mod(Float(_n), Float(_d)))), Is.EqualTo("return a[n%d]"));
    Assert.That(Value(new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(_s), Checked(Mod(Float(_n), Float(_d)))])), Is.EqualTo("return (*s)[n%d]"));
    Assert.That(Value(new IrIntrinsic(IrIntrinsicOp.LoadBig, IrType.U32, [R(_b), Checked(Mod(Float(_n), Float(_d)))])), Is.EqualTo("return binary.BigEndian.Uint32(b[n%d:])"));
  });

  /// <summary>64 bits where a partial result may leave 32: 2147483647 + 1.</summary>
  [Test]
  public void APartialResultOutside32Bits_Takes64() => Assert.Multiple(() => {
    Assert.That(Value(At(Mod(Add(Float(_n), F64(1)), Float(_d)))), Is.EqualTo("return a[(int64(n)+1)%int64(d)]"));
    Assert.That(Value(At(Mod(Bin(IrBinaryOp.Subtract, Float(_n), Float(I(1))), Float(_d)))), Is.EqualTo("return a[(int64(n)-1)%int64(d)]"));
    Assert.That(Value(At(Mod(Times(Float(_n), F64(3)), Float(_d)))), Is.EqualTo("return a[int64(n)*3%int64(d)]"));
    Assert.That(Value(At(Mod(Float(_u), Float(_d)))), Is.EqualTo("return a[int64(u)%int64(d)]"));
    Assert.That(Value(At(Mod(Float(new IrArrayLoad(R(_b), R(_n))), Float(_d)))), Is.EqualTo("return a[int32(b[n])%d]"));
    Assert.That(Value(At(Mod(Add(Mod(Float(_n), F64(8)), F64(8)), Float(_d)))), Is.EqualTo("return a[(n%8+8)%d]"), "a remainder by a number is small");
    Assert.That(Value(At(Mod(F64(1), Float(_d)))), Is.EqualTo("return a[1%d]"));
  });

  /// <summary>A length is never negative, whatever has it, so that a sum of two takes 64 bits and a difference 32.</summary>
  [Test]
  public void ALength_IsAWholeNumber() => Assert.Multiple(() => {
    var view = L("v", IrType.Span(IrType.U8));
    var text = L("t", IrType.String);
    foreach (var length in new[] { Length(_a), new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(_s)]), new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [R(view)]), new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [R(text)]) }) {
      string Of(IrExpr dividend) => Optimized(new IrModule("M", [Function("f", IrType.I32, [_a, _s, view, text, _d], new IrReturn(At(Mod(dividend, Float(_d)))))]));
      Assert.That(Of(Bin(IrBinaryOp.Subtract, Float(length), F64(1))), Does.Contain("%d]").And.Not.Contain("int64("), "from -1 to 2147483646");
      Assert.That(Of(Add(Float(length), F64(1))), Does.Contain("%int64(d)]"));
    }
  });

  [Test]
  public void AConstantOfTheModule_IsADivisor() => Assert.Multiple(() => {
    string Of(long value, Func<IrExpr, IrExpr> index) {
      var size = new IrModuleConst("SIZE", IrType.I32, [value]);
      return Optimized(new IrModule("M", [Function("f", IrType.I32, [_a, _n], new IrReturn(At(index(Float(new IrConstRef(size))))))]) { Constants = [size] });
    }

    Assert.That(Of(16, size => Mod(Float(_n), size)), Does.Contain("a[n%sIZE]"));
    Assert.That(Of(16, size => Mod(Add(Float(_n), size), size)), Does.Contain("a[(int64(n)+16)%16]"));
    Assert.That(Of(0, size => Mod(Float(_n), size)), Does.Contain("math.Mod("), "Go refuses to divide by it");
    Assert.That(Of(16, size => Mod(F64(5), size)), Does.Contain("a["));
  });

  /// <summary>A remainder has the sign of its dividend, and none of 0.</summary>
  [Test]
  public void ARemainderOfARemainder_HasTheSignOfItsDividend() => Assert.Multiple(() => {
    IrExpr Of(IrExpr dividend) => Mod(Mod(dividend, F64(8)), F64(3));
    Assert.That(IsNarrowed(Of(Float(Bin(IrBinaryOp.And, R(_n), I(255))))), Is.True);
    Assert.That(IsNarrowed(Checked(Of(Bin(IrBinaryOp.Subtract, F64(0), Float(Bin(IrBinaryOp.And, R(_n), I(255))))))), Is.True);
  });

  /// <summary>From 2^53 on a double skips numbers: 2^31 * 4194303 is below it, one more factor is not.</summary>
  [TestCase(4194303, true)]
  [TestCase(4194304, false)]
  public void AProductADoubleMayRound_StaysOne(int factor, bool isInteger)
    => Assert.That(Value(At(Mod(Times(Float(_n), F64(factor)), Float(_d)))), isInteger ? Does.Not.Contain("math.Mod") : Does.Contain("math.Mod"));

  [Test]
  public void AnElementWritten_IsAtTheRemainder_BehindAValueWithoutEffects() => Assert.Multiple(() => {
    var index = Mod(Float(_n), Float(_d));
    Assert.That(Done(new IrStore(R(_a), Checked(index), I(7))), Is.EqualTo("a[n%d] = 7"));
    Assert.That(Done(new IrStore(R(_a), Checked(index), Bin(IrBinaryOp.Xor, At(index), R(_n)))), Is.EqualTo("a[n%d] ^= n"));
    Assert.That(Done(new IrStore(R(_a), Checked(index), Next)), Does.Contain("math.Mod("), "the value writes");
  });

  /// <summary>Go leaves open whether an operator panics before or behind a call.</summary>
  [Test]
  public void ACallBehindTheIndex_WaitsForIt()
    => Assert.That(Value(Add(At(Mod(Float(_n), Float(_d))), Next)), Is.EqualTo("t := a[n%d]\nreturn t + next(n)"));

  private static IEnumerable<TestCaseData> Others => [
    new(Mod(R(_x), Float(_d))),
    new(Mod(Float(_n), R(_x))),
    new(Mod(Add(Float(_n), F64(0.5)), Float(_d))),
    new(Mod(Bin(IrBinaryOp.Divide, Float(_n), F64(2)), Float(_d))),
    new(Mod(Mod(Float(_n), Float(_d)), Float(_d))),
    new(Mod(Float(_n), F64(0))),
    new(Mod(Float(_n), F64(-1))),
    new(Mod(Mod(Float(_n), F64(-8)), Float(_d))),
    new(Mod(Float(_n), F64(double.NaN))),
    new(Mod(Float(new IrConvert(IrType.I64, R(_n))), Float(_d)))
  ];

  [TestCaseSource(nameof(Others))]
  public void AnyOtherRemainder_StaysOneOfDoubles(IrExpr remainder) => Assert.That(Value(At(remainder)), Does.Contain("math.Mod("));

  /// <summary>Go computes constants itself, and refuses an index that is a negative one.</summary>
  [Test]
  public void ConstantsAlone_AreTheirRemainder() => Assert.That(Value(At(Mod(F64(-7), F64(4)))), Does.Contain("int32 = -3").And.Not.Contain("%"));

  /// <summary>Only an index is the check: a conversion that is part of one, or no index, panics with its own text.</summary>
  [Test]
  public void AConversionThatIsNoIndex_StaysOne() => Assert.Multiple(() => {
    var converted = Checked(Mod(Float(_n), Float(_d)));
    Assert.That(Value(converted), Does.Contain("plyFloatToInt32Checked(math.Mod("));
    Assert.That(Value(new IrArrayLoad(R(_a), Bin(IrBinaryOp.And, converted, I(7)))), Does.Contain("plyFloatToInt32Checked(math.Mod("));
    Assert.That(Value(Word(Mod(Float(_n), Float(_d)))), Does.Contain("math.Mod("), "a NaN is the word 0");
  });

  [Test]
  public void TheOptions_SwitchItOff() => Assert.Multiple(() => {
    var index = At(Mod(Float(_n), Float(_d)));
    var word = Word(Mod(Float(_n), F64(16)));
    static TargetPassOptions Without(string pass) => TargetPassOptions.Default with { Disabled = new HashSet<string> { pass } };
    Assert.That(Value(index, TargetPassOptions.None), Does.Contain("math.Mod("));
    Assert.That(Value(index, Without("O0030")), Does.Contain("math.Mod("));
    Assert.That(Value(index, Without("O0008")), Is.EqualTo("return a[n%d]"));
    Assert.That(Value(word), Is.EqualTo("return n % 16"));
    Assert.That(Value(word, Without("O0030")), Does.Contain("math.Mod("));
    Assert.That(Value(word, Without("O0008")), Does.Contain("math.Mod("));
  });

  // ---- A divisor above 0 ---------------------------------------------------------------------

  private static readonly int[] _numbers = [int.MinValue, -17, -16, -1, 0, 1, 15, 16, 17, int.MaxValue];

  private static string Ran(IrModule module, int n, int d) {
    var ran = IrInterpreter.Run(module, "g", [IrValue.Of(IrType.I32, n), IrValue.Of(IrType.I32, d)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>Whether no remainder of doubles is left of <c>g(n, d)</c>, which gives what it did.</summary>
  private static bool IsNarrowed(IrType result, params IrStmt[] body) {
    var module = new IrModule("M", [Function("g", result, [_n, _d], body)]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var narrowed = GoKnownBounds.Run(module, true);
    Assert.That(IrVerifier.Verify(narrowed), Is.Empty);
    foreach (var n in _numbers)
      foreach (var d in _numbers)
        Assert.That(Ran(narrowed, n, d), Is.EqualTo(Ran(module, n, d)), $"g({n}, {d})");

    Assert.That(GoKnownBounds.Run(module), Is.SameAs(module), "without O0030");
    var isLeft = narrowed.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Any(node => node is IrBinary { Op: IrBinaryOp.Remainder, Type.Kind: IrTypeKind.F64 });
    Assert.That(isLeft, Is.EqualTo(ReferenceEquals(narrowed, module)));
    return !isLeft;
  }

  private static bool IsNarrowed(IrExpr value) => IsNarrowed(value.Type, new IrReturn(value));

  private static IrIf Unless(IrBinaryOp op, long number) => new(Bin(op, R(_d), I(number)), Block(new IrReturn(I(-5))), null);

  [Test]
  public void ADivisorATestLetsThrough_IsAbove0() => Assert.Multiple(() => {
    var asked = new IrReturn(Checked(Mod(Float(_n), Float(_d))));
    Assert.That(IsNarrowed(IrType.I32, Unless(IrBinaryOp.LessOrEqual, 0), asked), Is.True, "above 0");
    Assert.That(IsNarrowed(IrType.I32, Unless(IrBinaryOp.GreaterOrEqual, 0), asked), Is.False, "below 0: the IR traps for the least integer by -1");
    Assert.That(IsNarrowed(IrType.I32, Unless(IrBinaryOp.Less, 0), asked), Is.False, "0 is let through");
    Assert.That(IsNarrowed(IrType.I32, asked), Is.False, "nothing is known");
  });

  /// <summary>A counter from 0 that is below a number: the number is above 0.</summary>
  [Test]
  public void ADivisorAboveACounter_IsAbove0() {
    var (i, sum) = (L("i", IrType.I32), L("sum", IrType.I32));
    var loop = new IrFor(Bin(IrBinaryOp.Less, R(i), R(_d)), Block(new IrAssign(sum, Add(R(sum), Word(Mod(Float(Add(R(i), R(_n))), Float(_d))))), new IrIf(Bin(IrBinaryOp.Greater, R(i), I(5)), Block(new IrReturn(R(sum))), null)), Block(new IrAssign(i, Add(R(i), I(1)))));
    Assert.That(IsNarrowed(IrType.I32, new IrDeclare(sum, I(0)), new IrDeclare(i, I(0)), loop, new IrReturn(R(sum))), Is.True);
  }

  [Test]
  public void WhatHidesTheSignOfAZero_IsComputedByIntegers() => Assert.Multiple(() => {
    var remainder = Mod(Float(_n), F64(16));
    Assert.That(IsNarrowed(Checked(remainder)), Is.True);
    Assert.That(IsNarrowed(Checked(remainder, IrType.U8)), Is.True, "a negative one traps");
    Assert.That(IsNarrowed(Checked(remainder, IrType.I64)), Is.True);
    Assert.That(IsNarrowed(new IrConvert(IrType.U8, remainder, IrConversion.Saturate)), Is.False, "no integer saturates");
    Assert.That(IsNarrowed(Word(remainder)), Is.True);
    Assert.That(IsNarrowed(Word(remainder, false)), Is.True);
    Assert.That(IsNarrowed(Word(Mod(Add(Float(_n), Float(_d)), F64(16)))), Is.True, "64 bits");
    foreach (var op in new[] { IrBinaryOp.Equal, IrBinaryOp.NotEqual, IrBinaryOp.Less, IrBinaryOp.LessOrEqual, IrBinaryOp.Greater, IrBinaryOp.GreaterOrEqual })
      foreach (var number in new[] { -1, -0.0, 0, 15, int.MinValue, int.MaxValue })
        Assert.That(IsNarrowed(Bin(op, remainder, F64(number))), Is.True, $"{op} {number}");
  });

  [Test]
  public void WhatShowsTheSignOfAZero_StaysADouble() => Assert.Multiple(() => {
    Assert.That(IsNarrowed(Mod(Float(_n), F64(16))), Is.False, "-16 % 16 is -0");
    Assert.That(IsNarrowed(Mod(Float(Bin(IrBinaryOp.And, R(_n), I(255))), F64(16))), Is.True, "never negative");
    Assert.That(IsNarrowed(Bin(IrBinaryOp.Less, Mod(Float(_n), F64(16)), F64(0.5))), Is.False);
    Assert.That(IsNarrowed(Bin(IrBinaryOp.Less, Mod(Float(_n), F64(16)), F64(2147483648.0))), Is.False);
    Assert.That(IsNarrowed(Bin(IrBinaryOp.Less, Mod(Float(_n), F64(16)), F64(-2147483649.0))), Is.False);
    Assert.That(IsNarrowed(Bin(IrBinaryOp.Less, Mod(Float(_n), F64(16)), F64(double.NaN))), Is.False);
  });

}
