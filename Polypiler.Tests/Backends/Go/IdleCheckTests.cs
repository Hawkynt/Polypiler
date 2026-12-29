using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// A check whose answer is known is not written: of a receiver (#3855), of a signed division (#3856), of a checked operation (#3920), of a part of a
/// view in front of a load (#3857). <c>be-go-idle-checks.feature</c> compares what the packages compute with .NET.
/// </summary>
[TestFixture]
public sealed class IdleCheckTests {

  private const string Reader = "public sealed class R { public int X; public R N; public int[] A; public int Skip(int n) { if (n == 0) return 0; this.X += n; return this.X; } public int Read(int n) { this.X += n; return this.X; } ";

  private static readonly IrLocal _x = L("x", IrType.I32);

  private static readonly IrLocal _y = L("y", IrType.I32);

  private static string Text(IrModule module, TargetPassOptions? passes = null)
    => string.Join("\n", GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, passes ?? TargetPassOptions.Default).Files.Select(file => file.Content));

  private static string Of(string body, string parameters = "R r, R q, bool b, int n")
    => Text(PrototypeFixture.Import("S.cs", Reader + "} public static class S { static void Drop(ref R r) => r = null; static int Log(int x) => x; public static int F(" + parameters + ") { " + body + " } }"));

  [TestCase("r.Skip(0); return r.Skip(1);", TestName = "Go receiver: known behind a call")]
  [TestCase("r.Skip(0); return r.Skip(Log(1));", TestName = "Go receiver: known behind a call, an argument calls something")]
  [TestCase("n = r.X; return r.Skip(1);", TestName = "Go receiver: known behind a field read")]
  [TestCase("r.X = n; return r.Skip(1);", TestName = "Go receiver: known behind a field written")]
  [TestCase("if (r == null) return 0; return r.Skip(1);", TestName = "Go receiver: known behind a test that leaves")]
  [TestCase("if (r != null) return r.Skip(1); return 0;", TestName = "Go receiver: known inside a test")]
  [TestCase("return r != null && r.Skip(1) > 0 ? 1 : 2;", TestName = "Go receiver: known behind a test in a condition")]
  [TestCase("if (null != r) return r.Skip(1); return 0;", TestName = "Go receiver: null on the left")]
  [TestCase("if (r == null || n == 0) return 0; return r.Skip(1);", TestName = "Go receiver: known behind a test with another")]
  [TestCase("r = new R(); return r.Skip(1);", TestName = "Go receiver: a new object")]
  [TestCase("r.Skip(0); q = r; return q.Skip(1);", TestName = "Go receiver: a copy of a known one")]
  [TestCase("r.Skip(0); for (var i = 0; i < n; ++i) n -= r.Skip(1); return n;", TestName = "Go receiver: known in a loop that does not write it")]
  public void AReceiverShownToBeAnObject_IsNotCheckedAgain(string body)
    => Assert.That(Of(body), Does.Contain("r.Skip(1)").Or.Contain("r.Skip(log(1))").Or.Contain("q.Skip(1)").Or.Contain("Skip(1)").And.Not.Match(@"plyNotNilR\(\w+\)\.Skip\((1|log\(1\))\)"));

  [TestCase("return r.Skip(1);", TestName = "Go receiver: the first call")]
  [TestCase("r.Skip(0); r = q; return r.Skip(1);", TestName = "Go receiver: written since")]
  [TestCase("if (b) r.Skip(0); return r.Skip(1);", TestName = "Go receiver: known on one path alone")]
  [TestCase("r.Skip(0); for (var i = 0; i < n; ++i) { n -= r.Skip(1); r = r.N; } return n;", TestName = "Go receiver: written in the loop")]
  [TestCase("r.Skip(0); Drop(ref r); return r.Skip(1);", TestName = "Go receiver: passed by reference")]
  [TestCase("System.Action drop = () => r = null; r.Skip(0); drop(); return r.Skip(1);", TestName = "Go receiver: captured by a closure")]
  [TestCase("r.N.Skip(0); return r.N.Skip(1);", TestName = "Go receiver: a field behind a call")]
  [TestCase("if (r == q) return 0; return r.Skip(1);", TestName = "Go receiver: compared with another object")]
  [TestCase("if (r == null) return r.Skip(1); return 0;", TestName = "Go receiver: inside the test for null")]
  [TestCase("if (r == null) n = 1; return r.Skip(1);", TestName = "Go receiver: behind a test that does not leave")]
  public void AReceiverThatMayBeNil_IsChecked(string body)
    => Assert.That(Of(body), Does.Match(@"plyNotNilR\([\w.]+\)\.Skip\(1\)"));

  [TestCase("public int M(int n, int[] a) => this.Read(n) + 1;", false)]
  [TestCase("public bool P() => this.Read(1) != 0; public int M(int n, int[] a) => this.P() ? 1 : 2;", false)]
  [TestCase("public int M(int n, int[] a) => n + this.Read(n);", false)]
  [TestCase("public int M(int n, int[] a) => -(int)(long)this.Read(n);", false)]
  [TestCase("public int M(int n, int[] a) { var s = 0; while (this.Read(1) < n) s += n; return s; }", false)]
  [TestCase("public int M(int n, int[] a) { this.Read(1); return 1; }", false)]
  [TestCase("public int M(int n, int[] a) { n = this.Read(1); return n * n; }", false)]
  [TestCase("public int M(int n, int[] a) { this.X = this.Read(n); return 1; }", false)]
  [TestCase("public int M(int n, int[] a) => this.Read(1) > 0 && n > 0 ? 1 : 2;", false)]
  [TestCase("public int M(int n, int[] a) => n > 0 && this.Read(1) > 0 ? 1 : 2;", true)]
  [TestCase("public int M(int n, int[] a) => this.Skip(n);", true)]
  [TestCase("public int M(int n, int[] a) => this.Read(a[0]);", true)]
  [TestCase("public int M(int n, int[] a) => a[0] + this.Read(n);", true)]
  [TestCase("public int M(int n, int[] a) => S.G() + this.Read(n);", true)]
  [TestCase("public int M(int n, int[] a) => n == 0 ? 0 : this.O(n - 1); public int O(int n) => this.M(n, null);", true)]
  [TestCase("public int M(int n, int[] a) => this.O(n); public int O(int n) => this.M(n, null) + 1;", true)]
  [TestCase("public int M(int n, int[] a) { while (n > 0) n -= this.Read(1); return n; }", true)]
  public void AMethodThatStartsWithACallOfItsObject_ReadsAsThatOneDoes(string method, bool isChecked) {
    var text = GoIr.Emit(PrototypeFixture.Import("S.cs", Reader + method + " } public static class S { public static int G() => 1; static R Pick(bool b) { if (b) return new R(); return null; } public static int F(bool b, int n, int[] a) => Pick(b).M(n, a); }"));
    Assert.That(text.Contains("plyNotNilR(pick(b)).M(", StringComparison.Ordinal), Is.EqualTo(isChecked), text);
  }

  [Test]
  public void ACallOfTheBaseClassOrOfAnOverride_IsFollowedAsItRuns() {
    const string Classes = "public class A { public int X; public virtual int V() => 1; public int M() => this.V(); } public class B : A { public override int V() => 2; public int N() => base.M() + this.X; } ";
    var text = GoIr.Emit(PrototypeFixture.Import("S.cs", Classes + "public static class S { static B Pick(bool b) { if (b) return new B(); return null; } static A Up(bool b) { if (b) return new A(); return null; } public static int F(bool b) => Up(b).M(); public static int G(bool b) => Pick(b).N(); }"));
    Assert.That(text, Does.Contain("return up(b).M()"), "the override is found through the object");
    Assert.That(text, Does.Contain("plyNotNilB(pick(b)).N()"), "the call of the base class is not followed");
  }

  // The dividend or the divisor shows it.
  [TestCase("return 8 / x;", "return 8 / x")]
  [TestCase("return 21 % x;", "return 21 % x")]
  [TestCase("return -2147483647 / x;", "return -2147483647 / x")]
  [TestCase("return x % a.Length;", "return x % int32(len(a))")]
  [TestCase("if (y <= 0) return 0; return x / y;", "return x / y")]
  [TestCase("if (y < 0) return 0; return x / y;", "return x / y")]
  [TestCase("if (y >= -1) return 0; return x / y;", "return x / y")]
  [TestCase("if (x < 0) return 0; return x / y;", "return x / y")]
  [TestCase("if (y <= 0) return 0; x /= y; return x;", "x /= y")]
  [TestCase("if (y <= 0) return 0; x %= y; return x;", "x %= y")]
  // It does not.
  [TestCase("return x / y;", "return plyDivInt32(x, y)")]
  [TestCase("return x % y;", "return plyRemInt32(x, y)")]
  [TestCase("return int.MinValue / x;", "plyDivInt32(-2147483648, x)")]
  [TestCase("if (y < -1) return 0; return x / y;", "return plyDivInt32(x, y)")]
  [TestCase("return (x + 1) / y;", "return plyDivInt32(x+1, y)")]
  [TestCase("x /= y; return x;", "plyDivInt32(x, y)")]
  public void ADivision_IsGosWhereItCannotOverflow(string body, string expected)
    => Assert.That(Text(PrototypeFixture.Import("S.cs", "public static class S { public static int F(int x, int y, int[] a) { " + body + " } }")), Does.Contain(expected));

  [Test]
  public void ADivisionOfLongs_IsTheSame() => Assert.Multiple(() => {
    Assert.That(Text(PrototypeFixture.Import("S.cs", "public static class S { public static long F(long x) => 7L / x; }")), Does.Contain("return 7 / x"));
    Assert.That(Text(PrototypeFixture.Import("S.cs", "public static class S { public static long F(long x) => long.MinValue / x; }")), Does.Contain("plyDivInt64("));
  });

  [Test]
  public void AQuotientInFrontOfACall_IsTakenFirstWhereItsDivisorMayBeZero() => Assert.Multiple(() => {
    string Written(string value) => Text(PrototypeFixture.Import("S.cs", "public static class S { static int _n; static int Next() { _n = _n + 1; return _n; } public static int F(int x, int[] a) { " + value + " } }"));
    Assert.That(Written("return 8 / x + Next();"), Does.Match(@"t := 8 / x\n\treturn t \+ next\(\)"));
    Assert.That(Written("if (x <= 0) return 0; return 8 / x + Next();"), Does.Match(@"return 8/x \+ next\(\)"));
  });

  [Test]
  public void ADivisorOfConstantsAlone_StaysWithTheHelper()
    => Assert.That(Text(Returning(IrType.I32, [_x], Bin(IrBinaryOp.Divide, I(8), Bin(IrBinaryOp.Subtract, I(1), I(1))))), Does.Contain("plyDivInt32(8, "), "Go refuses to compile a division by zero");

  [Test]
  public void ADivisionThatStandsTwice_IsGosInThePlaceWhereItHolds() {
    var division = Bin(IrBinaryOp.Divide, R(_x), R(_y));
    string Written(IrStmt between) => Text(new("M", [Function("f", IrType.I32, [_x, _y], new IrIf(Bin(IrBinaryOp.Greater, R(_y), I(0)), Block(new IrReturn(division)), null), between, new IrReturn(division))]));
    Assert.That(Written(new IrAssign(_x, I(5))), Does.Not.Contain("plyDivInt32("));
    Assert.That(Written(new IrAssign(_x, I(int.MinValue))), Does.Contain("\t\treturn x / y\n").And.Contain("\n\treturn plyDivInt32(x, y)\n"));
  }

  [Test]
  public void TheDivisions_ArePartOfO0008() {
    var module = Returning(IrType.I32, [_x], Bin(IrBinaryOp.Divide, I(8), R(_x)));
    Assert.Multiple(() => {
      Assert.That(Text(module), Does.Contain("return 8 / x\n"));
      Assert.That(Text(module, TargetPassOptions.None), Does.Contain("return plyDivInt32(8, x)\n"));
      Assert.That(Text(module, new() { Disabled = new HashSet<string> { GoEmitter.KnownBounds.Id } }), Does.Contain("return plyDivInt32(8, x)\n"));
    });
  }

  // The number fits.
  [TestCase("if (x > 2147483635) return 0; return checked(x + 12);", "return x + 12")]
  [TestCase("if (x < -2147483636) return 0; return checked(x - 12);", "return x - 12")]
  [TestCase("if (x < -536870912 || x > 536870911) return 0; return checked(x * 4);", "return x * 4")]
  [TestCase("if (x < -2147483647) return 0; return checked(-x);", "return -x")]
  [TestCase("if (n < -2147483648 || n > 2147483647) return 0; return checked((int)n);", "return int32(n)")]
  [TestCase("if (x < 0 || x > 255) return 0; return checked((byte)x);", "return int32(uint8(x))")]
  [TestCase("if (x < 0) return 0; return (int)(checked((uint)x) >> 1);", "uint32(x)")]
  [TestCase("for (var i = 0; i < 8; ++i) y += checked((int)((long)i + 12)); return y;", "y += i + 12")]
  [TestCase("for (var i = 0; i < 8; ++i) y += a[checked((int)((long)i + 12))]; return y;", "a[i+12]")]
  [TestCase("if (n < 0 || n > 9) return 0; return a[checked((int)n)];", "return a[n]")]
  [TestCase("a[checked((int)n)] = a[1]; return 0;", "a[n] = a[1]")]
  [TestCase("if (x < 0 || x > 99) return 0; b[0] = checked((byte)(x + 12)); return 0;", "b[0] = uint8(x + 12)")]
  [TestCase("if (x < 12 || x > 99) return 0; b[0] = checked((byte)(x - 12)); return 0;", "b[0] = uint8(x - 12)")]
  [TestCase("if (x < 0 || x > 9) return 0; b[0] = checked((byte)(x * 12)); return 0;", "b[0] = uint8(x * 12)")]
  [TestCase("if (n < 0 || n > 99) return 0; b[0] = checked((byte)(int)n); return 0;", "b[0] = uint8(n)")]
  [TestCase("if (x < -99 || x > 0) return 0; b[0] = checked((byte)-x); return 0;", "b[0] = uint8(-x)")]
  // It may not.
  [TestCase("if (x > 2147483636) return 0; return checked(x + 12);", "return plyAddCheckedInt32(x, 12)")]
  [TestCase("if (x < -2147483637) return 0; return checked(x - 12);", "return plySubCheckedInt32(x, 12)")]
  [TestCase("if (x < -536870912 || x > 536870912) return 0; return checked(x * 4);", "return plyMulCheckedInt32(x, 4)")]
  [TestCase("return checked(-x);", "return plyNegCheckedInt32(x)")]
  [TestCase("if (n < -2147483648 || n > 2147483648) return 0; return checked((int)n);", "return plyConvInt64ToInt32(n)")]
  [TestCase("if (x < 0 || x > 256) return 0; return checked((byte)x);", "plyConvInt32ToUint8(x)")]
  [TestCase("if (x < -1) return 0; return (int)(checked((uint)x) >> 1);", "plyConvInt32ToUint32(x)")]
  [TestCase("System.Action raise = () => x = int.MaxValue; if (x > 5) return 0; raise(); return checked(x + 12);", "plyAddCheckedInt32(x, 12)")]
  [TestCase("a[checked((int)n)] = Next(); return 0;", "plyConvInt64ToInt32(n)")]
  public void ACheckedOperation_IsGosWhereItsNumberFits(string body, string expected)
    => Assert.That(Text(PrototypeFixture.Import("S.cs", "public static class S { static int _n; static int Next() { _n = _n + 1; return _n; } public static int F(int x, int y, long n, int[] a, byte[] b) { " + body + " } }")), Does.Contain(expected));

  [Test]
  public void ACheckedProductOfUnsignedLongs_StaysWithTheHelper()
    => Assert.That(Text(PrototypeFixture.Import("S.cs", "public static class S { public static ulong F(ulong x, ulong y) => checked(x * y); }")), Does.Contain("return plyMulCheckedUint64(x, y)"));

  [Test]
  public void AnIndexOfAListBesideAReadOfOne_IsGosOwnUnlessAClassIsAskedFor() => Assert.Multiple(() => {
    string Written(string body) => Text(PrototypeFixture.Import("S.cs", "using System; using System.Collections.Generic; public static class S { public static void F(List<int> l, long n) { " + body + " } }"));
    Assert.That(Written("l[checked((int)n)] = l[1] + 1;"), Does.Contain("(*l)[n] = (*l)[1] + 1"));
    Assert.That(Written("try { l[checked((int)n)] = l[1] + 1; } catch (OverflowException) { l.Clear(); }"), Does.Contain("plyConvInt64ToInt32(n)"));
  });

  [Test]
  public void ACheckedOperationThatStandsTwice_IsGosInThePlaceWhereItFits() {
    var sum = Bin(IrBinaryOp.AddChecked, R(_x), I(12));
    string Written(int second) => Text(new("M", [Function("f", IrType.I32, [_x, _y], new IrIf(Bin(IrBinaryOp.Less, R(_x), I(9)), Block(new IrReturn(sum)), null), new IrAssign(_x, I(second)), new IrReturn(sum))]));
    Assert.That(Written(5), Does.Not.Contain("plyAddCheckedInt32("));
    Assert.That(Written(int.MaxValue), Does.Contain("\t\treturn x + 12\n").And.Contain("\n\treturn plyAddCheckedInt32(x, 12)\n"));
  }

  [Test]
  public void TheCheckedOperations_ArePartOfO0008() {
    var module = PrototypeFixture.Import("S.cs", "public static class S { public static int F(int x) { if (x > 99) return 0; return checked(x + 12); } }");
    Assert.Multiple(() => {
      Assert.That(Text(module), Does.Contain("return x + 12\n"));
      Assert.That(Text(module, TargetPassOptions.None), Does.Contain("return plyAddCheckedInt32(x, 12)\n"));
      Assert.That(Text(module, new() { Disabled = new HashSet<string> { GoEmitter.KnownBounds.Id } }), Does.Contain("return plyAddCheckedInt32(x, 12)\n"));
    });
  }

  private static string Part(string body, string parameters)
    => Text(PrototypeFixture.Import("S.cs", "using System; using System.Buffers.Binary; public static class S { static int _n; static uint Next() { _n = _n + 1; return (uint)_n; } static int[] _a = new int[2]; public static " + body.Split('|')[0] + " F(" + parameters + ") { " + body.Split('|')[1] + " } }"));

  [TestCase("uint|return BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(5));", "return plyLoadLittleUint32(h, 5)")]
  [TestCase("uint|return BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(i));", "return plyLoadLittleUint32(h, int(i))")]
  [TestCase("uint|return BinaryPrimitives.ReadUInt32BigEndian(h.Slice(i, 4));", "return plyLoadBigUint32(h, int(i))")]
  [TestCase("ushort|return BinaryPrimitives.ReadUInt16LittleEndian(h.Slice(i, 2));", "return plyLoadLittleUint16(h, int(i))")]
  [TestCase("ulong|return BinaryPrimitives.ReadUInt64BigEndian(h.Slice(i, 8));", "return plyLoadBigUint64(h, int(i))")]
  [TestCase("uint|return BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(2).Slice(3));", "return plyLoadLittleUint32(h, 5)")]
  [TestCase("uint|return BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(i, 5));", "plyLoadLittleUint32(plySliceUint8(h, int(i), 5), 0)")]
  [TestCase("uint|return BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(i, 3));", "plyLoadLittleUint32(plySliceUint8(h, int(i), 3), 0)")]
  [TestCase("uint|return BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(1, i));", "plyLoadLittleUint32(plySliceUint8(h, 1, int(i)), 0)")]
  public void ALoadFromAPart_IsOneFromTheViewWhereBothChecksAreOne(string body, string expected)
    => Assert.That(Part(body, "ReadOnlySpan<byte> h, int i"), Does.Contain(expected));

  [TestCase("BinaryPrimitives.WriteUInt32LittleEndian(h.Slice(i), x);", "plyStoreLittleUint32(h, int(i), x)")]
  [TestCase("BinaryPrimitives.WriteUInt16BigEndian(h.Slice(i, 2), (ushort)x);", "plyStoreBigUint16(h, int(i), uint16(x))")]
  [TestCase("BinaryPrimitives.WriteUInt32LittleEndian(h.Slice(i), Next());", "plyStoreLittleUint32(plySliceFromUint8(h, int(i)), 0, next())")]
  [TestCase("BinaryPrimitives.WriteUInt32LittleEndian(h.Slice(i), (uint)_a[i]);", "plySliceFromUint8(h, int(i))")]
  public void AStoreIntoAPart_KeepsItWhereItsValueCouldTellTheOrder(string body, string expected)
    => Assert.That(Part("void|" + body, "Span<byte> h, int i, uint x"), Does.Contain(expected));

  /// <summary>An access behind the start of a part, which no method of .NET makes of one.</summary>
  [Test]
  public void AnAccessBehindTheStartOfAPart_IsMovedWhereTheStartIsAConstant() {
    var view = L("v", IrType.ReadOnlySpan(IrType.U8));
    IrExpr Load(IrExpr start, long at, params IrExpr[] length) => new IrIntrinsic(IrIntrinsicOp.LoadLittle, IrType.U32, [new IrIntrinsic(IrIntrinsicOp.Slice, view.Type, [R(view), start, .. length]), I(at)]);
    string Written(IrExpr value) => Text(Returning(IrType.U32, [view, _x], value));
    Assert.Multiple(() => {
      Assert.That(Written(Load(I(4), 2)), Does.Contain("plyLoadLittleUint32(v, 6)"));
      Assert.That(Written(Load(I(4), 2, I(6))), Does.Contain("plyLoadLittleUint32(v, 6)"));
      Assert.That(Written(Load(R(_x), 2)), Does.Contain("plyLoadLittleUint32(plySliceFromUint8(v, int(x)), 2)"), "a negative start could be in range again");
      Assert.That(Written(Load(I(4), int.MaxValue)), Does.Contain("plySliceFromUint8(v, 4)"));
      Assert.That(Written(Load(I(-1), 2)), Does.Contain("plySliceFromUint8(v, -1)"));
      Assert.That(Written(Load(I(4), -1)), Does.Contain("plySliceFromUint8(v, 4)"));
    });
  }

}
