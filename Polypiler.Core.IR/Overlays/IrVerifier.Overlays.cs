using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

public static partial class IrVerifier {

  /// <summary><c>PLY0159</c>: a bit cast between two types of different storage widths.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor BitCastWidths = new("PLY0159", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "{0}", "ir.overlay.width");

  /// <summary><c>PLY0160</c>: a field of an overlay union larger than the size the union states.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor OverlayExceeds = new("PLY0160", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "{0}", "ir.overlay.bounds");

  /// <summary>
  /// <c>PLY0161</c>: a read of bytes as a type not every pattern of which is a value, without the validated form;
  /// or, under <see cref="IrAliasing.StrictC"/>, a read or write through a pointer cast from an incompatible type.
  /// </summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor OverlayRefused = new("PLY0161", DiagnosticSeverity.Error, ExitCode.InvalidSource,
    "{0}", "ir.overlay.read");

  /// <summary>
  /// The rules of #375 (<c>docs/reference/overlays.md</c>): a bit cast keeps the width and reaches a type with invalid
  /// patterns only in its validated form; an overlay union holds numbers and arrays of a fixed count of numbers, all
  /// within its size, is made by its default alone, and no field reads bytes as a truth value, a BCD byte or a pointer;
  /// under <c>aliasing(strict-c)</c> no load or store goes through a pointer cast from an incompatible type.
  /// </summary>
  private static void Overlays(IrModule module, List<Diagnostic> diagnostics) {
    foreach (var union in module.Types.OfType<IrStructType>().Where(type => type.Overlay is not null))
      OverlayDeclaration(union, diagnostics);

    foreach (var function in module.Functions) {
      foreach (var node in IrTree.Nodes(function.Body)) {
        switch (node) {
          case IrIntrinsic { Op: IrIntrinsicOp.BitCast or IrIntrinsicOp.BitCastValidated, Arguments: [var operand] } cast
              when IrOverlays.IsBits(operand.Type) && IrOverlays.IsBits(cast.Type): {
            var (from, to) = (IrOverlays.StorageBits(operand.Type), IrOverlays.StorageBits(cast.Type));
            if (from != to)
              diagnostics.Add(BitCastWidths.At($"'{cast.Op}' from {operand.Type} ({from} bits) to {cast.Type} ({to} bits): widths differ"));
            else if (cast.Op == IrIntrinsicOp.BitCast && IrOverlays.HasInvalidPatterns(cast.Type))
              diagnostics.Add(OverlayRefused.At(Unvalidated(cast.Op.ToString(), cast.Type)));
            break;
          }
          case IrStructNew creation when IrOverlays.IsOverlay(creation.Type):
            diagnostics.Add(Error(function.Name, $"the overlay union {creation.Type} is made by its default and written field by field"));
            break;
          case IrIntrinsic { Op: IrIntrinsicOp.PointerLoad or IrIntrinsicOp.PointerStore } access when module.Aliasing == IrAliasing.StrictC
              && access.Arguments[0] is IrIntrinsic { Op: IrIntrinsicOp.PointerCast or IrIntrinsicOp.PointerReinterpret, Arguments: [{ Type.Element: { } stored }] } cast
              && !IrOverlays.Compatible(stored, cast.Type.Element!):
            diagnostics.Add(OverlayRefused.At($"overlay read of {stored} through {cast.Type.Element} is not allowed under aliasing(strict-c)"));
            break;
        }
      }
    }
  }

  /// <summary>The message of a read as a type with invalid patterns that does not check them.</summary>
  private static string Unvalidated(string what, IrType type) => $"'{what}' to {type} needs [validate …]: not every bit pattern is a {type}";

  private static void OverlayDeclaration(IrStructType union, List<Diagnostic> diagnostics) {
    var overlay = union.Overlay!;
    if (overlay.Counts.Count != union.Fields.Count || overlay.Size < 0) {
      diagnostics.Add(Error(union.Name, $"the overlay union states {overlay.Counts.Count} counts and the size {overlay.Size} for {union.Fields.Count} fields"));
      return;
    }

    var size = IrOverlays.SizeOf(union);
    for (var index = 0; index < union.Fields.Count; ++index) {
      var (field, count) = (union.Fields[index], overlay.Counts[index]);
      var held = count == 0 ? field.Type.IsPointer || IrOverlays.IsBits(field.Type) : count > 0 && field.Type.IsArray && field.Type.Element!.IsNumeric;
      if (!held) {
        diagnostics.Add(Error(union.Name, $"the field '{field.Name}' of the overlay union has the type {field.Type} and the count {count}"));
        continue;
      }

      if (field.Type.IsPointer || IrOverlays.HasInvalidPatterns(field.Type)) {
        diagnostics.Add(OverlayRefused.At(Unvalidated($"{union.Name}.{field.Name}", field.Type)));
        continue;
      }

      var bytes = IrOverlays.FieldBytes(field, count);
      if (bytes > size)
        diagnostics.Add(OverlayExceeds.At($"overlay of {(count == 0 ? field.Type.ToString() : $"{field.Type.Element}[{count}]")} at offset 0 exceeds the {size} bytes of '{union.Name}'"));
    }
  }

}
