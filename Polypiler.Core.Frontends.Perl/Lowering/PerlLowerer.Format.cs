using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.Frontends.Perl.Semantics;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// <c>sprintf FORMAT, LIST</c> and <c>printf FORMAT, LIST</c> (#1904), as perlfunc's <c>sprintf</c>
/// documents them. The format is a constant and is parsed here into literal text and directives; each
/// directive is the call of a helper of <see cref="PerlHelpers"/> with its flags, width and precision,
/// and the pieces are concatenated. An argument is read as each conversion takes it: a number for
/// <c>d u o x X b B e E f F g G c</c> and the <c>*</c> of a width or a precision, a text for
/// <c>s</c>; a missing one is <c>undef</c>, an extra one is evaluated and ignored. A directive perl
/// does not know writes itself, as perl's does.
/// </summary>
internal sealed partial class PerlLowerer {

  /// <summary>A width or a precision: a number in the format, or <c>*</c> with the index of its argument where the format gives one.</summary>
  private sealed record FormatCount(int Value, bool Star, int? Index) {
    public static FormatCount None { get; } = new(-1, false, null);
  }

  /// <summary>One piece of a format: its literal text, or a directive's conversion, flags, width, precision and the index of its argument where the format gives one.</summary>
  private sealed record FormatPiece(string? Literal, char Conversion, int Flags, FormatCount Width, FormatCount Precision, int? Index);

  /// <summary>The size modifiers perl takes and ignores: its integers and floats have one size.</summary>
  private const string FormatSizes = "hljqLtzV";

  /// <summary><c>sprintf FORMAT, LIST</c>: the text of its pieces.</summary>
  private IrExpr LowerSprintf(PerlCall call) => Joined(this.Formatted(call.Name, Items(call.Arguments ?? [])));

  /// <summary>The pieces of the text a format gives with its arguments, adjacent literals merged.</summary>
  private List<IrExpr> Formatted(string name, List<PerlExpr> items) {
    if (items.Count == 0 || this.Fold(items[0]) is not { Text: { } format })
      throw this.Fail(PerlFrontend.StringUnsupported, $"{name} with a format that is not a constant");
    var pieces = this.ParseFormat(name, format);
    var arguments = items.Skip(1).Select(item => this.LiftExpr(item, PerlWant.List)).ToList();
    if (arguments.Any(argument => argument.Type is { IsArray: true } or { IsList: true }))
      throw this.Fail(PerlFrontend.StringUnsupported, $"{name} with an array or a list as an argument");

    // Which argument each read takes, a width's, a precision's, then the value's, as perl takes them;
    // the helper's call evaluates the value first.
    var next = 0;
    int Take(int? index) => index is { } explicitIndex ? explicitIndex - 1 : next++;
    var reads = new List<int>();
    var directives = new List<(FormatPiece Piece, int Width, int Precision, int Value)>();
    foreach (var piece in pieces.Where(piece => piece.Literal is null)) {
      var width = piece.Width.Star ? Take(piece.Width.Index) : -1;
      var precision = piece.Precision.Star ? Take(piece.Precision.Index) : -1;
      var value = piece.Conversion == '%' ? -1 : Take(piece.Index);
      reads.AddRange(new[] { value, width, precision }.Where(read => read >= 0 && read < arguments.Count));
      directives.Add((piece, width, precision, value));
    }
    // Every argument is evaluated once, in order, unless reading it twice, out of order or not at all
    // changes nothing.
    if (!reads.SequenceEqual(Enumerable.Range(0, arguments.Count)) && !arguments.All(IsPure))
      throw this.Fail(PerlFrontend.StringUnsupported, $"{name} with arguments read out of their order");

    IrExpr? Argument(int index) => index >= 0 && index < arguments.Count ? arguments[index] : null;
    var result = new List<IrExpr>();
    var directive = 0;
    foreach (var piece in pieces) {
      var part = piece.Literal is { } literal ? new IrStrConst(literal) : this.Directive(directives[directive++], Argument);
      if (part is IrStrConst { Value: var text } && result is [.., IrStrConst { Value: var before }])
        result[^1] = new IrStrConst(before + text);
      else
        result.Add(part);
    }
    return result;
  }

