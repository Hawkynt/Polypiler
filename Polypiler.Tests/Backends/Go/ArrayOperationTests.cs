using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Words in arrays of bytes (#3081) and copies and fills of arrays (#3082) in Go: <c>encoding/binary</c>,
/// <c>copy</c> of two ranges held inside their arrays and <c>clear</c>. <c>be-go-endian.feature</c> and
/// <c>be-go-array-operations.feature</c> build and run them.
/// </summary>
[TestFixture]
public sealed class ArrayOperationTests {

  private static readonly IrType _ints = IrType.Array(IrType.I32);
  private static readonly IrLocal _d = L("d", IrType.Array(IrType.U8)), _i = L("i", IrType.I32), _j = L("j", IrType.I32), _n = L("n", IrType.I32), _u = L("u", IrType.U32), _s = L("s", _ints), _t = L("t", _ints);

  private static string Load(IrIntrinsicOp op, IrType type, IrExpr index) => Body(type, [_d, _i], new IrIntrinsic(op, type, [R(_d), index]));

  private static string Done(IrLocal[] parameters, IrIntrinsicOp op, string? profile, params IrExpr[] arguments)
    => Emit(new IrModule("M", [Function("f", IrType.Void, parameters, new IrExprStmt(new IrIntrinsic(op, IrType.Void, arguments)))]), profile).Split("func F(")[1];

  private static string Copy(IrExpr start, IrExpr at, IrExpr length) => Done([_s, _i, _t, _j, _n, _u], IrIntrinsicOp.ArrayCopy, null, R(_s), start, R(_t), at, length);

  [Test]
  public void ALoad_IsOneCallOfEncodingBinary() => Assert.Multiple(() => {
    Assert.That(Load(IrIntrinsicOp.LoadLittle, IrType.U32, R(_i)), Does.Contain("return binary.LittleEndian.Uint32(d[i:])"));
    Assert.That(Load(IrIntrinsicOp.LoadBig, IrType.U16, I(0)), Does.Contain("return binary.BigEndian.Uint16(d)"));
    Assert.That(Load(IrIntrinsicOp.LoadBig, IrType.I64, new IrBinary(IrBinaryOp.Add, R(_i), I(8))), Does.Contain("return int64(binary.BigEndian.Uint64(d[i+8:]))"));
    Assert.That(Load(IrIntrinsicOp.LoadLittle, IrType.F64, I(8)), Does.Contain("return math.Float64frombits(binary.LittleEndian.Uint64(d[8:]))"));
    Assert.That(Load(IrIntrinsicOp.LoadLittle, IrType.F32, I(-1)), Does.Contain("var t int32 = -1\n\treturn math.Float32frombits(binary.LittleEndian.Uint32(d[t:]))"), "Go refuses the index -1");
  });

  [TestCase("go1.18")]
  [TestCase("go1.27")]
  public void AStore_IsOneCallOfEncodingBinary(string profile) => Assert.Multiple(() => {
    string Store(IrIntrinsicOp op, IrExpr index, IrExpr value) => Done([_d, _i, _n, _u], op, profile, R(_d), index, value);
    Assert.That(Store(IrIntrinsicOp.StoreLittle, R(_i), R(_u)), Does.Contain("\tbinary.LittleEndian.PutUint32(d[i:], u)\n"));
    Assert.That(Store(IrIntrinsicOp.StoreBig, I(0), R(_n)), Does.Contain("\tbinary.BigEndian.PutUint32(d, uint32(n))\n"));
    Assert.That(Store(IrIntrinsicOp.StoreBig, I(4), I(-1)), Does.Contain("\tbinary.BigEndian.PutUint32(d[4:], 0xFFFFFFFF)\n").Or.Contain("\tbinary.BigEndian.PutUint32(d[4:], 4294967295)\n"));
    Assert.That(Store(IrIntrinsicOp.StoreLittle, I(0), C(IrType.F64, System.BitConverter.DoubleToInt64Bits(1.5))), Does.Contain("\tbinary.LittleEndian.PutUint64(d, math.Float64bits("));
  });

  [Test]
  public void TheLibraryIsNoLongerAskedForAWord() {
    var module = new IrModule("M", [Function("f", IrType.U32, [_d, _i], new IrReturn(new IrIntrinsic(IrIntrinsicOp.LoadLittle, IrType.U32, [R(_d), R(_i)])))]);
    Assert.That(string.Join("\n", System.Linq.Enumerable.Select(Legalized(module), file => file.Content)), Does.Contain("binary.LittleEndian.Uint32(d[i:])").And.Not.Contain("load32"));
  }

  [Test]
  public void AnElementReadBeforeAStore_IsReadFirst() {
    var store = new IrFunction("put", false, IrType.I32, [_d], [], new IrBlock([
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StoreLittle, IrType.Void, [R(_d), I(0), R(_u)])), new IrReturn(I(1))])) { Parameters = [_d, _u] };
    var sum = new IrBinary(IrBinaryOp.Add, new IrIntrinsic(IrIntrinsicOp.LoadLittle, IrType.I32, [R(_d), I(0)]), new IrCall("put", IrType.I32, [R(_d), R(_u)]));
    Assert.That(Emit(new IrModule("M", [store, Function("f", IrType.I32, [_d, _u], new IrReturn(sum))])), Does.Contain("t := int32(binary.LittleEndian.Uint32(d))\n\treturn t + put(d, u)"));
  }

  [Test]
  public void ACopy_IsCopyOfTwoRangesInsideTheirArrays() => Assert.Multiple(() => {
    Assert.That(Copy(R(_i), R(_j), R(_n)), Does.Contain("\tcopy(t[j:j+n:len(t)], s[i:i+n:len(s)])\n"));
    Assert.That(Copy(I(0), I(0), R(_n)), Does.Contain("\tcopy(t[:n:len(t)], s[:n:len(s)])\n"));
    Assert.That(Copy(I(1), I(2), I(3)), Does.Contain("\tcopy(t[2:5:len(t)], s[1:4:len(s)])\n"));
    Assert.That(Copy(I(2), I(0), R(_n)), Does.Contain("\tcopy(t[:n:len(t)], s[2:2+n:len(s)])\n"));
    Assert.That(Copy(I(1), I(1), I(-1)), Does.Contain("\tcopy(t[1:1+").And.Not.Contain("1+-1"), "a negative constant in a variable");
    Assert.That(Copy(R(_u), R(_j), R(_n)), Does.Match(@"\w+ := int\(n\)\n\t\w+ := int\(u\)\n\t\w+ := int\(j\)\n\tcopy\("), "bounds of two types");
  });

  [Test]
  public void AComputedBound_IsEvaluatedOnce()
    => Assert.That(Copy(new IrBinary(IrBinaryOp.Add, R(_i), I(1)), I(0), new IrBinary(IrBinaryOp.Subtract, R(_n), R(_i))), Does.Match(@"(\w+) := n - i\n\t(\w+) := i \+ 1\n\tcopy\(t\[:\1:len\(t\)\], s\[\2:\2\+\1:len\(s\)\]\)"));

  [Test]
  public void AFill_IsClearForZeroWhereGoHasIt() => Assert.Multiple(() => {
    Assert.That(Done([_s], IrIntrinsicOp.ArrayClear, null, R(_s)), Does.Contain("\tclear(s)\n"));
    Assert.That(Done([_s], IrIntrinsicOp.ArrayClear, "go1.20", R(_s)), Does.Contain("\tplyFillInt32(s, 0)\n"));
    Assert.That(Done([_s], IrIntrinsicOp.ArrayFill, null, R(_s), I(0)), Does.Contain("\tclear(s)\n"));
    Assert.That(Done([_s, _n], IrIntrinsicOp.ArrayFill, null, R(_s), R(_n)), Does.Contain("\tplyFillInt32(s, n)\n").And.Contain("func plyFillInt32("));
  });

  [Test]
  public void AnArrayThatMayBeNull_IsCheckedFirst() {
    var maybe = Function("maybe", _ints, [_n], new IrIf(new IrBinary(IrBinaryOp.Less, R(_n), I(0)), new IrBlock([new IrReturn(new IrNull(_ints))]), null), new IrReturn(new IrNewArray(_ints, R(_n))));
    var clear = Function("f", IrType.Void, [_n], new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayClear, IrType.Void, [new IrCall("maybe", _ints, [R(_n)])])));
    Assert.That(Emit(new IrModule("M", [maybe, clear])), Does.Contain("clear(plyNotNilInt32s("));
  }

}
