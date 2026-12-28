using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// <c>PRINT</c>: a number as <c>STR$</c> writes it and a space after it, a string as it is, the line
/// ended unless the last item is a separator. A program that never moves to a print zone or a <c>TAB</c>
/// writes each <c>PRINT</c> as one string; one that does keeps the column in a global and writes through
/// the helpers that move it.
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>The end of a line <c>PRINT #</c> and <c>WRITE #</c> write: a carriage return and a line feed, as PowerBASIC 3.50 PBC.EXE writes it (#4080).</summary>
  private const string FileLineEnd = "\r\n";

  /// <summary>Whether the program uses the column: a comma between the items of a <c>PRINT</c>, <c>TAB</c> or <c>SPC</c>.</summary>
  private bool _tracksColumn;

  private static bool UsesColumn(PbPrint print)
    => print.Items.Any(item => item is PbPrintSeparator { Zone: true } || item is PbPrintValue { Value: PbCall { Target: PbName { Name: var name } } } && IsColumnFunction(name));

  private static bool IsColumnFunction(string name) => name.Equals("TAB", StringComparison.OrdinalIgnoreCase) || name.Equals("SPC", StringComparison.OrdinalIgnoreCase);

  private void Print(PbPrint print, List<IrStmt> into) {
    if (print.Using is { } format) {
      this.PrintUsing(print, format, into);
      return;
    }

    var pieces = new List<IrExpr>();
    var output = new List<IrStmt>();
    // PRINT # writes through the helpers of the file, which keep its column always.
    PbValue? file = print.File is { } number ? this.FileNumber(number) : null;

    void Flush() {
      if (pieces.Count == 0)
        return;
      // what the pieces evaluated first comes before their write
      output.AddRange(this.TakePending());
      var text = new PbValue(pieces.Aggregate(Concat), PbType.String);
      pieces.Clear();
      output.Add(file is { } target ? new IrExprStmt(this.CallHelper("PlyFOut", target, text).Expr)
        : this._tracksColumn ? new IrExprStmt(this.CallHelper("PlyOut", text).Expr) : new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, text.Expr)));
    }

    void Helper(string name, params PbValue[] arguments) {
      Flush();
      output.Add(new IrExprStmt(this.CallHelper(file is null ? name : "PlyF" + name[3..], file is { } target ? [target, .. arguments] : arguments).Expr));
    }

    foreach (var item in print.Items) {
      switch (item) {
        case PbPrintSeparator { Zone: true }:
          Helper("PlyZone");
          break;
        case PbPrintSeparator:
          break;
        case PbPrintValue { Value: PbCall { Target: PbName { Name: var name }, Arguments: [var argument] } } when IsColumnFunction(name):
          if (name.Equals("TAB", StringComparison.OrdinalIgnoreCase))
            Helper("PlyTab", new PbValue(this.Index(argument), PbType.Long));
          else
            pieces.Add(Intrinsic(IrIntrinsicOp.StrRepeat, IrType.String, new IrStrConst(" "), Clamped(this.Index(argument))));
          break;
        case PbPrintValue value:
          // POS and CSRLIN read the cursor the items before them moved, and the items before one that may
          // raise an error are written before it: PowerBASIC 3.50 prints an item at a time (#4104).
          if (Descendants(value.Value).Any(ReadsCursor) || this.MayRaise(value.Value))
            Flush();
          pieces.Add(this.PrintText(this.Expression(value.Value)));
          break;
      }
    }

    if (print.Items.Count == 0 || print.Items[^1] is not PbPrintSeparator) {
      if (this._tracksColumn && file is null) {
        Helper("PlyLine");
      } else {
        pieces.Add(new IrStrConst(file is null ? "\n" : FileLineEnd));
      }
    }

    Flush();
    into.AddRange(this.TakePending());
    into.AddRange(output);
  }

  /// <summary>
  /// Whether a <c>PRINT</c> item may raise a run-time error: anything but a literal and a variable, so a call,
  /// an element, a function, a pointer or an operation.
  /// </summary>
  private bool MayRaise(PbExpr value) => value switch {
    PbInteger or PbFloat or PbString => false,
    PbName name => !this.IsVariable(name),
    _ => true,
  };

  /// <summary>The text <c>PRINT</c> writes of a value: a number with the space after it.</summary>
  private IrExpr PrintText(PbValue value) {
    if (value.Type.IsString)
      return value.Expr;
    return Concat(this.NumberText(value).Expr, new IrStrConst(" "));
  }

}
