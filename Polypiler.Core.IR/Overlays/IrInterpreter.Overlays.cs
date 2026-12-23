using System;
using System.Text;

namespace Polypiler.Core.IR;

public static partial class IrInterpreter {

  /// <summary>
  /// The value of an overlay union (#375): one <see cref="Record"/> field holding its bytes as a string of
  /// <c>char</c>s from 0 to 255, so that copying the record copies the bytes and two equal unions compare equal.
  /// </summary>
  private static Record OverlayDefault(IrStructType type) => new([new string('\0', IrOverlays.SizeOf(type))]);

  /// <summary>A field of an overlay union read from its bytes: a number, or a new array of the field's count.</summary>
  private static object OverlayField(Record union, IrField field, IrType owner) {
    var type = owner.StructType!;
    var count = type.Overlay!.Counts[Position(field, owner)];
    var image = (string)union.Fields[0];
    if (count == 0)
      return FromPattern(field.Type, OverlayPattern(image, 0, IrOverlays.StorageBits(field.Type) / 8, type.Overlay.ByteOrder));

    var element = field.Type.Element!;
    var array = Array.CreateInstance(HostType(element), count);
    for (var index = 0; index < count; ++index)
      array.SetValue(External(array.GetType().GetElementType()!, FromPattern(element, OverlayPattern(image, index * element.Size, element.Size, type.Overlay.ByteOrder))), index);

    return array;
  }

  /// <summary>
  /// A store to a field of an overlay union: its bytes replace the first bytes of the union, every other byte
  /// stays. An array value of another length than the field's count traps <see cref="IrTrap.ArgumentOutOfRange"/>.
  /// </summary>
  private static void OverlayStore(Record union, IrField field, IrType owner, object value) {
    var type = owner.StructType!;
    var count = type.Overlay!.Counts[Position(field, owner)];
    var bytes = new StringBuilder((string)union.Fields[0]);
    if (count == 0) {
      Put(bytes, 0, IrOverlays.StorageBits(field.Type) / 8, ToPattern(field.Type, value), type.Overlay.ByteOrder);
    } else {
      var array = (Array)value;
      if (array.Length != count)
        throw new IrTrapException(IrTrap.ArgumentOutOfRange);

      var element = field.Type.Element!;
      for (var index = 0; index < count; ++index)
        Put(bytes, index * element.Size, element.Size, ToPattern(element, Internal(array.GetValue(index)!)), type.Overlay.ByteOrder);
    }

    union.Fields[0] = bytes.ToString();
  }

  /// <summary>The number <paramref name="size"/> bytes from an offset of an image make, in a byte order.</summary>
  private static ulong OverlayPattern(string image, int offset, int size, IrByteOrder order) {
    var pattern = 0UL;
    for (var index = 0; index < size; ++index) {
      var at = order == IrByteOrder.Little ? offset + size - 1 - index : offset + index;
      pattern = (pattern << 8) | image[at];
    }

    return pattern;
  }

  private static void Put(StringBuilder image, int offset, int size, ulong pattern, IrByteOrder order) {
    for (var index = 0; index < size; ++index) {
      var at = order == IrByteOrder.Little ? offset + index : offset + size - 1 - index;
      image[at] = (char)((pattern >> (8 * index)) & 0xFF);
    }
  }

  /// <summary>The bits of a carried value of a number type or <c>bool</c>.</summary>
  private static ulong ToPattern(IrType type, object value) => value switch {
    bool truth => truth ? 1UL : 0UL,
    float single => (uint)BitConverter.SingleToInt32Bits(single),
    double number => (ulong)BitConverter.DoubleToInt64Bits(number),
    _ => (ulong)(long)value & (IrOverlays.StorageBits(type) == 64 ? ulong.MaxValue : (1UL << IrOverlays.StorageBits(type)) - 1)
  };

  /// <summary>The carried value of a number type or <c>bool</c> with the bits.</summary>
  private static object FromPattern(IrType type, ulong pattern) => type.Kind switch {
    IrTypeKind.Bool => pattern != 0,
    // The arms are of different types; without the cast the compiler would make them all doubles.
    IrTypeKind.F32 => (object)BitConverter.Int32BitsToSingle((int)(uint)pattern),
    IrTypeKind.F64 => BitConverter.Int64BitsToDouble((long)pattern),
    _ => IrOperators.Wrap(type, (long)pattern)
  };

  private sealed partial class Machine {

    /// <summary>A bit cast or a checked reinterpretation of #375; <c>docs/reference/overlays.md</c>.</summary>
    private object Overlay(IrIntrinsic intrinsic, Frame frame) {
      var operand = this.Evaluate(intrinsic.Arguments[0], frame);
      if (intrinsic.Op == IrIntrinsicOp.PointerReinterpret) {
        var pointer = AsPointer(operand);
        var size = intrinsic.Type.Element!.Size;
        if (pointer.Region is not { } region)
          throw new IrTrapException(IrTrap.NullReference);
        if (pointer.Position % size != 0 || pointer.Offset < 0 || pointer.Offset > region.Bytes - size)
          throw new IrTrapException(IrTrap.InvalidCast);

        return pointer;
      }

      var pattern = ToPattern(intrinsic.Arguments[0].Type, operand);
      if (intrinsic.Op == IrIntrinsicOp.BitCastValidated && !IrOverlays.IsValue(intrinsic.Type, pattern))
        throw new IrTrapException(IrTrap.InvalidCast);

      return FromPattern(intrinsic.Type, pattern);
    }

  }

}
