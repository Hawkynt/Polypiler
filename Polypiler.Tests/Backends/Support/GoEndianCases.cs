using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Words read from and written to an array of bytes (#3081), in C# by <c>BinaryPrimitives</c>, in JavaScript by
/// a <c>DataView</c>, and as operations of the IR where the word leaves the array.
/// </summary>
internal static class GoEndianCases {

  /// <summary>The C# source.</summary>
  public const string Source = """
    using System;
    using System.Buffers.Binary;

    public static class Words {
      public static ushort Little16(byte[] d, int i) => BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(i));
      public static uint Little32(byte[] d, int i) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(i));
      public static ulong Little64(byte[] d) => BinaryPrimitives.ReadUInt64LittleEndian(d);
      public static short Big16(byte[] d, int i) => BinaryPrimitives.ReadInt16BigEndian(d.AsSpan(i));
      public static int Big32(byte[] d, int i) => BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(i));
      public static long Big64(byte[] d) => BinaryPrimitives.ReadInt64BigEndian(d);
      public static long Converted(byte[] d, int i) => BitConverter.ToInt64(d, i);
      public static byte[] Store16(byte[] d, int i, short x) { BinaryPrimitives.WriteInt16BigEndian(d.AsSpan(i), x); return d; }
      public static byte[] Store32(byte[] d, int i, uint x) { BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(i), x); return d; }
      public static byte[] Store64(byte[] d, long x) { BinaryPrimitives.WriteInt64LittleEndian(d, x); return d; }

      public static uint Mix(byte[] d) {
        uint h = 0;
        for (var i = 0; i + 4 <= d.Length; i += 4) {
          h = uint.RotateLeft(h ^ BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(i)), 7) + d[i];
          BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(i), h);
        }

        return h;
      }
    }
    """;

  private static byte[] Bytes(int count) => [.. Enumerable.Range(1, count).Select(value => (byte)(value * 37))];

  /// <summary>The calls of <see cref="Source"/> the C# compiler's build answers.</summary>
  public static IReadOnlyList<PrototypeCall> Calls => [
    new("Little16", [Bytes(3), 0]), new("Little16", [Bytes(3), 1]), new("Little32", [Bytes(9), 0]), new("Little32", [Bytes(9), 5]), new("Little64", [Bytes(8)]),
    new("Big16", [Bytes(8), 6]), new("Big16", [new byte[] { 0x80, 0 }, 0]), new("Big32", [Bytes(9), 5]), new("Big32", [new byte[] { 255, 255, 255, 254 }, 0]), new("Big64", [Bytes(16)]),
    new("Converted", [Bytes(9), 1]), new("Store16", [new byte[4], 2, short.MinValue]), new("Store16", [new byte[4], 0, (short)-2]),
    new("Store32", [new byte[7], 3, 0xDEADBEEFu]), new("Store64", [new byte[9], long.MinValue + 77]), new("Store64", [new byte[8], -1L]),
    new("Mix", [Bytes(16)]), new("Mix", [Bytes(3)]), new("Mix", [new byte[0]])
  ];

  /// <summary>The JavaScript source: the bits of a double and of a single, as the generators of the corpus take them.</summary>
  public const string Script = """
    /** @param {number} x @returns {string} */
    export function double(x) {
      const buffer = new ArrayBuffer(8);
      const view = new DataView(buffer);
      view.setFloat64(0, x, true);
      let r = "";
      for (let i = 0; i < 8; ++i) r += view.getUint8(i).toString(16).padStart(2, "0");
      return r;
    }

    /** @param {number} x @returns {string} */
    export function single(x) {
      const buffer = new ArrayBuffer(4);
      const view = new DataView(buffer);
      view.setFloat32(0, x, false);
      let r = "";
      for (let i = 0; i < 4; ++i) r += view.getUint8(i).toString(16).padStart(2, "0");
      return r;
    }

    /** @param {number} high @param {number} low @returns {number} */
    export function read(high, low) {
      const buffer = new ArrayBuffer(8);
      const view = new DataView(buffer);
      view.setUint32(0, high >>> 0);
      view.setUint32(4, low >>> 0);
      return view.getFloat64(0);
    }
    """;

  /// <summary>Every call of <see cref="Script"/> with the value node gives.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Value)> ScriptCalls { get; } = [
    (new("double", [0.0]), "0000000000000000"), (new("double", [-0.0]), "0000000000000080"), (new("double", [1.5]), "000000000000f83f"),
    (new("double", [-1.0]), "000000000000f0bf"), (new("double", [5e-324]), "0100000000000000"), (new("double", [1.7976931348623157e308]), "ffffffffffffef7f"),
    (new("double", [double.PositiveInfinity]), "000000000000f07f"), (new("double", [double.NegativeInfinity]), "000000000000f0ff"), (new("double", [0.1]), "9a9999999999b93f"),
    (new("single", [0.0]), "00000000"), (new("single", [-0.0]), "80000000"), (new("single", [1.5]), "3fc00000"),
    (new("single", [0.1]), "3dcccccd"), (new("single", [1e39]), "7f800000"), (new("single", [double.NegativeInfinity]), "ff800000"),
    (new("single", [1e-45]), "00000001"), (new("read", [1072693248.0, 0.0]), "1"), (new("read", [3220176896.0, 0.0]), "-1"),
    (new("read", [0.0, 1.0]), "f:0000000000000001"), (new("read", [2146435072.0, 0.0]), "f:7ff0000000000000"), (new("read", [1069128089.0, 2576980378.0]), "f:3fb999999999999a")
  ];

  private static readonly IrType _bytes = IrType.Array(IrType.U8);

  /// <summary>
  /// <c>put(d, i, x)</c> and <c>get(d, i)</c> of 32 bits, <c>kept(d, i, x)</c>, which catches the trap of a store and gives 0, and with the constant index -1 <c>before(d)</c>: a byte
  /// outside the array traps with an index out of range before anything is written (<see cref="IrIntrinsicOp.StoreLittle"/>).
  /// </summary>
  public static IrModule Bounds {
    get {
      var (d, i, x) = (new IrLocal("d", _bytes), new IrLocal("i", IrType.I32), new IrLocal("x", IrType.U32));
      static IrExpr Read(IrLocal local) => new IrLocalRef(local);
      return new("Bounds", [
        new IrFunction("put", true, IrType.Void, [d, i, x], [], new IrBlock([new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StoreLittle, IrType.Void, [Read(d), Read(i), Read(x)]))])),
        new IrFunction("kept", true, IrType.I32, [d, i, x], [], new IrBlock([
          new IrTry(new IrBlock([new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StoreLittle, IrType.Void, [Read(d), Read(i), Read(x)]))]),
            [new IrCatch(IrExceptionClass.Exception, null, null, new IrBlock([new IrReturn(new IrConst(IrType.I32, 0))]))], null),
          new IrReturn(new IrConst(IrType.I32, 1))
        ])),
        new IrFunction("get", true, IrType.U32, [d, i], [], new IrBlock([new IrReturn(new IrIntrinsic(IrIntrinsicOp.LoadBig, IrType.U32, [Read(d), Read(i)]))])),
        new IrFunction("before", true, IrType.U32, [d], [], new IrBlock([new IrReturn(new IrIntrinsic(IrIntrinsicOp.LoadLittle, IrType.U32, [Read(d), new IrConst(IrType.I32, -1)]))]))
      ]);
    }
  }

  private const string Outside = "trap: index out of range";

  /// <summary>Every call of <see cref="Bounds"/> with its outcome, a trap without the arrays; <c>kept</c> shows the array after one as before.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Value)> BoundsCalls { get; } = [
    (new("put", [new byte[] { 9, 9, 9, 9, 9 }, 1, 0x04030201u]), "void | [9,1,2,3,4]"),
    (new("put", [new byte[] { 9, 9, 9, 9, 9 }, 2, 1u]), Outside), (new("put", [new byte[] { 9, 9, 9, 9, 9 }, 5, 1u]), Outside),
    (new("put", [new byte[] { 9, 9, 9, 9, 9 }, 6, 1u]), Outside), (new("put", [new byte[] { 9, 9, 9, 9, 9 }, -1, 1u]), Outside),
    (new("kept", [new byte[] { 9, 9, 9, 9, 9 }, 1, 0x04030201u]), "1 | [9,1,2,3,4]"), (new("kept", [new byte[] { 9, 9, 9, 9, 9 }, 2, 1u]), "0 | [9,9,9,9,9]"),
    (new("get", [new byte[] { 1, 2, 3, 4 }, 0]), "16909060 | [1,2,3,4]"), (new("get", [new byte[] { 1, 2, 3, 4 }, 1]), Outside),
    (new("get", [new byte[] { 1, 2, 3, 4 }, int.MinValue]), Outside), (new("get", [Array.Empty<byte>(), 0]), Outside),
    (new("before", [new byte[] { 1, 2, 3, 4 }]), Outside)
  ];

}
