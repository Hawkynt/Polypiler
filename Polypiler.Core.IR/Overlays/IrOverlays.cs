using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>The order in which the bytes of a number lie in memory.</summary>
public enum IrByteOrder {

  /// <summary>The lowest byte first, as the views and pointers of the IR read memory on every host.</summary>
  Little,

  /// <summary>The highest byte first.</summary>
  Big

}

/// <summary>Whether a module's source language allowed reading memory through a type other than the one stored (#375).</summary>
public enum IrAliasing {

  /// <summary>Any read of the stored bytes through any number type: C#, Rust, JavaScript, BASIC.</summary>
  Bytes,

  /// <summary>
  /// C's effective-type rule (ISO C 6.5 paragraph 7): an object is read and written only through its own type,
  /// a type that differs from it in signedness alone, or a character type.
  /// </summary>
  StrictC

}

/// <summary>
/// What makes a struct an overlay union (#375): every field starts at the first byte, so a store to one is a store
/// to the bytes every other reads. A field is a number, or an array of a fixed number of numbers that is stored in
/// the union's own bytes; reading a field reads the bytes stored last, in the union's byte order.
/// </summary>
/// <param name="ByteOrder">The order of the bytes of a multi-byte field.</param>
/// <param name="Size">The size the source states in bytes; 0 for the size of the largest field, rounded up to the largest alignment.</param>
/// <param name="Counts">Per field, in field order: 0 for a number, the number of its elements for an array.</param>
public sealed record IrOverlay(IrByteOrder ByteOrder, int Size, IReadOnlyList<int> Counts) {

  /// <summary>Whether two overlays state the same.</summary>
  /// <param name="other">The other overlay.</param>
  /// <returns><see langword="true"/> for the same byte order, size and counts.</returns>
  public bool Equals(IrOverlay? other)
    => other is not null && this.ByteOrder == other.ByteOrder && this.Size == other.Size && this.Counts.SequenceEqual(other.Counts);

  /// <inheritdoc/>
  public override int GetHashCode() => HashCode.Combine(this.ByteOrder, this.Size, this.Counts.Count);

}

/// <summary>
/// The rules of bit casts, overlay unions and checked pointer reinterpretation (#375), for the verifier, the
/// interpreter and every backend: <c>docs/reference/overlays.md</c>.
/// </summary>
public static class IrOverlays {

  /// <summary>The operations of #375.</summary>
  public static IReadOnlyList<IrIntrinsicOp> Operations { get; } = [IrIntrinsicOp.BitCast, IrIntrinsicOp.BitCastValidated, IrIntrinsicOp.PointerReinterpret];

  /// <summary>
  /// The bits a value of a type takes in storage: the width of a number, 8 for a truth value, which is one byte
  /// holding 0 or 1; 0 for any other type, which no bit cast takes.
  /// </summary>
  /// <param name="type">The type.</param>
  /// <returns>The bits.</returns>
  public static int StorageBits(IrType type) => type.Representation == IrType.Bool ? 8 : type.Size * 8;

  /// <summary>Whether a type takes part in a bit cast: a number or a truth value, of any logical tag; never a pointer.</summary>
  /// <param name="type">The type.</param>
  /// <returns><see langword="true"/> for a number or <c>bool</c>.</returns>
  public static bool IsBits(IrType type) => StorageBits(type) > 0;

  /// <summary>Whether some bit pattern of the type's width is no value of it: <c>bool</c> and a BCD byte.</summary>
  /// <param name="type">The type.</param>
  /// <returns><see langword="true"/> when a bit cast to the type has to check the pattern.</returns>
  public static bool HasInvalidPatterns(IrType type) => type.Representation == IrType.Bool || type.Logical == IrLogicalType.Bcd;

  /// <summary>Whether a pattern of a type's width is a value of it.</summary>
  /// <param name="type">The type.</param>
  /// <param name="pattern">The bits, the lowest of a <c>ulong</c>.</param>
  /// <returns><see langword="false"/> for a <c>bool</c> other than 0 and 1, and a BCD byte with a nibble above 9.</returns>
  public static bool IsValue(IrType type, ulong pattern)
    => type.Representation == IrType.Bool ? pattern <= 1
      : type.Logical != IrLogicalType.Bcd || ((pattern & 0xF) <= 9 && ((pattern >> 4) & 0xF) <= 9);

