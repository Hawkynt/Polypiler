using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  // The two forms of a string (#4078): a std::string with a unit in each byte, or a std::u16string where a unit may be above U+00FF.
  private sealed partial class Writer {

    /// <summary>Whether the strings of the module are <c>std::u16string</c>.</summary>
    private bool _isWide;

    /// <summary>The constants that are only carried.</summary>
    private CppCarriedTexts _carried = null!;

    /// <summary>The C++ type of a string of the module.</summary>
    private string TextType => CppNaming.TextType(this._isWide);

    /// <summary>A text where a string of the module is expected.</summary>
    private string TextLiteral(string value) => CppNaming.Literal(value, this._isWide);

    /// <summary>Whether a constant is UTF-8 in a <c>std::string</c>: one that is only carried, where the strings are not wide anyway.</summary>
    private bool IsUtf8(object constant) => !this._isWide && this._carried.Contains(constant);

    /// <summary>The literal of a constant of the module.</summary>
    private string ConstantText(object constant, string value) => this.TextLiteral(this.IsUtf8(constant) ? Utf8Bytes(value) : value);

    /// <summary>The bytes of a text in UTF-8, a character for each.</summary>
    private static string Utf8Bytes(string value) => Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(value));

    /// <summary>The string of one unit.</summary>
    private string TextOfUnit(string unit) {
      this._sourceIncludes.Add("<string>");
      return $"{this.TextType}(1, static_cast<{(this._isWide ? "char16_t" : "char")}>({unit}))";
    }

    /// <summary>The character of a unit at an index that is known to be inside of its text (#4863); <see langword="null"/> for any other expression.</summary>
    private string? EmitCharacter(IrExpr value) => value is IrIntrinsic { Op: IrIntrinsicOp.StrCodeUnitAt, Arguments: [var text, var index] } && this._known.IsInside(text, index, this._proven)
      ? $"{CppText.Operand(this.EmitHeld(text))}[{this.EmitInside(index)}]"
      : null;

    /// <summary>The same as the number it is: a <c>char</c> may have a sign.</summary>
    private string? EmitUnit(IrExpr value) => this.EmitCharacter(value) is not { } character ? null : this._isWide ? character : this.Cast(IrType.U8, character);

    /// <summary>A <c>std::string</c> of ASCII characters, the text of a number, as a string of the module.</summary>
    private string Ascii(string code) => this._isWide ? $"{this.Helper(CppHelpers.Widen)}({code})" : code;

    /// <summary>A part of a text as a view of it (#4675): with <c>substr</c>, which clamps the length itself, where that is a constant or what is left (#4676).</summary>
    private string EmitTextView(IrIntrinsic part) {
      var text = CppText.Alone(this.EmitHeld(part.Arguments[0]));
      if (CppTextParts.MostOf(part) is not { } most)
        return $"{this.Helper(CppHelpers.StrView)}({text}, {this.EmitAlone(part.Arguments[1])}, {this.EmitAlone(part.Arguments[2])})";

      // A start below zero is one far behind the end, which substr refuses as the helper does.
      this._sourceIncludes.Add("<string_view>");
      return $"{this.TextType}_view({text}).substr(static_cast<std::size_t>({this.EmitAlone(this._parts.StartOf(part, this._proven) ?? part.Arguments[1])}), {most})";
    }

    /// <summary>A string of the module as a parser of numbers takes it, with a unit in each byte.</summary>
    private string NumberText(string code, WhitespaceSet set) => this._isWide
      ? $"{this.Helper(CppHelpers.NumberText)}({code}, {this.Whitespace(set, aboveBytes: true)})"
      : code;

    /// <summary>The white space a string is trimmed of, as far as a unit of the string can be one.</summary>
    private string Whitespace(IrExpr set) => this.Whitespace((WhitespaceSet)((IrConst)set).Value, aboveBytes: false);

    private string Whitespace(WhitespaceSet set, bool aboveBytes) {
      var units = set == WhitespaceSet.DotNet ? StringOperations.DotNetWhitespace : StringOperations.EcmaWhitespace;
      return this.TextLiteral(string.Concat(units.Where(unit => unit > CppTextUnits.Largest ? this._isWide : !aboveBytes)));
    }

    /// <summary>A <c>std::u16string</c> as UTF-8.</summary>
    /// <param name="code">The string.</param>
    /// <param name="isExact">Whether half of a surrogate pair can be read back, which is no valid UTF-8 then.</param>
    private string Utf8(string code, bool isExact) => $"{this.Helper(CppHelpers.ToUtf8)}<{(isExact ? "true" : "false")}>({code})";

    /// <summary>A string as a stream of <c>char</c> takes it; <c>null</c> writes nothing.</summary>
    private string EmitWritten(IrExpr text) => this._isWide ? this.Utf8(CppText.Alone(this.EmitText(text)), isExact: false) : this.EmitText(text);

  }

}
