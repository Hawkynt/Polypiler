using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Ranges of a string, <c>s[a..b]</c> and <c>s[..^1]</c> (#4112), the substrings the compiler makes of them, and
/// <c>string.IsNullOrEmpty</c> and <c>IsNullOrWhiteSpace</c>, which ask for the empty text alone where no <c>null</c> can arrive (#4346).
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Whether the sources ask a string for <c>null</c> that no <c>null</c> of the module reaches.</summary>
  private bool _asksForNoText;

  /// <summary>Whether a string is empty, or empty without the white space around it, or <c>null</c> where it may be.</summary>
  private IrBinary IsEmptyText(ExpressionSyntax expression, bool trimmed) {
    var text = this.Value(expression);
    if (this.MayBeNullText(expression)) {
      var (first, again) = this.Bound(text);
      return new(IrBinaryOp.LogicalOr, new IrIsNull(first), Measured(again));
    }

    this._asksForNoText = true;
    return Measured(text);

    IrBinary Measured(IrExpr text)
      => new(IrBinaryOp.Equal, Str(IrIntrinsicOp.StrLength, IrType.I32, trimmed ? Str(IrIntrinsicOp.StrTrim, IrType.String, text, StringOperations.Set(WhitespaceSet.DotNet)) : text), Zero(IrType.I32));
  }

  /// <summary>A range of a string: the string, the start and the end are evaluated once, in this order, and a range outside the string traps as <c>Substring</c> does.</summary>
  private IrExpr TextRange(ElementAccessExpressionSyntax element, RangeExpressionSyntax range) {
    if (range.RightOperand is { } last && this.EffectsOf(Counted(last)) is var effects && (effects.Any || effects.Variables.Count > 0))
      throw new UnsupportedException(last, "an end of a range of a string that has an effect");

    var isFromEnd = IsFromEnd(range.LeftOperand) || IsFromEnd(range.RightOperand);
    var text = this.Value(element.Expression);
    var (first, again) = isFromEnd ? this.Bound(text) : (text, text);
    if (range.LeftOperand is null && range.RightOperand is null)
      return first;

    var start = range.LeftOperand is null ? Zero(IrType.I32) : this.TextEnd(range.LeftOperand, again);
    if (range.RightOperand is null)
      return Str(IrIntrinsicOp.StrSubstring, IrType.String, first, start);

    var (begin, from) = this.Bound(start);
    var end = this.TextEnd(range.RightOperand, again);
    return Str(IrIntrinsicOp.StrSubstring, IrType.String, first, begin, from is IrConst { Value: 0 } ? end : new IrBinary(IrBinaryOp.Subtract, end, from));

    static bool IsFromEnd(ExpressionSyntax? end) => end is not null && Bare(end).IsKind(SyntaxKind.IndexExpression);
  }

  /// <summary>An end of a range of a string, counted from the start.</summary>
  private IrExpr TextEnd(ExpressionSyntax end, IrExpr text) {
    var bare = Bare(end);
    var place = this.Read(Counted(bare));
    if (!place.Type.IsInteger)
      throw new UnsupportedException(end, $"an end of a range of the type {place.Type}");

    place = Convert(place, IrType.I32);
    return bare.IsKind(SyntaxKind.IndexExpression) ? new IrBinary(IrBinaryOp.Subtract, Str(IrIntrinsicOp.StrLength, IrType.I32, text), place) : place;
  }

  /// <summary>The number of an end of a range: what <c>^</c> counts, or the end itself.</summary>
  private static ExpressionSyntax Counted(ExpressionSyntax end) => Bare(end) is PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.IndexExpression } counted ? counted.Operand : Bare(end);

}
