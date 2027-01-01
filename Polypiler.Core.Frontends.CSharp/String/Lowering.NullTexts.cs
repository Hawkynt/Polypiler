using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Strings that may be <c>null</c> (#4346). .NET writes one as nothing where it is joined, which is <c>s ?? ""</c> here;
/// a test for <c>null</c> is one, and a member of <c>null</c> traps in the IR as it throws in .NET. Where no <c>null</c>
/// can arrive nothing is added.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The string fields and properties that start as <c>null</c>.</summary>
  private readonly List<ISymbol> _nullTexts = [];

  /// <summary>The same as fields of the IR.</summary>
  private readonly HashSet<IrField> _nullFields = new(ReferenceEqualityComparer.Instance);

  private TextNullness? _textNullness;

  /// <summary>Follows the strings of the files once their classes are declared.</summary>
  private void FindNullTexts(IReadOnlyList<(string Path, BoundModel Model, CompilationUnitSyntax Root)> parts)
    => this._textNullness = TextNullness.Of([.. parts.Select(part => part.Model.Inner)], this._nullTexts);

  /// <summary>Refuses the places a <c>null</c> would reach that take none, but in the tables of tuples, which refuse one where it is read.</summary>
  private void RefuseNullTexts() {
    var tables = this._tupleTables.Keys.SelectMany(table => table.DeclaringSyntaxReferences).Select(reference => reference.GetSyntax()).ToHashSet();
    foreach (var (node, what) in this._textNullness!.Refused.Where(refused => !refused.Node.Ancestors().Any(tables.Contains)))
      this.Report(new UnsupportedException(node, what));
  }

  /// <summary>Whether a string may be <c>null</c>.</summary>
  private bool MayBeNullText(ExpressionSyntax expression) => this._textNullness?.MayBeNull(model.Of(expression.SyntaxTree).Inner, expression) == true;

  /// <summary>A string as .NET joins it: one that is <c>null</c> is the empty text.</summary>
  private IrExpr JoinedText(ExpressionSyntax expression) => this.OrEmpty(this.Natural(expression, IrType.String), expression);

  /// <summary>The value of an expression, or the empty text in its place where it may be <c>null</c>.</summary>
  private IrExpr OrEmpty(IrExpr text, ExpressionSyntax expression) {
    if (!this.MayBeNullText(expression))
      return text;

    var (first, again) = this.Bound(text);
    return new IrConditional(new IrIsNull(first), new IrStrConst(""), again);
  }

}
