using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

public static partial class IrVerifier {

  /// <summary><c>PLY0162</c>: a bit field that leaves its storage unit, or two bit fields that share bits.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor BitFieldPlacement = new("PLY0162", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "{0}", "ir.packed.placement");

  /// <summary><c>PLY0163</c>: a bit field of no bits, or of more bits than its unit or its type has.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor BitFieldWidth = new("PLY0163", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "{0}", "ir.packed.width");

  /// <summary>
  /// The rules of #377 (<c>docs/reference/packed-bit-fields.md</c>): a packed record holds integer fields in units of
  /// one unsigned type, each field within its unit and apart from every other, of 1 to the unit's bits and no more
  /// than its own type's; it is made by its default alone. A packed load or store names a constant field of its unit.
  /// </summary>
  private static void PackedFields(IrModule module, List<Diagnostic> diagnostics) {
    foreach (var record in module.Types.OfType<IrStructType>().Where(type => type.Packing is not null))
      PackedDeclaration(record, diagnostics);

    foreach (var function in module.Functions) {
      foreach (var node in IrTree.Nodes(function.Body)) {
        switch (node) {
          case IrIntrinsic { Op: IrIntrinsicOp.PackedLoad or IrIntrinsicOp.PackedStore or IrIntrinsicOp.PackedStoreChecked } access
              when access.Arguments.Count is 3 or 4 && access.Arguments[0].Type.Element is { } unit && IrPackedFields.IsUnit(unit.Representation): {
            var load = access.Op == IrIntrinsicOp.PackedLoad;
            if (access.Arguments[load ? 1 : 2] is not IrConst offset || access.Arguments[load ? 2 : 3] is not IrConst width) {
              diagnostics.Add(Error(function.Name, $"the offset and the width of '{access.Op}' are constants"));
              break;
            }

            var type = load ? access.Type : access.Arguments[1].Type;
            Placement(access.Op.ToString(), type, unit.Representation.Bits, offset.Value, width.Value, diagnostics);
            break;
          }
          case IrStructNew creation when IrPackedFields.IsPacked(creation.Type):
            diagnostics.Add(Error(function.Name, $"the packed record {creation.Type} is made by its default and written field by field"));
            break;
        }
      }
    }
  }

  /// <summary>
  /// Whether a field of a type lies within a unit: PLY0163 for a width outside 1 to the bits of its type, then
  /// PLY0162 for a field that reaches past its unit, which it would have to span another to hold.
  /// </summary>
  private static bool Placement(string name, IrType type, int unitBits, long offset, long width, List<Diagnostic> diagnostics) {
    if (width < 1 || width > type.Bits) {
      diagnostics.Add(BitFieldWidth.At($"bit field width {width} is outside 1..{type.Bits}"));
      return false;
    }

    if (offset < 0 || offset + width > unitBits) {
      diagnostics.Add(BitFieldPlacement.At($"bit field '{name}' ({width} bits at offset {offset}) does not fit its {unitBits}-bit unit"));
      return false;
    }

    return true;
  }

  private static void PackedDeclaration(IrStructType record, List<Diagnostic> diagnostics) {
    var packing = record.Packing!;
    if (packing.Placements.Count != record.Fields.Count || !IrPackedFields.IsUnit(packing.Unit) || packing.Placements.Any(placement => placement.Unit < 0)) {
      diagnostics.Add(Error(record.Name, $"the packed record states {packing.Placements.Count} placements in units of {packing.Unit} for {record.Fields.Count} fields"));
      return;
    }

    var placed = new List<(IrField Field, IrBitPlacement Placement)>();
    for (var index = 0; index < record.Fields.Count; ++index) {
      var (field, placement) = (record.Fields[index], packing.Placements[index]);
      if (!field.Type.IsInteger || field.Type.Logical is not null) {
        diagnostics.Add(Error(record.Name, $"the bit field '{field.Name}' has the type {field.Type}, not an integer"));
        continue;
      }

      if (!Placement(field.Name, field.Type, packing.Unit.Bits, placement.Offset, placement.Width, diagnostics))
        continue;

      foreach (var (other, _) in placed.Where(earlier => earlier.Placement.Unit == placement.Unit
          && earlier.Placement.Offset < placement.Offset + placement.Width && placement.Offset < earlier.Placement.Offset + earlier.Placement.Width))
        diagnostics.Add(BitFieldPlacement.At($"bit fields '{other.Name}' and '{field.Name}' overlap"));

      placed.Add((field, placement));
    }
  }

}
