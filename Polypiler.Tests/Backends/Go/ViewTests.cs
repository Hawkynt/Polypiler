using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Views in Go (#2950): a view is a slice of the same memory; a part and a copy test their range in a
/// helper, since Go slices up to the capacity and copies what fits; the profile chooses <c>clear</c> and
/// <c>slices.Equal</c>. <c>be-go-views.feature</c> builds and runs them.
/// </summary>
[TestFixture]
public sealed class ViewTests {

  private static readonly IrType Bytes = IrType.Span(IrType.U8), Words = IrType.Span(IrType.I32), Read = IrType.ReadOnlySpan(IrType.U8);

  private static readonly IrLocal _a = L("a", IrType.Array(IrType.U8)), _v = L("v", Bytes), _w = L("w", Words), _x = L("x", Words), _i = L("i", IrType.I32);

  private static IrIntrinsic Op(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static string Done(IrLocal[] parameters, IrExpr effect, string? profile = null)
    => Emit(new IrModule("M", [Function("f", IrType.Void, parameters, new IrExprStmt(effect))]), profile);

  [Test]
  public void EveryKindOfViewIsASlice() {
    foreach (var type in new[] { Bytes, Read, IrType.Memory(IrType.U8), IrType.ReadOnlyMemory(IrType.U8) })
      Assert.That(Body(IrType.I32, [L("v", type)], Op(IrIntrinsicOp.ViewLength, IrType.I32, R(L("v", type)))),
        Does.StartWith("func F(v []uint8) int32 {\n\treturn int32(len(v))\n}"), type.ToString());
  }

  [Test]
  public void TheWholeOfAnArrayIsTheArray_AndAPartIsTested() {
    Assert.That(Body(Bytes, [_a], Op(IrIntrinsicOp.ViewOf, Bytes, R(_a))), Does.Contain("return a\n"));
    Assert.That(Body(Bytes, [_a, _i], Op(IrIntrinsicOp.ViewOf, Bytes, R(_a), R(_i))), Does.Contain("return plySliceFromUint8(a, int(i))"));
    var text = Emit(Returning(Bytes, [_v, _i], Op(IrIntrinsicOp.Slice, Bytes, R(_v), I(2), R(_i))));
    Assert.That(text, Does.Contain("return plySliceUint8(v, 2, int(i))").And.Contain("n > len(v)-start").And.Contain("panic(\"argument out of range\")"));
  }

  [Test]
  public void ElementsAreReadWrittenAndSteppedInPlace() {
    var element = new IrArrayLoad(R(_w), R(_i));
    Assert.That(Body(IrType.I32, [_w, _i], element), Does.Contain("return w[i]"));
    Assert.That(Emit(new IrModule("M", [Function("f", IrType.Void, [_w, _i], new IrStore(R(_w), R(_i), I(5)))])), Does.Contain("\tw[i] = 5\n"));
    Assert.That(Done([_w, _i], new IrStep(element, true, true, false)), Does.Contain("\tw[i]++\n"));
    Assert.That(Body(IrType.I32, [_w, _i], new IrStep(element, true, true, false)), Does.Contain("t := w[i]\n\tw[i]++\n\treturn t"));
  }

  [Test]
  public void StackAlloc_IsMake() => Assert.That(Body(Words, [_i], Op(IrIntrinsicOp.StackAlloc, Words, R(_i))), Does.Contain("return make([]int32, i)"));

  [Test]
  public void Copies_TestTheLengthThatCopyCutsTo() {
    var text = Done([_w, _x], Op(IrIntrinsicOp.ViewCopy, IrType.Void, R(_w), R(_x)));
    Assert.That(text, Does.Contain("\tplyCopyInt32(w, x)\n").And.Contain("func plyCopyInt32(source, target []int32) {").And.Contain("copy(target, source)"));
    Assert.That(Done([_w, _x], Op(IrIntrinsicOp.ViewTryCopy, IrType.Bool, R(_w), R(_x))), Does.Contain("\tplyTryCopyInt32(w, x)\n"));
    Assert.That(Body(IrType.Bool, [_w, _x], Op(IrIntrinsicOp.ViewTryCopy, IrType.Bool, R(_w), R(_x))), Does.Contain("return plyTryCopyInt32(w, x)"));
  }

  [Test]
  public void Fill_OfZeroIsClear_WhereTheProfileHasIt() {
    string Filled(IrType element, IrExpr value, string? profile = null) {
      var view = L("v", IrType.Span(element));
      return Done([view], Op(IrIntrinsicOp.ViewFill, IrType.Void, R(view), value), profile);
    }

    Assert.That(Filled(IrType.I32, I(0)), Does.Contain("\tclear(v)\n"));
    Assert.That(Filled(IrType.F64, F64(0)), Does.Contain("\tclear(v)\n"));
    Assert.That(Filled(IrType.F64, F64(-0.0)), Does.Contain("\tplyFillFloat64(v, math.Copysign(0, -1))\n"));
    Assert.That(Filled(IrType.I32, I(7)), Does.Contain("\tplyFillInt32(v, 7)\n"));
    Assert.That(Filled(IrType.I32, I(0), "go1.20"), Does.Contain("\tplyFillInt32(v, 0)\n"));
    Assert.That(Filled(IrType.I32, I(0), "go1.21"), Does.Contain("\tclear(v)\n"));
  }

  [TestCase("i32", null, "slices.Equal(a, b)")]
  [TestCase("i32", "go1.20", "plySlicesEqualInt32(a, b)")]
  [TestCase("u8", null, "plySlicesEqualUint8(a, b)")]
  [TestCase("f32", null, "plySlicesEqualFloat32(a, b)")]
  public void Equality_IsThatOfSlicesForIntegers(string element, string? profile, string expected) {
    var type = IrType.Span(new[] { IrType.I32, IrType.U8, IrType.F32 }.Single(candidate => candidate.ToString() == element));
    IrLocal[] both = [L("a", type), L("b", type)];
    Assert.That(Body(IrType.Bool, both, Op(IrIntrinsicOp.ViewEqual, IrType.Bool, R(both[0]), R(both[1])), profile), Does.Contain("return " + expected));
  }

  [Test]
  public void ToArray_IsACopyThatIsNeverNil()
    => Assert.That(Body(IrType.Array(IrType.U8), [_v], Op(IrIntrinsicOp.ViewToArray, IrType.Array(IrType.U8), R(_v))), Does.Contain("return append([]uint8{}, v...)"));

  [Test]
  public void Reinterpret_IsACopyOfAReadOnlyView_AndRefusedOfAWritableOne() {
    var read = L("r", Read);
    Assert.That(Emit(Returning(IrType.ReadOnlySpan(IrType.U32), [read], Op(IrIntrinsicOp.Reinterpret, IrType.ReadOnlySpan(IrType.U32), R(read)))),
      Does.Contain("return plyViewUint8AsUint32(r)").And.Contain("binary.LittleEndian.Uint32(v[i*4:])").And.Contain("\"encoding/binary\""));
    Assert.That(Body(Read, [read], Op(IrIntrinsicOp.Reinterpret, Read, R(read))), Does.Contain("return r\n"));
    Assert.That(Problems(Returning(IrType.Span(IrType.U32), [_v], Op(IrIntrinsicOp.Reinterpret, IrType.Span(IrType.U32), R(_v)))),
      Has.One.Contains("PLY2151").And.One.Contains("Reinterpret of span<u8>"));
  }

  [Test]
  public void EndianAccess_IsEncodingBinaryOnTheBitsOfTheNumber() {
    string Loaded(IrType type) => Body(type, [_v, _i], Op(IrIntrinsicOp.LoadLittle, type, R(_v), R(_i)));
    Assert.That(Loaded(IrType.U32), Does.Contain("return plyLoadLittleUint32(v, int(i))"));
    Assert.That(Loaded(IrType.I16), Does.Contain("return int16(plyLoadLittleUint16(v, int(i)))"));
    Assert.That(Loaded(IrType.F64), Does.Contain("return math.Float64frombits(plyLoadLittleUint64(v, int(i)))"));
    string Stored(IrExpr value, params IrLocal[] more) => Done([_v, .. more], Op(IrIntrinsicOp.StoreBig, IrType.Void, R(_v), I(1), value));
    Assert.That(Stored(R(L("n", IrType.U16)), L("n", IrType.U16)), Does.Contain("\tplyStoreBigUint16(v, 1, n)\n").And.Contain("binary.BigEndian.PutUint16(v[i:], x)"));
    Assert.That(Stored(R(L("n", IrType.I64)), L("n", IrType.I64)), Does.Contain("\tplyStoreBigUint64(v, 1, uint64(n))\n"));
    Assert.That(Stored(R(L("n", IrType.F32)), L("n", IrType.F32)), Does.Contain("\tplyStoreBigUint32(v, 1, math.Float32bits(n))\n"));
    Assert.That(Stored(I(-1)), Does.Contain("\tplyStoreBigUint32(v, 1, 0xFFFFFFFF)\n"), "Go converts no negative constant to an unsigned type");
  }

  [Test]
  public void AnElementReadBeforeACopyThatChangesIt_IsTakenFirst() {
    var first = new IrArrayLoad(R(_x), I(0));
    var copied = new IrConditional(Op(IrIntrinsicOp.ViewTryCopy, IrType.Bool, R(_w), R(_x)), I(1), I(0));
    Assert.That(Body(IrType.I32, [_w, _x], Bin(IrBinaryOp.Add, first, copied)), Does.Match(@"(t\d*) := x\[0\]\n(?s:.*)plyTryCopyInt32\(w, x\)(?s:.*)return \1 \+ "));
    var length = L("n", IrType.I32);
    Assert.That(Body(IrType.Bool, [_w, _x, length], Bin(IrBinaryOp.Equal, first, new IrArrayLoad(Op(IrIntrinsicOp.Slice, Words, R(_w), R(length)), I(0)))),
      Does.Contain("t := x[0]\n"), "a part may trap, and the read before it traps first");
    var sum = Bin(IrBinaryOp.NotEqual, Op(IrIntrinsicOp.ViewEqual, IrType.Bool, R(_w), R(_x)), Op(IrIntrinsicOp.ViewTryCopy, IrType.Bool, R(_w), R(_x)));
    Assert.That(Body(IrType.Bool, [_w, _x], sum), Does.Contain("return slices.Equal(w, x) != plyTryCopyInt32(w, x)\n"), "two calls");
  }

  [Test]
  public void AVolatileView_IsRefused() {
    var view = L("v", Words.Volatile());
    Assert.That(Problems(Returning(IrType.I32, [view], new IrArrayLoad(R(view), I(0)))), Has.Some.Contains("PLY2150").And.Some.Contains("ArrayLoad of volatile"));
    Assert.That(Problems(new IrModule("M", [Function("f", IrType.Void, [view], new IrStore(R(view), I(0), I(1)))])), Has.Some.Contains("Store into volatile"));
  }

  [Test]
  public void ALocalNamedBinary_LeavesThePackageItsName()
    => Assert.That(GoNaming.Reserved, Does.Contain("binary"));

}
