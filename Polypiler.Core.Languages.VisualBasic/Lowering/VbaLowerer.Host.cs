using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// The object the Windows Script Host gives a script, <c>WScript</c>, in a procedure as at the top of
/// the script, <c>Option Explicit</c> or not (#1769). <c>WScript.Echo</c> writes its arguments to
/// standard output, one space between two, as the host converts them: <c>Null</c> as <c>null</c>, a
/// <c>Boolean</c> as <c>-1</c> or <c>0</c> (the conversion to text without its words), every other
/// value as <c>CStr</c> writes it. The host's other members are refused.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>Whether a name is the host's object: <c>WScript</c> in a script, where no variable of that name hides it.</summary>
  private bool IsHost(string name)
    => this.Script && string.Equals(name, "WScript", StringComparison.OrdinalIgnoreCase) && this.Lookup(name) is null && !this._localConstants.ContainsKey(name) && !this._constants.ContainsKey(name);

  /// <summary><c>WScript.Echo</c>: the text of each argument, one space between two, as one line.</summary>
  private IrWriteLine Echo(IReadOnlyList<VbaExpr> arguments, int line) {
    var parts = arguments.Select(argument => this.Echoed(this.LetValue(this.Expression(argument)), line)).ToList();
    if (parts.Count == 0)
      return new IrWriteLine(new IrStrConst(""));
    var text = parts.Skip(1).Aggregate(parts[0], (joined, part) => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [joined, new IrStrConst(" "), part]));
    return new IrWriteLine(text);
  }

  /// <summary>The text the host writes a value as.</summary>
  private IrExpr Echoed(VbaValue value, int line) {
    if (value.Type.Kind == VbaKind.Boolean && !value.Type.IsVariant)
      return new IrConditional(value.Expr, new IrStrConst("-1"), new IrStrConst("0"));
    if (!value.Type.IsVariant)
      return this.Text(value, line);

    var held = new IrLocalRef(this.Temporary(IrType.Variant, value.Expr));
    IrExpr Is(IrVariantTag tag) => new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(held), I32((int)tag));
    var text = this.HelperCall((value.Tags & VbaTags.Currency) != VbaTags.None ? "PlyVarTextC" : "PlyVarText", held);
    if ((value.Tags & VbaTags.Boolean) != VbaTags.None)
      text = new IrConditional(Is(IrVariantTag.Bool), new IrConditional(new IrVariantValue(held, IrVariantTag.Bool) { IsTested = true }, new IrStrConst("-1"), new IrStrConst("0")), text);
    if ((value.Tags & VbaTags.Null) != VbaTags.None)
      text = new IrConditional(Is(IrVariantTag.Null), new IrStrConst("null"), text);
    return text;
  }

}
