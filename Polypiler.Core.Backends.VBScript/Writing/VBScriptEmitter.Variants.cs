using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VBScript;

public static partial class VBScriptEmitter {

  /// <summary>
  /// The dynamic type of the IR (<c>variant</c>, [variants](docs/reference/variants.md)) as VBScript's own
  /// <c>Variant</c>, which every VBScript value is: the tag is <c>VarType</c>, a value is its payload
  /// through the conversion function that gives the <c>Variant</c> that subtype. VBScript has no
  /// <c>LongLong</c> and no <c>Decimal</c> it can make, so those tags and Polypiler's own tags beyond
  /// COM's are refused; a <c>Sequence</c> is the VBScript array itself (#1839).
  /// </summary>
  private sealed partial class Writer {

    /// <summary>Whether VBScript writes a variant of a tag: the subtypes it has a conversion function of, <c>Empty</c> and <c>Null</c>.</summary>
    private static bool Written(IrVariantTag tag) => tag is IrVariantTag.Empty or IrVariantTag.Null or IrVariantTag.I16 or IrVariantTag.I32
      or IrVariantTag.F32 or IrVariantTag.F64 or IrVariantTag.Currency or IrVariantTag.Date or IrVariantTag.String or IrVariantTag.Bool or IrVariantTag.U8
      or IrVariantTag.Object or IrVariantTag.Sequence;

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
        case IrVariantTag.Object:
        case IrVariantTag.Sequence:
          // An object, Nothing too, is the Variant that holds it; an array is a Variant already.
          return this.EmitExpr(made.Value!, pre, indent);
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
      // The array of a variable is read where it lies: a copy would take the stores into its elements.
      var place = value.Tag == IrVariantTag.Sequence && value.Value is IrLocalRef or IrGlobalRef;
      if (!value.IsTested && place) {
        pre.Append(Indent(indent)).Append("If Not IsArray(").Append(variant)
          .Append(") Then Err.Raise vbObjectError + 1006, \"InvalidCastException\", \"Specified cast is not valid.\"\n");
        this.LeaveOnRaise(pre, Indent(indent));
      } else if (!value.IsTested) {
        var held = this.NewTemp("ply_v");
        var pad = Indent(indent);
        pre.Append(this.Store(IrType.Variant, held, variant, pad));
        pre.Append(pad).Append(value.Tag == IrVariantTag.Sequence ? $"If Not IsArray({held})" : $"If VarType({held}) <> {(int)value.Tag}")
          .Append(" Then Err.Raise vbObjectError + 1006, \"InvalidCastException\", \"Specified cast is not valid.\"\n");
        this.LeaveOnRaise(pre, pad);
        variant = held;
      }

      return value.Tag switch {
        IrVariantTag.Object or IrVariantTag.Sequence => variant,
        // The ten thousandths of a currency, an integer the Double holds exactly.
        IrVariantTag.Currency => $"Round(CDbl({variant}) * 10000)",
        IrVariantTag.Date => $"CDbl({variant})",
        _ => $"{Conversion(value.Tag)}({variant})"
      };
    }

    /// <summary>
    /// The statement that stores a value into a place: with <c>Set</c> for a reference; in a module whose
    /// variants hold objects, a variant through <c>ply_let</c>, which sets an object and lets any other
    /// value - through a temporary for a member of an object, which VBScript passes by value.
    /// </summary>
    private string Store(IrType type, string target, string value, string pad, bool member = false) {
      if (!this._objectVariants || !type.IsVariant)
        return $"{pad}{AssignPrefix(type)}{target} = {value}\n";

      var let = this.Use(VBScriptHelpers.VariantLet);
      if (!member)
        return $"{pad}{let} {target}, {value}\n";
      var held = this.NewTemp("ply_v");
      return $"{pad}{let} {held}, {value}\n{pad}If IsObject({held}) Then Set {target} = {held} Else {target} = {held}\n";
    }

    /// <summary>The tag of a variant: <c>VarType</c>, through <c>ply_vtag</c> in a module whose variants hold arrays, whose <c>VarType</c> the IR does not know.</summary>
    private string EmitVariantTagOf(IrVariantTagOf tag, StringBuilder pre, int indent) {
      var value = this.EmitExpr(tag.Value, pre, indent);
      return this._sequenceVariants ? $"{this.Use(VBScriptHelpers.VariantTag)}({value})" : $"VarType({value})";
    }

    /// <summary>
    /// Whether a function stores into the elements of the array a variant parameter holds and never
    /// gives the parameter another value: VBScript then passes it <c>ByRef</c>, so the caller's
    /// variable sees the stores, as the IR's array the two share does (#1839).
    /// </summary>
    private static bool StoresIntoItsArray(IrFunction function, IrLocal parameter) {
      if (!parameter.Type.IsVariant)
        return false;
      var nodes = IrSequences.Statements(function.Body).ToList();
      return !nodes.OfType<IrAssign>().Any(assign => assign.Local == parameter)
        && nodes.OfType<IrStore>().Any(store => store.Array is IrVariantValue { Tag: IrVariantTag.Sequence, Value: IrLocalRef { Local: var held } } && held == parameter);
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
