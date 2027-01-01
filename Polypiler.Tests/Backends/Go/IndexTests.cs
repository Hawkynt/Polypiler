using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// An index the IR checks to be an <c>i32</c> is Go's index as it is computed (#3461): Go indexes with any integer
/// type and panics outside the slice. The check stays where the panic would come behind an effect, and where the
/// module tells the traps apart. The packages are built and run in <c>tests/features/lang/go/be-go-float-counters.feature</c>.
/// </summary>
[TestFixture]
public sealed class IndexTests {

  private const string _CHECK = "plyConvInt64ToInt32(";

  private static readonly IrType Ints = IrType.Array(IrType.I32);

  private static readonly IrType Bytes = IrType.Array(IrType.U8);

  private static readonly IrStructType Pair = new("Pair", [new IrField("Left", IrType.I32, false)]);

  private static readonly IrLocal A = L("a", Ints);

  private static readonly IrLocal B = L("b", Bytes);

  private static readonly IrLocal E = L("e", IrType.Array(IrType.Struct(Pair)));

  private static readonly IrLocal S = L("s", IrType.List(IrType.I32));

  private static readonly IrLocal V = L("v", IrType.Span(IrType.I32));

  private static readonly IrLocal N = L("n", IrType.I32);

  private static readonly IrLocal W = L("w", IrType.I64);

  private static readonly IrLocal X = L("x", IrType.F64);

  private static readonly IrGlobal G = new("held", IrType.I32, I(5));

  private static readonly IrFunction[] Callees = [
    Own("same", new IrReturn(Bin(IrBinaryOp.Xor, R(N), I(3)))),
    Own("next", new IrGlobalAssign(G, R(N)), new IrReturn(R(N))),
    Own("spin", new IrWhile(Bin(IrBinaryOp.NotEqual, R(N), I(0)), Block()), new IrReturn(R(N)))
  ];

