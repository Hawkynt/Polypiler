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

  /// <summary>Whether the program uses the column: a comma between the items of a <c>PRINT</c>, <c>TAB</c> or <c>SPC</c>.</summary>
  private bool _tracksColumn;

  private static bool UsesColumn(PbPrint print)
    => print.Items.Any(item => item is PbPrintSeparator { Zone: true } || item is PbPrintValue { Value: PbCall { Target: PbName { Name: var name } } } && IsColumnFunction(name));

  private static bool IsColumnFunction(string name) => name.Equals("TAB", StringComparison.OrdinalIgnoreCase) || name.Equals("SPC", StringComparison.OrdinalIgnoreCase);

  private void Print(PbPrint print, List<IrStmt> into) {
    var pieces = new List<IrExpr>();
    var output = new List<IrStmt>();

    void Flush() {
      if (pieces.Count == 0)
        return;
      var text = pieces.Aggregate(Concat);
      pieces.Clear();
      output.Add(this._tracksColumn ? new IrExprStmt(this.CallHelper("PlyOut", new PbValue(text, PbType.String)).Expr) : new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, text)));
    }

    void Helper(string name, params PbValue[] arguments) {
      Flush();
      output.Add(new IrExprStmt(this.CallHelper(name, arguments).Expr));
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
          pieces.Add(this.PrintText(this.Expression(value.Value)));
          break;
      }
    }

    if (print.Items.Count == 0 || print.Items[^1] is not PbPrintSeparator) {
      if (this._tracksColumn) {
        Helper("PlyLine");
      } else {
        pieces.Add(new IrStrConst("\n"));
      }
    }

    Flush();
    into.AddRange(this.TakePending());
    into.AddRange(output);
  }

  /// <summary>The text <c>PRINT</c> writes of a value: a number with the space after it.</summary>
  private IrExpr PrintText(PbValue value) {
    if (value.Type.IsString)
      return value.Expr;
    return Concat(this.NumberText(value).Expr, new IrStrConst(" "));
  }

}