  /// <summary>Whether a node or a declaration is one of #375, which a backend without a form of it refuses.</summary>
  /// <param name="function">The function.</param>
  /// <returns><see langword="true"/> when the function uses a bit cast, a checked reinterpretation or an overlay union.</returns>
  public static bool Uses(IrFunction function)
    => IrTree.Nodes(function.Body).Any(node => node is IrIntrinsic intrinsic && Operations.Contains(intrinsic.Op) || IsOverlay(node.Type))
      || function.Parameters.Concat(function.Locals).Any(local => IsOverlay(local.Type)) || IsOverlay(function.ReturnType);

  /// <summary>The names of the functions of a module that <see cref="Uses"/> names, then the overlay unions it declares.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The names, empty when the module has nothing of #375.</returns>
  public static IReadOnlyList<string> Of(IrModule module)
    => [.. module.Functions.Where(Uses).Select(function => function.Name), .. module.Types.OfType<IrStructType>().Where(type => type.Overlay is not null).Select(type => type.Name)];

  /// <summary>Whether a type is an overlay union.</summary>
  /// <param name="type">The type.</param>
  /// <returns><see langword="true"/> for a struct with an <see cref="IrStructType.Overlay"/>.</returns>
  public static bool IsOverlay(IrType type) => type.StructType?.Overlay is not null;

  /// <summary>The bytes a field of an overlay takes: its size, times the count of an array field.</summary>
  /// <param name="field">The field.</param>
  /// <param name="count">Its count, 0 for a number.</param>
  /// <returns>The bytes.</returns>
  public static int FieldBytes(IrField field, int count) => count == 0 ? StorageBits(field.Type) / 8 : (field.Type.Element?.Size ?? 0) * count;

  /// <summary>
  /// The size of an overlay union in bytes: the size it states, or that of its largest field rounded up to the
  /// largest alignment, a field's alignment being the size of its element.
  /// </summary>
  /// <param name="type">An overlay union.</param>
  /// <returns>The size.</returns>
  public static int SizeOf(IrStructType type) {
    var overlay = type.Overlay!;
    if (overlay.Size > 0)
      return overlay.Size;

    var largest = type.Fields.Select((field, index) => FieldBytes(field, overlay.Counts[index])).DefaultIfEmpty(0).Max();
    var alignment = type.Fields.Select((field, index) => Math.Max(1, overlay.Counts[index] == 0 ? StorageBits(field.Type) / 8 : field.Type.Element?.Size ?? 1)).DefaultIfEmpty(1).Max();
    return (largest + alignment - 1) / alignment * alignment;
  }

  /// <summary>
  /// Whether the typing rules of #375 take an operation's types; <see langword="null"/> for another operation. A bit
  /// cast takes any two types of <see cref="IsBits"/>; that their widths agree, and that the destination needs the
  /// validated form, are rules of their own with their own codes (<c>PLY0159</c>, <c>PLY0161</c>).
  /// </summary>
  internal static bool? Accepts(IrIntrinsicOp op, IrType result, IReadOnlyList<IrType> arguments) => op switch {
    IrIntrinsicOp.BitCast or IrIntrinsicOp.BitCastValidated => arguments is [var operand] && IsBits(operand) && IsBits(result),
    IrIntrinsicOp.PointerReinterpret => arguments is [{ IsPointer: true }] && result.IsPointer && result.Element!.IsNumeric,
    _ => null
  };

  /// <summary>
  /// Whether two element types may read each other's bytes under <see cref="IrAliasing.StrictC"/>: the same
  /// representation, the two integers of one width, or a byte on either side.
  /// </summary>
  /// <param name="stored">The element the region holds.</param>
  /// <param name="read">The element it is read or written as.</param>
  /// <returns><see langword="true"/> when C allows the access.</returns>
  public static bool Compatible(IrType stored, IrType read)
    => stored.Representation == read.Representation || stored.Bits == 8 || read.Bits == 8
      || (stored.IsInteger && read.IsInteger && stored.Bits == read.Bits);

}