  /// <summary><c>n * 4 + 1</c> on 64 bits.</summary>
  private static IrExpr Sum => Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, new IrConvert(IrType.I64, R(N)), C(IrType.I64, 4)), C(IrType.I64, 1));

  private static IrFunction Own(string name, params IrStmt[] body) => Function(name, IrType.I32, [N], body) with { IsPublic = false };

  private static IrConvert Checked(IrExpr number, IrType? type = null) => new(type ?? IrType.I32, number, IrConversion.Trap);

  private static IrExpr Call(string name) => new IrCall(name, IrType.I32, [R(N)]);

  private static IrArrayLoad At(IrLocal array, IrExpr index) => new(R(array), index);

  private static IrCollection Get(IrExpr index) => new(IrCollectionOp.ListGet, IrType.I32, [R(S), index]);

  private static IrIntrinsic Load(IrExpr index) => new(IrIntrinsicOp.LoadBig, IrType.U32, [R(B), index]);

  private static string BodyOf(IrType result, params IrStmt[] body) {
    var text = Emit(new IrModule("M", [Function("f", result, [A, B, E, S, V, N, W, X], body), .. Callees]) { Globals = [G], Types = [Pair] });
    var start = text.IndexOf('\n', text.IndexOf("func F(", StringComparison.Ordinal)) + 1;
    return text[start..text.IndexOf("\n}\n", start, StringComparison.Ordinal)].Replace("\n\t", "\n", StringComparison.Ordinal)[1..];
  }

  private static string Value(IrExpr value) => BodyOf(value.Type, new IrReturn(value));

  private static string Done(IrStmt statement) => BodyOf(IrType.Void, statement);

  private static string Set(IrExpr value) => Done(new IrStore(R(A), Checked(Sum), value));

  [Test]
  public void AReadAtACheckedIndex_IsGosOwn() => Assert.Multiple(() => {
    Assert.That(Value(At(A, Checked(Sum))), Is.EqualTo("return a[int64(n)*4+1]"));
    Assert.That(Value(At(V, Checked(Sum))), Is.EqualTo("return v[int64(n)*4+1]"));
    Assert.That(Value(Get(Checked(Sum))), Is.EqualTo("return (*s)[int64(n)*4+1]"));
    Assert.That(Value(Load(Checked(Sum))), Is.EqualTo("return binary.BigEndian.Uint32(b[int64(n)*4+1:])"));
  });

  [Test]
  public void AWriteAtACheckedIndex_IsGosOwn() => Assert.Multiple(() => {
    Assert.That(Set(I(7)), Is.EqualTo("a[int64(n)*4+1] = 7"));
    Assert.That(Done(new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [R(S), Checked(Sum), R(N)]))), Is.EqualTo("(*s)[int64(n)*4+1] = n"));
    Assert.That(Done(new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StoreLittle, IrType.Void, [R(B), Checked(Sum), C(IrType.U32, 7)]))), Is.EqualTo("binary.LittleEndian.PutUint32(b[int64(n)*4+1:], 7)"));
  });

  [Test]
  public void AnOperatorOnTheElement_NamesItOnce() => Assert.Multiple(() => {
    Assert.That(Set(Bin(IrBinaryOp.Xor, At(A, Checked(Sum)), R(N))), Is.EqualTo("a[int64(n)*4+1] ^= n"));
    Assert.That(Set(Bin(IrBinaryOp.Add, At(A, Checked(Sum)), I(1))), Is.EqualTo("a[int64(n)*4+1]++"));
    Assert.That(Set(Bin(IrBinaryOp.Xor, At(A, Checked(R(W))), R(N))), Is.EqualTo("a[int64(n)*4+1] = a[w] ^ n"), "another element");
  });

  [Test]
  public void AStep_IsAtGosIndex() {
    var step = new IrStep(At(A, Checked(Sum)), true, true, false);
    Assert.Multiple(() => {
      Assert.That(Done(new IrExprStmt(step)), Is.EqualTo("a[int64(n)*4+1]++"));
      Assert.That(Value(step), Is.EqualTo("t := int64(n)*4 + 1\nt2 := a[t]\na[t]++\nreturn t2"));
    });
  }

  private static IEnumerable<TestCaseData> OtherIntegers => [
    new(new IrConvert(IrType.U32, R(N)), "return a[uint32(n)]"),
    new(new IrConvert(IrType.U64, R(W)), "return a[uint64(w)]"),
    new(R(W), "return a[w]")
  ];

  [TestCaseSource(nameof(OtherIntegers))]
  public void AnIndexOfAnyWiderType_IsWrittenAsItIs(IrExpr number, string expected) => Assert.That(Value(At(A, Checked(number))), Is.EqualTo(expected));

  [Test]
  public void AnotherConversion_StaysOne() => Assert.Multiple(() => {
    Assert.That(Value(At(A, new IrConvert(IrType.I32, R(W)))), Is.EqualTo("return a[int32(w)]"), "it wraps into the array");
    Assert.That(Value(At(A, Checked(R(X)))), Is.EqualTo("return a[plyFloatToInt32Checked(x)]"), "a float is no index");
    Assert.That(Value(At(A, Checked(new IrConvert(IrType.BigInt, R(N))))), Does.Contain("plyBigToInt32("), "nor is a big integer");
    Assert.That(Value(At(A, Checked(Sum, IrType.I32) is var held ? Bin(IrBinaryOp.And, held, I(7)) : I(0))), Is.EqualTo($"return a[{_CHECK}int64(n)*4+1)&7]"), "part of an index");
  });

  /// <summary>An integer as the double it is made: whole, and what an integer type of 32 bits holds unchanged (#3507).</summary>
  private static IrConvert Float(IrExpr number) => new(IrType.F64, number);

  [Test]
  public void AnIntegerMadeAFloat_IsTheIndexItWas() => Assert.Multiple(() => {
    Assert.That(Value(At(A, Checked(Float(R(W))))), Is.EqualTo("return a[w]"));
    Assert.That(Value(At(V, Checked(Float(R(W))))), Is.EqualTo("return v[w]"));
    Assert.That(Value(Get(Checked(Float(R(W))))), Is.EqualTo("return (*s)[w]"));
    Assert.That(Value(At(A, Checked(Float(R(N))))), Is.EqualTo("return a[n]"));
    Assert.That(Value(At(A, Checked(Float(new IrConvert(IrType.U32, R(N)))))), Is.EqualTo("return a[uint32(n)]"));
    Assert.That(Value(At(A, Checked(Float(new IrConvert(IrType.U64, R(W)))))), Is.EqualTo("return a[uint64(w)]"));
    Assert.That(Value(At(A, Checked(Float(At(B, R(N)))))), Is.EqualTo("return a[b[n]]").Or.EqualTo("return a[int32(b[n])]"), "a byte needs no check");
    Assert.That(Done(new IrStore(R(A), Checked(Float(R(W))), Bin(IrBinaryOp.Xor, At(A, Checked(Float(R(W)))), R(N)))), Is.EqualTo("a[w] ^= n"));
  });

  private static IEnumerable<TestCaseData> NarrowTypes => [
    new(IrType.I32, "Int32"), new(IrType.U32, "Uint32"), new(IrType.I16, "Int16"), new(IrType.U16, "Uint16"), new(IrType.I8, "Int8"), new(IrType.U8, "Uint8")
  ];

  [TestCaseSource(nameof(NarrowTypes))]
  public void AnIntegerMadeAFloat_IsCheckedAsTheIntegerItIs(IrType type, string name)
    => Assert.That(Value(Checked(Float(R(W)), type)), Is.EqualTo($"return plyConvInt64To{name}(w)"));

  /// <summary>A double rounds beyond 2^53, a float beyond 2^24; what saturates or wraps has other values outside.</summary>
  [Test]
  public void AFloatThatMayHaveRounded_StaysOne() => Assert.Multiple(() => {
    Assert.That(Value(Checked(Float(new IrConvert(IrType.U64, R(W))), IrType.I64)), Is.EqualTo("return plyFloatToInt64Checked(float64(uint64(w)))"));
    Assert.That(Value(Checked(Float(R(W)), IrType.U64)), Is.EqualTo("return plyFloatToUint64Checked(float64(w))"));
    Assert.That(Value(Checked(new IrConvert(IrType.F32, R(W)))), Does.Contain("plyFloatToInt32Checked("));
    Assert.That(Value(Checked(Float(new IrConvert(IrType.F32, R(W))))), Does.Contain("plyFloatToInt32Checked("));
    Assert.That(Value(Checked(Float(new IrConvert(IrType.BigInt, R(W))))), Does.Contain("plyFloatToInt32Checked("));
    Assert.That(Value(new IrConvert(IrType.I32, Float(R(W)), IrConversion.Saturate)), Is.EqualTo("return plyFloatToInt32Sat(float64(w))"));
  });

  [Test]
  public void AValueWithAnEffect_WaitsForTheCheck() => Assert.Multiple(() => {
    Assert.That(Set(Call("next")), Is.EqualTo($"a[{_CHECK}int64(n)*4+1)] = next(n)").Or.EqualTo($"t := {_CHECK}int64(n)*4 + 1)\na[t] = next(n)"), "it writes");
    Assert.That(Set(Call("spin")), Does.Contain(_CHECK), "it may never end");
    Assert.That(Set(Bin(IrBinaryOp.Divide, I(7), R(N))), Does.Contain(_CHECK), "it may panic for something else");
    Assert.That(Done(new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [R(S), Checked(Sum), Call("next")]))), Does.Contain(_CHECK));
    Assert.That(Done(new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StoreBig, IrType.Void, [R(B), Checked(Sum), Call("next")]))), Does.Contain(_CHECK));
  });

  [Test]
  public void AValueThatOnlyReads_DoesNot() => Assert.Multiple(() => {
    Assert.That(Set(Call("same")), Is.EqualTo("a[int64(n)*4+1] = same(n)"));
    Assert.That(Set(At(A, R(N))), Is.EqualTo("a[int64(n)*4+1] = a[n]"), "an index outside is one trap, whichever it was");
    Assert.That(Set(At(A, Checked(R(W)))), Is.EqualTo("a[int64(n)*4+1] = a[w]"));
  });

  [Test]
  public void AFieldOfAnElement_KeepsTheCheckWhereItIsWritten() => Assert.Multiple(() => {
    Assert.That(Value(new IrFieldLoad(At(E, Checked(Sum)), Pair.Fields[0])), Is.EqualTo("return e[int64(n)*4+1].Left"));
    Assert.That(Done(new IrFieldStore(At(E, Checked(Sum)), Pair.Fields[0], Call("next"))), Does.Contain(_CHECK));
  });

  /// <summary>The reference is bound in front of what the arguments behind it do, and with it Go's test of the index (#4195).</summary>
  [Test]
  public void AReferenceToAnElement_IsBoundInFrontOfTheOtherArguments() {
    var place = new IrLocal("x", IrType.I32) { Mode = IrLocalMode.Ref };
    var read = Function("read", IrType.I32, [place, N], new IrReturn(new IrRefLoad(place)));
    var called = new IrCall("read", IrType.I32, [new IrRef(At(A, Checked(Sum))), Call("next")]);
    var text = Emit(new IrModule("M", [Function("f", IrType.I32, [A, N], new IrReturn(called)), read, .. Callees]) { Globals = [G] });
    Assert.That(text, Does.Contain(" := &a[int64(n)*4+1]\n\treturn Read("));
  }

  /// <summary>An index clamped into 32 bits is outside every array where the number is outside them.</summary>
  [Test]
  public void AClampedIndex_IsWrittenAsItIs() {
    IrExpr Cut(IrIntrinsic bounded) => new IrConvert(IrType.I32, bounded);
    var unsigned = new IrConvert(IrType.U32, R(N));
    Assert.Multiple(() => {
      Assert.That(Value(At(A, Cut(new IrIntrinsic(IrIntrinsicOp.Clamp, IrType.I64, [R(W), C(IrType.I64, -1), C(IrType.I64, int.MaxValue)])))), Is.EqualTo("return a[w]"));
      Assert.That(Value(At(A, Cut(new IrIntrinsic(IrIntrinsicOp.Min, IrType.U32, [unsigned, C(IrType.U32, int.MaxValue)])))), Is.EqualTo("return a[uint32(n)]"));
      Assert.That(Value(At(A, Cut(new IrIntrinsic(IrIntrinsicOp.Min, IrType.I64, [R(W), C(IrType.I64, int.MaxValue)])))), Does.Contain("min("), "what is far below zero may wrap into the array");
    });
  }

  [Test]
  public void AConversionThatIsNoIndex_StaysChecked() {
    var shared = Checked(Sum);
    Assert.Multiple(() => {
      Assert.That(Value(shared), Is.EqualTo($"return {_CHECK}int64(n)*4 + 1)"));
      Assert.That(Done(new IrExprStmt(new IrCollection(IrCollectionOp.ListInsert, IrType.Void, [R(S), shared, I(1)]))), Does.Contain(_CHECK));
      // One node in two places is two (#3941): the index is Go's to check, the number is not.
      Assert.That(Value(Bin(IrBinaryOp.Add, At(A, shared), shared)), Is.EqualTo($"t := a[int64(n)*4+1]\nreturn t + {_CHECK}int64(n)*4+1)"));
    });
  }

  [Test]
  public void AReadInFrontOfAReadAtSuchAnIndex_StandsWhereItIs() => Assert.Multiple(() => {
    Assert.That(Value(Bin(IrBinaryOp.Add, At(A, I(1)), At(A, Checked(Sum)))), Is.EqualTo("return a[1] + a[int64(n)*4+1]"));
    Assert.That(Value(Bin(IrBinaryOp.Add, At(A, Checked(Sum)), Call("next"))), Is.EqualTo("t := a[int64(n)*4+1]\nreturn t + next(n)"), "but not in front of a write");
  });

  [Test]
  public void AModuleThatTellsTheTrapsApart_KeepsTheCheck() {
    IrModule Of(IrClassType caught, IrExpr? number = null) => new("M", [Function("f", IrType.I32, [A, N], new IrTry(Block(new IrReturn(At(A, Checked(number ?? Sum)))), [new IrCatch(caught, null, null, Block(new IrReturn(I(-1))))], null))]);
    Assert.Multiple(() => {
      Assert.That(Emit(Of(IrExceptionClass.OverflowException)), Does.Contain($"a[{_CHECK}int64(n)*4+1)]"));
      Assert.That(Emit(Of(IrExceptionClass.Exception)), Does.Contain("a[int64(n)*4+1]"));
      Assert.That(Emit(Of(IrExceptionClass.OverflowException, Float(Sum))), Does.Contain($"a[{_CHECK}int64(n)*4+1)]"), "of an integer all the same");
    });
  }

  /// <summary>Go refuses a negative constant as an index, and one no <c>int</c> of 32 bits holds.</summary>
  [TestCase(0L, "return a[0]"), TestCase(2147483647L, "return a[2147483647]")]
  [TestCase(-1L, "[-1]"), TestCase(2147483648L, "a[2147483648]"), TestCase(-2147483649L, "a[-2147483649]")]
  public void AConstantIndex_IsWrittenOnlyInRange(long number, string text)
    => Assert.That(Value(At(A, Checked(C(IrType.I64, number)))), number is >= 0 and <= int.MaxValue ? Is.EqualTo(text) : Does.Not.Contain(text));

  [Test]
  public void ANegativeConstant_IsAVariable() => Assert.Multiple(() => {
    Assert.That(Value(At(A, I(-1))), Is.EqualTo("var t int32 = -1\nreturn a[t]"));
    Assert.That(Done(new IrStore(R(A), I(-1), I(0))), Is.EqualTo("var t int32 = -1\na[t] = 0"));
    Assert.That(Value(new IrStep(At(A, I(-1)), true, false, false)), Does.Contain("var t int32 = -1\n").And.Not.Contain("[-1]"));
  });

  [Test]
  public void ALengthInAnIndex_IsGosInt() {
    IrExpr Long(IrExpr value) => new IrConvert(IrType.I64, value);
    var (length, count) = (new IrArrayLength(R(A)), new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(S)]));
    Assert.Multiple(() => {
      Assert.That(Value(At(A, Bin(IrBinaryOp.Subtract, length, I(1)))), Is.EqualTo("return a[len(a)-1]"));
      Assert.That(Value(At(A, Checked(Bin(IrBinaryOp.Subtract, Long(length), C(IrType.I64, 1))))), Is.EqualTo("return a[len(a)-1]"));
      Assert.That(Value(Get(Checked(Bin(IrBinaryOp.Subtract, Long(count), C(IrType.I64, 2))))), Is.EqualTo("return (*s)[len(*s)-2]"));
      Assert.That(Value(At(A, Bin(IrBinaryOp.Add, length, I(-1)))), Is.EqualTo("return a[len(a)+-1]").Or.EqualTo("return a[len(a)-1]"));
      Assert.That(Value(At(A, length)), Is.EqualTo("return a[len(a)]"));
      Assert.That(Set(I(0)) + Done(new IrStore(R(A), Bin(IrBinaryOp.Subtract, length, I(1)), I(0))), Does.EndWith("a[len(a)-1] = 0"));
      Assert.That(Value(At(A, Bin(IrBinaryOp.Subtract, length, R(N)))), Is.EqualTo("return a[int32(len(a))-n]"), "a variable has its own type");
      Assert.That(Value(At(A, Bin(IrBinaryOp.And, length, I(1)))), Is.EqualTo("return a[int32(len(a))&1]"));
      Assert.That(Value(At(A, Bin(IrBinaryOp.Subtract, I(9), length))), Is.EqualTo("return a[9-int32(len(a))]"));
      Assert.That(Value(At(A, Checked(Bin(IrBinaryOp.Subtract, Long(length), C(IrType.I64, 2147483648))))), Is.EqualTo("return a[int64(len(a))-2147483648]"), "no int of 32 bits holds it");
    });
  }

}
