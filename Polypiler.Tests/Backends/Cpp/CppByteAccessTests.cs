using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Numbers in the bytes of an array or a view: read and written with one access (#4691) and at an offset instead of at the
/// start of a part that is made for them (#4692).
/// </summary>
[TestFixture]
public sealed class CppByteAccessTests {

  private static readonly IrType _bytes = IrType.Array(IrType.U8);
  private static readonly IrType _span = IrType.Span(IrType.U8);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _a = L("a", _bytes);
  private static readonly IrLocal _v = L("v", _span);

  private static IrIntrinsic Part(params IrExpr[] bounds) => new(IrIntrinsicOp.Slice, _span, [R(_v), .. bounds]);

  private static IrIntrinsic View(params IrExpr[] bounds) => new(IrIntrinsicOp.ViewOf, _span, [R(_a), .. bounds]);

  private static IrIntrinsic Load(IrExpr bytes, IrExpr at, IrIntrinsicOp op = IrIntrinsicOp.LoadLittle, IrType? type = null) => new(op, type ?? IrType.U32, [bytes, at]);

  private static IrIntrinsic Store(IrExpr bytes, IrExpr at, IrExpr value, IrIntrinsicOp op = IrIntrinsicOp.StoreLittle) => new(op, IrType.Void, [bytes, at, value]);

  private static IrExpr Element(int index) => new IrArrayLoad(R(_a), I(index));

  /// <summary>A module that runs statements over an array <c>a</c> of 9 bytes from 1 on and a view <c>v</c> of all of it, and gives a number of its bytes and of <c>n</c>.</summary>
  private static IrModule Module(params IrStmt[] body) {
    var i = L("i", IrType.I32);
    return new("M", [Function("f", IrType.U32, [_n], [
      new IrDeclare(_a, new IrNewArray(_bytes, I(9))),
      new IrDeclare(_v, View()),
      new IrDeclare(i, I(0)),
      new IrFor(Bin(IrBinaryOp.Less, R(i), I(9)), Block(new IrStore(R(_a), R(i), new IrConvert(IrType.U8, Bin(IrBinaryOp.Add, R(i), I(1))))),
        Block(new IrAssign(i, Bin(IrBinaryOp.Add, R(i), I(1))))),
      .. body,
      new IrReturn(Load(R(_v), I(2)))
    ])]);
  }

  private static string Ran(IrModule module, int argument) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, argument)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  private static void Becomes(IrStmt statement, IrStmt expected) {
    var module = Module(statement);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var changed = CppByteAccess.Run(module);
    Assert.That(IrVerifier.Verify(changed), Is.Empty);
    Assert.That(IrPrinter.Print(changed), Is.EqualTo(IrPrinter.Print(Module(expected))));
    foreach (var argument in new[] { int.MinValue, -1, 0, 1, 4, 5, 6, 8, 9, 10, int.MaxValue })
      Assert.That(Ran(changed, argument), Is.EqualTo(Ran(module, argument)), $"f({argument})");
  }

  private static void Becomes(IrExpr value, IrExpr expected) => Becomes(new IrReturn(value), new IrReturn(expected));

  private static void Stays(IrExpr value) => Becomes(value, value);

  private static void Stays(IrStmt statement) => Becomes(statement, statement);

  [Test]
  public void ANumberAtTheStartOfAPart_IsReadAtItsOffset([Values(IrIntrinsicOp.LoadLittle, IrIntrinsicOp.LoadBig)] IrIntrinsicOp op) => Assert.Multiple(() => {
    Becomes(Load(Part(R(_n)), I(0), op), Load(R(_v), R(_n), op));
    Becomes(Load(View(R(_n)), I(0), op), Load(View(), R(_n), op));
    Becomes(Load(Part(R(_n), I(4)), I(0), op), Load(R(_v), R(_n), op));
    Becomes(Load(Part(I(4), Bin(IrBinaryOp.Subtract, I(8), I(4))), I(0), op), Load(R(_v), I(4), op));
    // A writable part, read; one of the whole view is no part.
    Becomes(Load(new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(IrType.U8), [Part(R(_n))]), I(0), op), Load(R(_v), R(_n), op));
    Stays(Load(new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(IrType.U8), [R(_v)]), I(0), op));
    // The part of a part is made once less.
    Becomes(Load(new IrIntrinsic(IrIntrinsicOp.Slice, _span, [Part(I(1)), R(_n)]), I(0), op), Load(Part(I(1)), R(_n), op));
  });

  [Test]
  public void ANumberIsWrittenAtItsOffset([Values(IrIntrinsicOp.StoreLittle, IrIntrinsicOp.StoreBig)] IrIntrinsicOp op) => Assert.Multiple(() => {
    Becomes(new IrExprStmt(Store(Part(R(_n)), I(0), U(7), op)), new IrExprStmt(Store(R(_v), R(_n), U(7), op)));
    Becomes(new IrExprStmt(Store(View(R(_n)), I(0), U(7), op)), new IrExprStmt(Store(View(), R(_n), U(7), op)));
  });

  [Test]
  public void APartThatIsCheckedOtherwise_Stays() => Assert.Multiple(() => {
    // Longer or shorter than the number, or of a length nothing knows.
    Stays(Load(Part(R(_n), I(5)), I(0)));
    Stays(Load(Part(R(_n), I(3)), I(0)));
    Stays(Load(Part(I(0), R(_n)), I(0)));
    // Not at its start.
    Stays(Load(Part(R(_n)), I(1)));
    Stays(Load(Part(I(1)), R(_n)));
    Stays(Load(R(_v), R(_n)));
    Stays(Load(View(), R(_n)));
  });

  /// <summary>The part is checked before the value is computed: one that traps or writes itself would come first.</summary>
  [Test]
  public void AValueThatMayTrapOrWrite_KeepsThePart() => Assert.Multiple(() => {
    Stays(new IrExprStmt(Store(Part(R(_n)), I(0), Load(R(_v), R(_n)))));
    Stays(new IrExprStmt(Store(Part(R(_n)), I(0), Bin(IrBinaryOp.Divide, U(8), new IrConvert(IrType.U32, R(_n))))));
  });

  [Test]
  public void TheLengthOfAPart_IsANumber() => Assert.Multiple(() => {
    static IrExpr Length(IrExpr view) => new IrConvert(IrType.U32, new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [view]));
    Becomes(Length(Part(I(3), Bin(IrBinaryOp.Subtract, I(7), I(3)))), Length(Part(I(3), I(4))));
    Becomes(Length(View(I(0), Bin(IrBinaryOp.Subtract, R(_n), I(0)))), Length(View(I(0), R(_n))));
    Becomes(Length(Part(I(3), Bin(IrBinaryOp.Subtract, I(3), I(7)))), Length(Part(I(3), I(-4))));
    // The difference is cut to its type: what overflows is left to the program.
    Stays(Length(Part(I(3), Bin(IrBinaryOp.Subtract, I(int.MinValue), I(1)))));
    Stays(Length(Part(I(3), Bin(IrBinaryOp.Subtract, R(_n), I(3)))));
    Stays(Length(Part(I(3), Bin(IrBinaryOp.Subtract, I(7), R(_n)))));
    Stays(Length(Part(I(3), Bin(IrBinaryOp.Add, I(3), I(1)))));
  });

  [Test]
  public void AModuleWithoutAPart_StaysAsItIs() {
    var module = Module(new IrReturn(Load(R(_v), R(_n))));
    Assert.That(CppByteAccess.Run(module), Is.SameAs(module));
  }

  private const string Reads = "using System.Buffers.Binary; public static class M { public static uint F(ReadOnlySpan<byte> a, int at) => BinaryPrimitives.ReadUInt32BigEndian(a[at..]); }";

  private static string Written(string source, params string[] disabled) {
    var module = CppEmitter.Legalize(ImportCSharp(source), () => PrecomputedImplementations.Module, CppProfile.Cpp20, passes: TargetPassOptions.Default with { Disabled = new HashSet<string>(disabled) });
    return string.Concat(CppEmitter.Emit(module, CppProfile.Cpp20).Select(file => file.Content)).ReplaceLineEndings("\n");
  }

  [Test]
  public void O0015_SwitchesTheOffsetsOff() => Assert.Multiple(() => {
    Assert.That(Written("using System; " + Reads), Does.Contain("ply_load_endian<std::uint32_t, false>(a, at)"));
    Assert.That(Written("using System; " + Reads, "O0015"), Does.Contain("ply_load_endian<std::uint32_t, false>(ply_view_slice(a, at), 0)"));
  });

  /// <summary>Test design of #4694: which of the two exceptions an access outside throws, by what is accessed and by who asks.</summary>
  private const string Ends = """
    using System;
    using System.Buffers.Binary;
    public static class Ends {
      public static uint A(byte[] a, int at) => BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(at));
      static uint V(ReadOnlySpan<byte> a, int at) => BinaryPrimitives.ReadUInt32LittleEndian(a[at..]);
      static uint W(ReadOnlySpan<byte> a) => BinaryPrimitives.ReadUInt32BigEndian(a);
      static void S(Span<byte> a, int at) => BinaryPrimitives.WriteUInt16LittleEndian(a[at..], 7);
      static int E(ReadOnlySpan<byte> a, int at) => a[at];
      public static int Part(int n) { var a = new byte[] { 1, 2, 3, 4, 5 }; try { return (int)V(a, n); } catch (IndexOutOfRangeException) { return -1; } catch (ArgumentOutOfRangeException) { return -2; } }
      public static int Below(int n) { var a = new byte[] { 1, 2, 3, 4, 5 }; try { return (int)V(a, -n); } catch (IndexOutOfRangeException) { return -1; } catch (ArgumentOutOfRangeException) { return -2; } }
      public static int Whole(int n) { var a = new byte[n]; try { return (int)W(a); } catch (IndexOutOfRangeException) { return -1; } catch (ArgumentOutOfRangeException) { return -2; } }
      public static int Stored(int n) { var a = new byte[5]; try { S(a, n); return a[n]; } catch (IndexOutOfRangeException) { return -1; } catch (ArgumentOutOfRangeException) { return -2; } }
      public static int Element(int n) { var a = new byte[] { 1, 2, 3, 4, 5 }; try { return E(a, n); } catch (ArgumentOutOfRangeException) { return -2; } catch (IndexOutOfRangeException) { return -1; } }
    }
    """;

  private const string EndsOfDotNet = """
    Part: 67305985 84148994 -2 -2 -2 -2 -2
    Below: 67305985 -2 -2 -2 -2 -2 -2
    Whole: -2 -2 -2 -2 0 0 0
    Stored: 7 7 7 7 -2 -2 -2
    Element: 1 2 3 4 5 -1 -1
    """;

  [Test, Category("Slow")]
  public void AnAccessOutsideOfAView_IsAnArgumentOutOfRange([Values] CppStandard standard) => GivesTheValuesOfDotNet(Ends, "ends", EndsOfDotNet, [0, 1, 2, 3, 4, 5, 6], standard);

  [Test]
  public void OnlyAModuleThatNamesTheExceptions_TellsThemApart() => Assert.Multiple(() => {
    Assert.That(Written(Ends), Does.Contain("ply_load_view<std::uint32_t, true>(a, at)").And.Contain("ply_store_view<std::uint16_t, true>(a, at, static_cast<std::uint16_t>(7u))"));
    Assert.That(Written(Ends), Does.Contain("ply_load_endian<std::uint32_t, true>(a, at)"));
    Assert.That(Written("using System; " + Reads), Does.Not.Contain("ply_load_view"));
  });

  /// <summary>Test design of #4691 and #4692: every width, both byte orders, integers and floats, the last offset that fits and the first that does not.</summary>
  private const string Program = """
    using System;
    using System.Buffers.Binary;
    public static class Orders {
      static byte[] Bytes() { var a = new byte[24]; for (var i = 0; i < a.Length; ++i) a[i] = (byte)(i * 37 + 129); return a; }
      static Span<byte> Of(byte[] a) => a;
      static int Fold(long v) => (int)(v ^ (v >> 32));
      static int Fold(byte[] a) { var h = 17; foreach (var b in a) h = h * 31 + b; return h; }
      public static int L16(int n) { var a = Bytes(); return BinaryPrimitives.ReadUInt16LittleEndian(Of(a)[(n)..]); }
      public static int B16(int n) { var a = Bytes(); return BinaryPrimitives.ReadInt16BigEndian(Of(a)[(n)..]); }
      public static int L32(int n) { var a = Bytes(); return BinaryPrimitives.ReadInt32LittleEndian(Of(a).Slice(n, 4)); }
      public static int B32(int n) { var a = Bytes(); return (int)BinaryPrimitives.ReadUInt32BigEndian(Of(a)[(n)..]); }
      public static int L64(int n) { var a = Bytes(); return Fold(BinaryPrimitives.ReadInt64LittleEndian(Of(a)[(n)..])); }
      public static int B64(int n) { var a = Bytes(); return Fold((long)BinaryPrimitives.ReadUInt64BigEndian(Of(a)[(n)..])); }
      public static int LF(int n) { var a = Bytes(); return BitConverter.SingleToInt32Bits(BinaryPrimitives.ReadSingleLittleEndian(Of(a)[(n)..])); }
      public static int BD(int n) { var a = Bytes(); return Fold(BitConverter.DoubleToInt64Bits(BinaryPrimitives.ReadDoubleBigEndian(Of(a)[(n)..]))); }
      public static int W16(int n) { var a = Bytes(); BinaryPrimitives.WriteInt16LittleEndian(Of(a)[(n)..], (short)(n - 300)); BinaryPrimitives.WriteUInt16BigEndian(Of(a)[(n + 2)..], 0xABCD); return Fold(a); }
      public static int W32(int n) { var a = Bytes(); BinaryPrimitives.WriteInt32LittleEndian(Of(a)[(n)..], n - 70000); BinaryPrimitives.WriteUInt32BigEndian(Of(a)[(n + 4)..], 0x89ABCDEF); return Fold(a); }
      public static int W64(int n) { var a = Bytes(); BinaryPrimitives.WriteInt64LittleEndian(Of(a)[(n)..], n - (1L << 40)); BinaryPrimitives.WriteUInt64BigEndian(Of(a)[(n)..], 0x89ABCDEF01234567 + (ulong)n); return Fold(a); }
      public static int WF(int n) { var a = Bytes(); BinaryPrimitives.WriteSingleBigEndian(Of(a)[(n)..], n + 0.5f); BinaryPrimitives.WriteDoubleLittleEndian(Of(a)[(n + 4)..], -n - 0.25); return Fold(a); }
      public static int End(int n) { var a = Bytes(); try { return BinaryPrimitives.ReadUInt16LittleEndian(Of(a)[(n + 22)..]); } catch (ArgumentOutOfRangeException) { return -1; } }
      public static int Below(int n) { var a = Bytes(); try { return (int)BinaryPrimitives.ReadUInt32LittleEndian(Of(a)[(-n)..]); } catch (ArgumentOutOfRangeException) { return -1; } }
      public static int Late(int n) { var a = Bytes(); try { BinaryPrimitives.WriteUInt64LittleEndian(Of(a)[(n + 14)..], 1); } catch (ArgumentOutOfRangeException) { return Fold(a) ^ 1; } return Fold(a); }
    }
    """;

  private const string DotNet = """
    L16: 42625 52134 61643 5616 43396 25149
    B16: -32346 -22837 -13328 -4075 -31575 15714
    L32: -255089023 368102310 974516427 1597642224 -204559996 -1400413635
    B32: -2119775248 -1496584171 -873458374 -267044257 -2069246221 1029867436
    L64: 1955896468 -1133210468 -188975980 -1393247116 1957467292 -325282580
    B64: -1801677708 -1667992388 -1804288780 1958540460 -1667978124 -325804820
    LF: -255089023 368102310 974516427 1597642224 -204559996 -1400413635
    BD: -1801677708 -1667992388 -1804288780 1958540460 -1667978124 -325804820
    W16: 1060844399 371544172 -585873747 1770949038 311148594 -1410496541
    W32: -1439932964 -855200353 1952105946 514738721 -614770907 -29851952
    W64: 969041729 -454580168 384385987 -1776763082 428600114 889393485
    WF: 1593725951 1124620671 372161549 184153109 -750724520 1280040494
    End: 54447 -1 -1 -1 -1 -1
    Below: -255089023 -1 -1 -1 -1 -1
    Late: 1090982232 -1279483550 626258712 -1823598772 -1823598772 -1823598772
    """;

  [Test, Category("Slow")]
  public void Numbers_AreThoseOfDotNet([Values] CppStandard standard) => GivesTheValuesOfDotNet(Program, "orders", DotNet, [0, 1, 2, 3, 7, 12], standard);

}
