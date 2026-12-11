using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>From which end of its storage unit a bit field counts its offset (#377).</summary>
public enum IrBitOrder {

  /// <summary>Offset 0 is the least significant bit of the unit, as C bit fields lie on System V little-endian targets.</summary>
  Lsb0,

  /// <summary>Offset 0 is the most significant bit of the unit, as register maps and network headers number their bits.</summary>
  Msb0

}

/// <summary>Where a bit field lies: the storage unit, counted from 0, the offset of its first bit in the unit's bit order, and its width.</summary>
/// <param name="Unit">The storage unit.</param>
/// <param name="Offset">The offset in the unit, in <see cref="IrPacking.Order"/>.</param>
/// <param name="Width">The bits of the field.</param>
public sealed record IrBitPlacement(int Unit, int Offset, int Width);

/// <summary>
/// What makes a struct a record of packed bit fields (#377): its fields are integers of a few bits each, held
/// in storage units of one unsigned type. A field reads its bits from its unit, sign-extended for a signed field;
/// a store changes its own bits and no other of the unit.
/// </summary>
/// <param name="Unit">The type of every storage unit: <c>u8</c>, <c>u16</c>, <c>u32</c> or <c>u64</c>.</param>
/// <param name="Order">From which end of its unit a field counts its offset.</param>
/// <param name="Placements">Per field, in field order: where it lies.</param>
public sealed record IrPacking(IrType Unit, IrBitOrder Order, IReadOnlyList<IrBitPlacement> Placements) {

  /// <summary>Whether two packings state the same.</summary>
  /// <param name="other">The other packing.</param>
  /// <returns><see langword="true"/> for the same unit, order and placements.</returns>
  public bool Equals(IrPacking? other)
    => other is not null && this.Unit == other.Unit && this.Order == other.Order && this.Placements.SequenceEqual(other.Placements);

  /// <inheritdoc/>
  public override int GetHashCode() => HashCode.Combine(this.Unit, this.Order, this.Placements.Count);

  /// <summary>The number of storage units the fields use: one past the highest unit any field names.</summary>
  public int Units => this.Placements.Select(placement => placement.Unit + 1).DefaultIfEmpty(0).Max();

  /// <summary>The offset of a placement from the least significant bit of its unit, whatever the order.</summary>
  /// <param name="placement">The placement.</param>
  /// <returns>The offset as <see cref="IrIntrinsicOp.ExtractBits"/> and <see cref="IrIntrinsicOp.PackedLoad"/> take it.</returns>
  public int LsbOffset(IrBitPlacement placement)
    => this.Order == IrBitOrder.Lsb0 ? placement.Offset : this.Unit.Bits - placement.Offset - placement.Width;

}

/// <summary>
/// The rules of packed bit fields (#377), for the verifier, the interpreter, the frontends and every backend:
/// <c>docs/reference/packed-bit-fields.md</c>.
/// </summary>
public static class IrPackedFields {

  /// <summary>The memory operations of #377; the value-level ones are <see cref="IrIntrinsicOp.ExtractBits"/>, <see cref="IrIntrinsicOp.ExtractBitsSigned"/> and <see cref="IrIntrinsicOp.InsertBits"/>.</summary>
  public static IReadOnlyList<IrIntrinsicOp> Operations { get; } = [IrIntrinsicOp.PackedLoad, IrIntrinsicOp.PackedStore, IrIntrinsicOp.PackedStoreChecked];

  /// <summary>Whether a type is a storage unit: an unsigned integer of 8, 16, 32 or 64 bits without a logical tag.</summary>
  /// <param name="type">The type.</param>
  /// <returns><see langword="true"/> for <c>u8</c>, <c>u16</c>, <c>u32</c> and <c>u64</c>.</returns>
  public static bool IsUnit(IrType type) => type == IrType.U8 || type == IrType.U16 || type == IrType.U32 || type == IrType.U64;

  /// <summary>Whether a type is a record of packed bit fields.</summary>
  /// <param name="type">The type.</param>
  /// <returns><see langword="true"/> for a struct with an <see cref="IrStructType.Packing"/>.</returns>
  public static bool IsPacked(IrType type) => type.StructType?.Packing is not null;

  /// <summary>Whether a function uses a packed record or a packed memory operation, which a backend without a form of them refuses.</summary>
  /// <param name="function">The function.</param>
  /// <returns><see langword="true"/> when it does.</returns>
  public static bool Uses(IrFunction function)
    => IrTree.Nodes(function.Body).Any(node => node is IrIntrinsic intrinsic && Operations.Contains(intrinsic.Op) || IsPacked(node.Type))
      || function.Parameters.Concat(function.Locals).Any(local => IsPacked(local.Type)) || IsPacked(function.ReturnType);

  /// <summary>The names of the functions of a module that <see cref="Uses"/> names, then the packed records it declares.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The names, empty when the module has nothing of #377.</returns>
  public static IReadOnlyList<string> Of(IrModule module)
    => [.. module.Functions.Where(Uses).Select(function => function.Name), .. module.Types.OfType<IrStructType>().Where(type => type.Packing is not null).Select(type => type.Name)];

  /// <summary>
  /// The placements C gives bit fields of one declared unit type on System V targets (System V AMD64 ABI
  /// 3.1.2, <c>spec/ir/packed-c.yaml</c>): in declaration order from the least significant bit, a field that
  /// does not fit the rest of the current unit starts the next one, and a field of width 0 closes the unit.
  /// </summary>
  /// <param name="unit">The declared type of the fields, a storage unit.</param>
  /// <param name="widths">The widths in declaration order, 0 for an unnamed field that closes the unit.</param>
  /// <returns>The placements of the fields of a width above 0, in <see cref="IrBitOrder.Lsb0"/>.</returns>
  /// <exception cref="ArgumentException">A width is negative or wider than the unit.</exception>
  public static IReadOnlyList<IrBitPlacement> LayOutC(IrType unit, IEnumerable<int> widths) {
    ArgumentNullException.ThrowIfNull(unit);
    ArgumentNullException.ThrowIfNull(widths);
    var placements = new List<IrBitPlacement>();
    var (index, offset) = (0, 0);
    foreach (var width in widths) {
      if (width < 0 || width > unit.Bits)
        throw new ArgumentException($"A bit field of {width} bits does not fit a unit of {unit.Bits}.", nameof(widths));

      if (width == 0) {
        (index, offset) = offset == 0 ? (index, 0) : (index + 1, 0);
        continue;
      }

      if (offset + width > unit.Bits)
        (index, offset) = (index + 1, 0);

      placements.Add(new IrBitPlacement(index, offset, width));
      offset += width;
    }

    return placements;
  }

  /// <summary>Whether a value of a field's type fits its width: within 0 to 2^w-1 unsigned, -2^(w-1) to 2^(w-1)-1 signed.</summary>
  /// <param name="type">The type of the value, an integer type.</param>
  /// <param name="value">The value as the interpreter carries it.</param>
  /// <param name="width">The width of the field, 1 to 64.</param>
  /// <returns><see langword="true"/> when the field holds the value exactly.</returns>
  public static bool Fits(IrType type, long value, int width) {
    if (width >= 64)
      return true;

    if (!type.IsSigned)
      return type.Bits == 64 ? (ulong)value < (1UL << width) : value >= 0 && value < (1L << width);

    var half = 1L << (width - 1);
    return value >= -half && value < half;
  }

  /// <summary>The typing rules of the memory operations; <see langword="null"/> for another operation.</summary>
  internal static bool? Accepts(IrIntrinsicOp op, IrType result, IReadOnlyList<IrType> arguments) => op switch {
    IrIntrinsicOp.PackedLoad => result.IsInteger && result.Logical is null && arguments is [{ IsPointer: true } pointer, var offset, var width]
      && IsUnit(pointer.Element!.Representation) && offset == IrType.I32 && width == IrType.I32,
    IrIntrinsicOp.PackedStore or IrIntrinsicOp.PackedStoreChecked => result == IrType.Void
      && arguments is [{ IsPointer: true } pointer, { IsInteger: true } value, var offset, var width]
      && IsUnit(pointer.Element!.Representation) && value.Logical is null && offset == IrType.I32 && width == IrType.I32,
    _ => null
  };

}