  /// <summary>The text of pieces: their concatenation, the empty text for none.</summary>
  private static IrExpr Joined(List<IrExpr> pieces) => pieces switch {
    [] => new IrStrConst(""),
    [var only] => only,
    _ => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, pieces)
  };

  /// <summary>One directive's text, from the arguments it reads.</summary>
  private IrExpr Directive((FormatPiece Piece, int Width, int Precision, int Value) directive, Func<int, IrExpr?> argument) {
    var (piece, widthIndex, precisionIndex, valueIndex) = directive;
    var width = piece.Width.Star ? this.FormatInteger(argument(widthIndex)) : new IrConst(IrType.I32, piece.Width.Value);
    var precision = piece.Precision.Star ? this.FormatInteger(argument(precisionIndex)) : new IrConst(IrType.I32, piece.Precision.Value);
    var flags = new IrConst(IrType.I32, piece.Flags);
    var value = argument(valueIndex);
    IrExpr Text(IrExpr text, IrExpr cut) => piece.Flags == 0 && width is IrConst { Value: 0 } && cut is IrConst { Value: -1 }
      ? text
      : new IrCall(PerlHelpers.FormatText, IrType.String, [text, flags, width, cut]);
    return piece.Conversion switch {
      '%' => Text(new IrStrConst("%"), new IrConst(IrType.I32, -1)),
      's' => Text(value is null ? new IrStrConst("") : this.ToStringExpr(value.Type.IsOptional ? this.Boxed(value) : value), precision),
      'c' => Text(new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [new IrConvert(IrType.U16, this.FormatWide(value), IrConversion.Wrap)]),
        new IrConst(IrType.I32, -1)),
      _ => new IrCall(PerlHelpers.FormatNumber, IrType.String,
        [value is null ? Undefined() : this.Boxed(value), new IrConst(IrType.I32, piece.Conversion), flags, width, precision])
    };
  }

  /// <summary>An argument as the IV perl takes for a code point; <c>undef</c> for a missing one, 0.</summary>
  private IrExpr FormatWide(IrExpr? value)
    => value is { Type.IsInteger: true } ? PerlBounds.Promote(value, IrType.I64)
      : new IrCall(PerlHelpers.IntegerValue, IrType.I64, [value is null ? Undefined() : this.Boxed(value)]);

  /// <summary>An argument as the <c>i32</c> of a width or a precision from <c>*</c>.</summary>
  private IrExpr FormatInteger(IrExpr? value) => new IrConvert(IrType.I32, this.FormatWide(value), IrConversion.Wrap);

  /// <summary>
  /// A format's pieces: <c>%</c>, an index <c>N$</c>, the flags <c>space + - 0 #</c>, a width
  /// (digits, <c>*</c>, <c>*N$</c>), a precision after <c>.</c> (the same; none of them 0), size
  /// modifiers, which perl ignores, and the conversion. <c>%n</c>, <c>%p</c>, <c>%a</c> and the
  /// vector flag <c>%v</c> are refused; a directive of any other conversion, of the index 0 or cut off
  /// by the end of the format is literal text.
  /// </summary>
  private List<FormatPiece> ParseFormat(string name, string format) {
    var pieces = new List<FormatPiece>();
    var literal = new StringBuilder();
    void Literal(string text) => literal.Append(text);
    void Flush() {
      if (literal.Length == 0)
        return;
      pieces.Add(new(literal.ToString(), '\0', 0, FormatCount.None, FormatCount.None, null));
      literal.Clear();
    }

    var i = 0;
    while (i < format.Length) {
      if (format[i] != '%') {
        Literal(format[i++].ToString());
        continue;
      }
      var start = i++;
      var index = Indexed(format, ref i);
      var flags = 0;
      for (; i < format.Length && " +-0#".IndexOf(format[i]) is var flag and >= 0; ++i)
        flags |= flag switch { 0 => PerlHelpers.FlagSpace, 1 => PerlHelpers.FlagPlus, 2 => PerlHelpers.FlagMinus, 3 => PerlHelpers.FlagZero, _ => PerlHelpers.FlagAlternate };
      if (i < format.Length && format[i] == 'v' || i + 1 < format.Length && format[i] == '*' && format[i + 1] == 'v')
        throw this.Fail(PerlFrontend.StringUnsupported, $"{name} '%v'");
      var width = Count(format, ref i, 0);
      var precision = FormatCount.None;
      if (i < format.Length && format[i] == '.') {
        ++i;
        precision = Count(format, ref i, 0);
      }
      while (i < format.Length && FormatSizes.Contains(format[i]))
        ++i;
      if (i >= format.Length) {
        Literal(format[start..]);
        break;
      }
      var conversion = format[i++];
      switch (conversion) {
        case var _ when index == 0:
          Literal(format[start..i]);
          break;
        case 'n' or 'p' or 'a' or 'A':
          throw this.Fail(PerlFrontend.StringUnsupported, $"{name} '%{conversion}'");
        case '%' or 'c' or 's' or 'd' or 'i' or 'u' or 'o' or 'x' or 'X' or 'e' or 'E' or 'f' or 'F' or 'g' or 'G' or 'b' or 'B' or 'D' or 'U' or 'O':
          Flush();
          pieces.Add(new(null, conversion switch { 'i' or 'D' => 'd', 'U' => 'u', 'O' => 'o', _ => conversion }, flags, width, precision, index));
          break;
        default:
          Literal(format[start..i]);
          break;
      }
    }
    Flush();
    return pieces;
  }

  /// <summary>The index <c>N$</c> at a position, past it; <see langword="null"/> without one, the position kept.</summary>
  private static int? Indexed(string format, ref int i) {
    var j = i;
    while (j < format.Length && char.IsAsciiDigit(format[j]))
      ++j;
    if (j == i || j >= format.Length || format[j] != '$')
      return null;
    var index = int.Parse(format[i..j], System.Globalization.CultureInfo.InvariantCulture);
    i = j + 1;
    return index;
  }

  /// <summary>A width or a precision at a position: <c>*</c> with its index, digits, or the value without either.</summary>
  private static FormatCount Count(string format, ref int i, int otherwise) {
    if (i < format.Length && format[i] == '*') {
      ++i;
      return new(0, true, Indexed(format, ref i));
    }
    var j = i;
    while (j < format.Length && char.IsAsciiDigit(format[j]))
      ++j;
    var value = j > i ? int.Parse(format[i..j], System.Globalization.CultureInfo.InvariantCulture) : otherwise;
    i = j;
    return new(value, false, null);
  }

}
