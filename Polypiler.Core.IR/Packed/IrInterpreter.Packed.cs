using System;

namespace Polypiler.Core.IR;

public static partial class IrInterpreter {

  /// <summary>The value of a packed record (#377): one <see cref="Record"/> field per storage unit, every unit 0.</summary>
  private static Record PackedDefault(IrStructType type) {
    var packing = type.Packing!;
    var units = new object[packing.Units];
    Array.Fill(units, Constant(packing.Unit, 0));
    return new(units);
  }

  /// <summary>The bit field <paramref name="width"/> bits from the least significant bit <paramref name="offset"/> of a unit, as a value of a type: sign-extended for a signed type.</summary>
  private static long PackedField(IrType type, long unit, int offset, int width) {
    var field = (long)(((ulong)unit >> offset) & (width == 64 ? ulong.MaxValue : (1UL << width) - 1));
    if (type.IsSigned && width < 64 && ((field >> (width - 1)) & 1) == 1)
      field -= 1L << width;

    return IrOperators.Wrap(type, field);
  }

  /// <summary>A unit with the field replaced by the lowest <paramref name="width"/> bits of a value, every other bit kept.</summary>
  private static long PackedUnit(IrType unitType, long unit, long value, int offset, int width) {
    var mask = (width == 64 ? ulong.MaxValue : (1UL << width) - 1) << offset;
    return IrOperators.Wrap(unitType, (long)(((ulong)unit & ~mask) | (((ulong)value << offset) & mask)));
  }

  /// <summary>A field of a packed record read from its unit.</summary>
  private static object PackedFieldOf(Record record, IrField field, IrType owner) {
    var packing = owner.StructType!.Packing!;
    var placement = packing.Placements[Position(field, owner)];
    return PackedField(field.Type, (long)record.Fields[placement.Unit], packing.LsbOffset(placement), placement.Width);
  }

  /// <summary>A store to a field of a packed record: its bits of its unit, the lowest bits of the value (<c>fit=wrap</c>).</summary>
  private static void PackedFieldStore(Record record, IrField field, IrType owner, object value) {
    var packing = owner.StructType!.Packing!;
    var placement = packing.Placements[Position(field, owner)];
    record.Fields[placement.Unit] = PackedUnit(packing.Unit, (long)record.Fields[placement.Unit], (long)value, packing.LsbOffset(placement), placement.Width);
  }

  private sealed partial class Machine {

    /// <summary>A packed load or store through a pointer to a storage unit (#377); <c>docs/reference/packed-bit-fields.md</c>.</summary>
    private object? Packed(IrIntrinsic intrinsic, Frame frame) {
      var arguments = Array.ConvertAll([.. intrinsic.Arguments], argument => this.Evaluate(argument, frame));
      var pointer = AsPointer(arguments[0]);
      var unitType = intrinsic.Arguments[0].Type.Element!.Representation;
      if (intrinsic.Op == IrIntrinsicOp.PackedLoad)
        return PackedField(intrinsic.Type, (long)Reached(pointer, unitType).Get(0), (int)(long)arguments[1], (int)(long)arguments[2]);

      var (value, offset, width) = ((long)arguments[1], (int)(long)arguments[2], (int)(long)arguments[3]);
      if (intrinsic.Op == IrIntrinsicOp.PackedStoreChecked && !IrPackedFields.Fits(intrinsic.Arguments[1].Type, value, width))
        throw new IrTrapException(IrTrap.IntegerOverflow);

      var unit = Reached(pointer, unitType);
      unit.Set(0, PackedUnit(unitType, (long)unit.Get(0), value, offset, width));
      return null;
    }

  }

}
