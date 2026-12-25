using System;
using System.Collections.Generic;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// The decimal types and PowerBASIC's internal variables. A <c>FIX</c> is held in an <c>i64</c> scaled by ten
/// to the power of <c>pbvFixDigits</c>, a <c>BCD</c> as an <c>EXT</c>, and both compute as <c>EXT</c>, as
/// PB-Compiler's build holds and computes them (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e,
/// docs/QUIRKS.md and docs/DIALECTS.md; LGPL-3.0-or-later).
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>
  /// The internal variables a program reads and writes by name, with the bytes of their cell and the value they
  /// start with, from PB-Compiler's catalog (Runtime/DosRuntime.Internals.cs). The screen's describe the 80 by 25
  /// colour text screen the program's output stands for.
  /// </summary>
  private static readonly Dictionary<string, (int Size, int Initial)> _internals = new(StringComparer.OrdinalIgnoreCase) {
    ["pbvScrnCols"] = (1, 80),
    ["pbvScrnRows"] = (1, 25),
    ["pbvScrnMode"] = (1, 3),
    ["pbvScrnCard"] = (1, 0),
    ["pbvScrnAPage"] = (1, 0),
    ["pbvScrnBuff"] = (2, 0xB800),
    ["pbvCursor1"] = (2, 6),
    ["pbvCursor2"] = (2, 7),
    ["pbvDefSeg"] = (2, 0),
    ["pbvHost"] = (2, 0),
    ["pbvBinBase"] = (2, 0),
    ["pbvSwitch"] = (2, 0),
    ["pbvFixDigits"] = (1, 2),
    ["pbvRestore"] = (2, 0),
    ["pbvVTxtX1"] = (1, 1),
    ["pbvVTxtY1"] = (1, 1),
    ["pbvVTxtX2"] = (1, 80),
    ["pbvVTxtY2"] = (1, 25),
  };

  private readonly Dictionary<string, PbSlot> _internalSlots = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The global of an internal variable, made on its first use; <see langword="null"/> for a name that is none.</summary>
  private PbSlot? Internal(string name) {
    if (!_internals.TryGetValue(name, out var cell))
      return null;
    if (this._internalSlots.TryGetValue(name, out var slot))
      return slot;
    var type = cell.Size == 1 ? PbType.Byte : PbType.Word;
    slot = this.NewGlobal(name, type, new IrConst(type.Ir, cell.Initial));
    this._internalSlots[name] = slot;
    return slot;
  }

  /// <summary>The value a place holds: a <c>FIX</c> as the <c>EXT</c> it stands for.</summary>
  private PbValue Read(PbPlace place) => Decoded(new PbValue(place.Load(), place.Type), this);

  /// <summary>The value a variable holds: a <c>FIX</c> as the <c>EXT</c> it stands for.</summary>
  private PbValue Read(PbSlot slot) => Decoded(new PbValue(slot.Load(), slot.Type), this);

  /// <summary>A value as it computes: a <c>FIX</c>'s scaled integer as the <c>EXT</c> it stands for, any other as it is.</summary>
  private static PbValue Decoded(PbValue value, PbLowerer owner)
    => value.Type.Kind == PbKind.Fix ? new(owner.CallHelper("PlyFixGet", new PbValue(value.Expr, PbType.Quad)).Expr, PbType.Ext) : value;

  /// <summary>Whether an expression is a variable or an element of a <c>FIX</c>, whose value computes as an <c>EXT</c>.</summary>
  private bool IsFix(PbExpr expression) => expression is PbName or PbCall or PbMember && this.PlaceOf(expression) is { Type.Kind: PbKind.Fix };

  /// <summary>A number as a <c>FIX</c> holds it, rounded to <c>pbvFixDigits</c> fraction digits.</summary>
  private IrExpr FixOf(PbValue value) => this.CallHelper("PlyFixOf", AsFloat(value)).Expr;

}
