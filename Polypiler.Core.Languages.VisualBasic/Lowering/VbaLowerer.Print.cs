using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// <c>Debug.Print</c> and its output list, as [MS-VBAL] §5.4.5.8 states it (#1810): expressions,
/// <c>Spc(n)</c> and <c>Tab[(n)]</c>, separated by <c>;</c>, which writes nothing, by <c>,</c>, which
/// advances to the next print zone, or by nothing, which acts as <c>;</c>. The line ends unless the
/// list ends with a separator. The text of a line is built as the items come and written once: a
/// closed line as <see cref="IrWriteLine"/>, an open one with the host's write without a line
/// terminator (ADR 0010), whose column the next <c>Print</c> starts from. Only a module that leaves a
/// line open carries that column, so every other one needs no host.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>
  /// The width of a print zone, which a comma advances to, also from the start of one: 14 columns.
  /// Spec-derived (MS-VBAL §5.4.5.8); no oracle observes it.
  /// </summary>
  private const int PrintZoneWidth = 14;

  /// <summary>
  /// The output strings of the items, MS-VBAL §5.4.5.8: <c>Null</c> is the word, <c>Empty</c> nothing,
  /// a <c>Boolean</c> and a <c>Date</c> their text, and a number other than a <c>Date</c> its text after a
  /// sign slot - a space where it is not negative, its <c>-</c> where it is - and before a space. The
  /// sign slot is spec-derived, as VBA writes it (<c>-5 </c>, <c> 5 </c>); no oracle observes it.
  /// </summary>
  private const string PrintHelperSource = """
    Private Function PlyPrintItem(ByVal t As Integer, ByVal s As String) As String
        If t = 1 Then
            PlyPrintItem = "Null"
        ElseIf (t >= 2 And t <= 6) Or t = 17 Then
            If PlyIrCodeUnit(s, 0) = 45 Then
                PlyPrintItem = s & " "
            Else
                PlyPrintItem = " " & s & " "
            End If
        Else
            PlyPrintItem = s
        End If
    End Function

    Private Function PlyPrintVar(ByVal v As Variant) As String
        Dim t As Integer
        t = PlyIrVarType(v)
        If t > 1 Then
            PlyPrintVar = PlyPrintItem(t, PlyVarText(v))
        Else
            PlyPrintVar = PlyPrintItem(t, "")
        End If
    End Function

    Private Function PlyPrintVarC(ByVal v As Variant) As String
        Dim t As Integer
        t = PlyIrVarType(v)
        If t > 1 Then
            PlyPrintVarC = PlyPrintItem(t, PlyVarTextC(v))
        Else
            PlyPrintVarC = PlyPrintItem(t, "")
        End If
    End Function
    """;

  /// <summary>The column of the line a <c>Print</c> left open, 0 at the start of a line; made where one leaves a line open.</summary>
  private IrGlobal? _printColumn;

  /// <summary>Makes the column of an open line where a <c>Debug.Print</c> of the module ends with a separator.</summary>
  private void PreparePrint(IEnumerable<VbaStatement> statements) {
    if (statements.OfType<VbaCallStatement>().Any(call => IsDebugPrint(call.Target) && call.Arguments is [.., VbaPrintSeparator]))
      this._printColumn = new IrGlobal("PrintColumn", IrType.I32, I32(0));
  }

  /// <summary>The globals of <c>Debug.Print</c> the module uses.</summary>
  private IEnumerable<IrGlobal> PrintGlobals() => this._printColumn is { } column ? [column] : [];

  private static bool IsDebugPrint(VbaExpr target)
    => target is VbaMember { Target: VbaName { Name: var owner }, Name: var member }
      && string.Equals(owner, "Debug", StringComparison.OrdinalIgnoreCase) && string.Equals(member, "Print", StringComparison.OrdinalIgnoreCase);

  private static bool IsNamed(VbaExpr expression, string name) => expression is VbaName { Name: var named } && string.Equals(named, name, StringComparison.OrdinalIgnoreCase);

  /// <summary>
  /// The statements of <c>Debug.Print</c>: the text and its column in two locals, each item appended
  /// in order, then the line written. They go to the pending statements, after those of each item's
  /// value, so that the items are evaluated in their order.
  /// </summary>
  private IEnumerable<IrStmt> Print(IReadOnlyList<VbaExpr> items, int line) {
    var text = this.Temporary(IrType.String, new IrStrConst(""));
    var column = this.Temporary(IrType.I32, this._printColumn is { } open ? new IrGlobalRef(open) : I32(0));

    void Append(IrExpr piece) {
      var held = this.Temporary(IrType.String, piece);
      this._pending.Add(new IrAssign(text, new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [new IrLocalRef(text), new IrLocalRef(held)])));
      this._pending.Add(new IrAssign(column, new IrBinary(IrBinaryOp.Add, new IrLocalRef(column), new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [new IrLocalRef(held)]))));
    }

    IrExpr Spaces(IrExpr count) => this.HelperCall("PlyRepeat", count, new IrStrConst(" "));

    // A comma, and Tab without its column: the spaces up to the next zone, a whole zone at the start of one.
    void Zone()
      => Append(Spaces(new IrBinary(IrBinaryOp.Subtract, I32(PrintZoneWidth), new IrBinary(IrBinaryOp.Remainder, new IrLocalRef(column), I32(PrintZoneWidth)))));

    // Tab(n): the column n, counted from 1 (below 1 as 1); a line already past it is written and the next one starts.
    void Tab(VbaExpr at) {
      var target = this.Temporary(IrType.I32, new IrBinary(IrBinaryOp.Subtract,
        new IrIntrinsic(IrIntrinsicOp.Max, IrType.I32, [this.Coerce(this.Expression(at), VbaType.Long, line), I32(1)]), I32(1)));
      this._pending.Add(new IrIf(new IrBinary(IrBinaryOp.Greater, new IrLocalRef(column), new IrLocalRef(target)), new IrBlock([
        new IrWriteLine(new IrLocalRef(text)),
        new IrAssign(text, new IrStrConst("")),
        new IrAssign(column, I32(0))
      ]), null));
      Append(Spaces(new IrBinary(IrBinaryOp.Subtract, new IrLocalRef(target), new IrLocalRef(column))));
    }

    foreach (var item in items) {
      switch (item) {
        case VbaPrintSeparator { Zone: false }:
          break;
        case VbaPrintSeparator:
          Zone();
          break;
        case VbaName when IsNamed(item, "Tab") && this.Lookup("Tab") is null:
          Zone();
          break;
        case VbaCall { Target: var called, Arguments: [var at] } when IsNamed(called, "Tab") && !this._procedures.ContainsKey("Tab"):
          Tab(at);
          break;
        case VbaCall { Target: var called, Arguments: [var count] } when IsNamed(called, "Spc") && !this._procedures.ContainsKey("Spc"):
          Append(Spaces(new IrIntrinsic(IrIntrinsicOp.Max, IrType.I32, [this.Coerce(this.Expression(count), VbaType.Long, line), I32(0)])));
          break;
        default:
          Append(this.PrintText(this.Expression(item), line));
          break;
      }
    }

    if (items is [.., VbaPrintSeparator]) {
      this._pending.Add(new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, new IrLocalRef(text))));
      this._pending.Add(new IrGlobalAssign(this._printColumn!, new IrLocalRef(column)));
    } else {
      this._pending.Add(new IrWriteLine(new IrLocalRef(text)));
      if (this._printColumn is { } reset)
        this._pending.Add(new IrGlobalAssign(reset, I32(0)));
    }

    return [];
  }

  /// <summary>The output string of an item: a number with its sign slot and a space after it, a <c>Variant</c> by its kind at run time.</summary>
  private IrExpr PrintText(VbaValue value, int line) {
    if (value.Type.IsVariant)
      return this.HelperCall((value.Tags & (VbaTags.Currency | VbaTags.Date)) != VbaTags.None ? "PlyPrintVarC" : "PlyPrintVar", this.Coerce(value, VbaType.Variant, line));
    var text = this.Text(value, line);
    return value.Type.IsNumeric && value.Type.Kind is not (VbaKind.Date or VbaKind.Boolean) ? this.HelperCall("PlyPrintItem", I16(2), text) : text;
  }

}
