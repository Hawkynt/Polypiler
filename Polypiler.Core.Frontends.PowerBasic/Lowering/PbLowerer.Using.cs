using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// <c>PRINT USING</c>, <c>PRINT #n, USING</c> and <c>USING$</c>: the format given to the helpers of
/// <see cref="PbUsingHelpers"/>, then each value in turn - a string through <c>PlyUsingStr$</c>, a number
/// through <c>PlyUsingNum$</c> - and the text after the last, into a temporary before the statement, so
/// that two formats in one statement do not share the helpers' position. The separators between the
/// values only separate them; one after the last keeps the line open, as after <c>PRINT</c>.
/// </summary>
internal sealed partial class PbLowerer {

  private void PrintUsing(PbPrint print, PbExpr format, List<IrStmt> into) {
    PbValue? file = print.File is { } number ? this.FileNumber(number) : null;
    var text = this.UsingText(format, print.Items.OfType<PbPrintValue>().Select(item => item.Value));
    var newline = print.Items.Count == 0 || print.Items[^1] is not PbPrintSeparator;
    into.AddRange(this.TakePending());
    if (file is { } target) {
      into.Add(new IrExprStmt(this.CallHelper("PlyFOut", target, new PbValue(newline ? Concat(text, new IrStrConst(FileLineEnd)) : text, PbType.String)).Expr));
    } else if (this._tracksColumn) {
      into.Add(new IrExprStmt(this.CallHelper("PlyOut", new PbValue(text, PbType.String)).Expr));
      if (newline)
        into.Add(new IrExprStmt(this.CallHelper("PlyLine").Expr));
    } else {
      into.Add(new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, newline ? Concat(text, new IrStrConst("\n")) : text)));
    }
  }

  /// <summary><c>USING$(format, values…)</c>: what <c>PRINT USING</c> writes of them, without the end of the line.</summary>
  private PbValue UsingFunction(IReadOnlyList<PbExpr> arguments, PbAt at) {
    if (arguments.Count == 0)
      throw this.Unresolved(at, "USING$ takes a format");
    return new(this.UsingText(arguments[0], arguments.Skip(1)), PbType.String);
  }

  /// <summary>
  /// The text of values in a format, made by statements before the one being lowered: the values first,
  /// each in a temporary unless it is a constant or a local, so that a <c>USING$</c> among them is done
  /// before this format is given to the helpers.
  /// </summary>
  private IrExpr UsingText(PbExpr format, IEnumerable<PbExpr> values) {
    var text = this.Text(format);
    var lowered = new List<PbValue>();
    foreach (var expression in values) {
      var value = this.Expression(expression);
      var stored = value.Type.IsString ? value.Expr : this.Converted(value, value.Type.Stored, expression.At);
      if (stored is not (IrConst or IrStrConst or IrLocalRef)) {
        var temporary = this._scope.Temporary(stored.Type);
        this._pending.Add(new IrAssign(temporary, stored));
        stored = new IrLocalRef(temporary);
      }

      lowered.Add(new(stored, value.Type));
    }

    this._pending.Add(new IrExprStmt(this.CallHelper("PlyUsingInit", text).Expr));
    var pieces = new List<IrExpr>();
    foreach (var value in lowered) {
      if (value.Type.IsString) {
        pieces.Add(this.CallHelper("PlyUsingStr", value).Expr);
      } else if (!value.Type.IsFloat) {
        pieces.Add(this.CallHelper("PlyUsingNum", value, new PbValue(new IrConst(IrType.F64, 0), PbType.Double),
          new PbValue(new IrStrConst(""), PbType.String), new PbValue(Int32(0), PbType.Long)).Expr);
      } else {
        var visual = Intrinsic(IrIntrinsicOp.FormatVisualBasic, IrType.String, value.Expr, Int32('.'));
        pieces.Add(this.CallHelper("PlyUsingNum", new PbValue(new IrConst(IrType.I64, 0), PbType.Quad), value,
          new PbValue(visual, PbType.String), new PbValue(Int32(value.Type.Kind == PbKind.Single ? 2 : 1), PbType.Long)).Expr);
      }
    }

    pieces.Add(this.CallHelper("PlyUsingEnd").Expr);
    var result = this._scope.Temporary(IrType.String);
    this._pending.Add(new IrAssign(result, pieces.Aggregate(Concat)));
    return new IrLocalRef(result);
  }

}
