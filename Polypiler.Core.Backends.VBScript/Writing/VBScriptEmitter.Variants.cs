using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VBScript;

public static partial class VBScriptEmitter {

  /// <summary>
  /// The dynamic type of the IR (<c>variant</c>, [variants](docs/reference/variants.md)) as VBScript's own
  /// <c>Variant</c>, which every VBScript value is: the tag is <c>VarType</c>, a value is its payload
  /// through the conversion function that gives the <c>Variant</c> that subtype. VBScript has no
  /// <c>LongLong</c> and no <c>Decimal</c> it can make, so those tags, an object's, and Polypiler's own
  /// tags beyond COM's are refused.
  /// </summary>
  private sealed partial class Writer {

    /// <summary>Whether VBScript writes a variant of a tag: the subtypes it has a conversion function of, <c>Empty</c> and <c>Null</c>.</summary>
    private static bool Written(IrVariantTag tag) => tag is IrVariantTag.Empty or IrVariantTag.Null or IrVariantTag.I16 or IrVariantTag.I32
      or IrVariantTag.F32 or IrVariantTag.F64 or IrVariantTag.Currency or IrVariantTag.Date or IrVariantTag.String or IrVariantTag.Bool or IrVariantTag.U8;

    private string RefuseTag(IrVariantTag tag) {
      this.Problems.Add(Diagnostic.Create(UnsupportedConstruct, null, $"a variant of the tag {tag}, which VBScript has no subtype of") with {
        Cause = this._currentFunction is { } f ? $"function {f.Name}" : this._module.Name
      });
      return "Empty";
    }

    /// <summary>
    /// A value of the dynamic type: <c>Empty</c>, <c>Null</c>, or the payload through the conversion
    /// function of its tag, which gives the subtype also where VBScript's own value has another (a
    /// literal 5 is an <c>Integer</c>, <c>CLng(5)</c> a <c>Long</c>); a currency from its ten
    /// thousandths, a date from its days.
    /// </summary>
    private string EmitVariantOf(IrVariantOf made, StringBuilder pre, int indent) {
      if (!Written(made.Tag))
        return this.RefuseTag(made.Tag);

      switch (made.Tag) {
        case IrVariantTag.Empty:
          return "Empty";
        case IrVariantTag.Null:
          return "Null";
      }

      var value = this.EmitExpr(made.Value!, pre, indent);
      return made.Tag switch {
        IrVariantTag.Currency => $"CCur(CDbl({value}) / 10000)",
        IrVariantTag.Date => $"CDate({value})",
        IrVariantTag.String => $"CStr({value})",
        _ => $"{Conversion(made.Tag)}({value})"
      };
    }

    /// <summary>The payload of a variant of a tag; where the frontend has not tested the tag, a test that throws the invalid cast for another one first.</summary>
    private string EmitVariantValue(IrVariantValue value, StringBuilder pre, int indent) {
      if (!Written(value.Tag) || value.Tag is IrVariantTag.Empty or IrVariantTag.Null)
        return this.RefuseTag(value.Tag);

      var variant = this.EmitExpr(value.Value, pre, indent);
      if (!value.IsTested) {
        var held = this.NewTemp("ply_v");
        var pad = Indent(indent);
        pre.Append(pad).Append(held).Append(" = ").Append(variant).Append('\n');
        pre.Append(pad).Append("If VarType(").Append(held).Append(") <> ").Append((int)value.Tag)
          .Append(" Then Err.Raise vbObjectError + 1006, \"InvalidCastException\", \"Specified cast is not valid.\"\n");
        variant = held;
      }

      return value.Tag switch {
        // The ten thousandths of a currency, an integer the Double holds exactly.
        IrVariantTag.Currency => $"Round(CDbl({variant}) * 10000)",
        IrVariantTag.Date => $"CDbl({variant})",
        _ => $"{Conversion(value.Tag)}({variant})"
      };
    }

    /// <summary>The conversion function that gives a value the subtype of a tag.</summary>
    private static string Conversion(IrVariantTag tag) => tag switch {
      IrVariantTag.I16 => "CInt",
      IrVariantTag.I32 => "CLng",
      IrVariantTag.F32 => "CSng",
      IrVariantTag.F64 => "CDbl",
      IrVariantTag.Bool => "CBool",
      IrVariantTag.U8 => "CByte",
      _ => "CStr"
    };

  }

}
