using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>[.. source]</c>, a collection expression that is one spread (#3064): the copy of an array, a span,
/// a list or a sequence as a new array or a new list. A spread beside other elements is that of <see cref="Join"/>.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The type a collection expression is made as: the one it is converted to, which under a cast (#3403) the cast alone names.</summary>
  private ITypeSymbol? CollectionType(CollectionExpressionSyntax collection) {
    if (model.GetTypeInfo(collection).ConvertedType is { } converted)
      return converted;

    var outer = collection.Parent;
    while (outer is ParenthesizedExpressionSyntax)
      outer = outer.Parent;

    return outer is CastExpressionSyntax cast ? model.GetTypeInfo(cast.Type).Type : null;
  }

  /// <summary>What a collection expression spreads, or <see langword="null"/> where it spreads nothing.</summary>
  private static ExpressionSyntax? SpreadOf(CollectionExpressionSyntax collection) {
    var spread = collection.Elements.OfType<SpreadElementSyntax>().FirstOrDefault();
    return spread is null ? null
      : collection.Elements.Count == 1 ? Bare(spread.Expression)
      : throw new UnsupportedException(spread, "a spread beside other elements of a collection expression that cannot be made in front of its statement");
  }

  /// <summary>The copy a spread is as a value of the type its collection has, or <see langword="null"/> for a collection that spreads nothing.</summary>
  private IrExpr? Spread(CollectionExpressionSyntax collection, IrType type)
    => this._stepped.TryGetValue(collection, out var joined) ? type.IsView ? ToView(joined, type) : joined
      : SpreadOf(collection) is { } spread ? this.SpreadCopy(collection, spread, this.SpreadSource(collection, spread, type), type) : null;

  private IrExpr SpreadCopy(CollectionExpressionSyntax collection, ExpressionSyntax spread, IrExpr source, IrType type) {
    if (type.IsList)
      return source.Type.IsArray && source is not IrConstRef ? CollectionOp(IrCollectionOp.ListFromArray, type, source)
        : source.Type.IsLazySequence ? IrSequenceOps.Of(IrSequenceOp.ToList, source)
        : throw this.NotSpread(collection, spread, " inside an expression");

    // The copy of an array is that of a view of it, which only numbers have.
    if (!source.Type.IsList && !source.Type.IsLazySequence && !type.Element!.IsNumeric)
      throw this.NotSpread(collection, spread, "");

    var array = IrType.Array(type.Element!);
    var copy = source.Type.IsList ? CollectionOp(IrCollectionOp.ListCopyToArray, source.Type, source)
      : source.Type.IsLazySequence ? IrSequenceOps.Of(IrSequenceOp.ToArray, source)
      : (IrExpr)new IrIntrinsic(IrIntrinsicOp.ViewToArray, array, [ToView(source, source.Type.IsView ? source.Type : IrType.ReadOnlySpan(type.Element!))]);
    return type.IsArray ? copy : ToView(copy, type);
  }

  /// <summary>
  /// A new list with the elements of a spread, as the value of a variable, an assignment or a return: a
  /// list, a span or a table of the module is appended to it element by element, in the variable declared or in a temporary.
  /// </summary>
  private (IrExpr Value, List<IrStmt> After) SpreadInitialized(CollectionExpressionSyntax collection, ExpressionSyntax spread, IrType type, List<IrStmt> into, IrLocal? declared) {
    var source = this.SpreadSource(collection, spread, type);
    if (!source.Type.IsList && !source.Type.IsView && source is not IrConstRef)
      return (this.SpreadCopy(collection, spread, source, type), []);

    var target = declared ?? this.Local($"$t{this._locals.Count}", type);
    var after = new List<IrStmt>();
    this.AppendRun(type, new IrLocalRef(target), source, collection, after);
    if (declared is not null)
      return (CollectionOp(IrCollectionOp.ListNew, type), after);

    into.Add(new IrDeclare(target, CollectionOp(IrCollectionOp.ListNew, type)));
    into.AddRange(after);
    return (new IrLocalRef(target), []);
  }

  /// <summary>The source of a spread, without a copy made only to be spread unless what it copies may still change, once its elements are known to be those of the collection.</summary>
  private IrExpr SpreadSource(CollectionExpressionSyntax collection, ExpressionSyntax spread, IrType type, bool isMoving = false) {
    var source = this.Read(spread);
    if (!isMoving)
      source = Uncopied(source);

    return (type.IsArray || type.IsView || type.IsList) && (source.Type.IsArray || source.Type.IsView || source.Type.IsList || source.Type.IsLazySequence) && source.Type.Element == type.Element
      ? source
      : throw this.NotSpread(collection, spread, "");
  }

  private UnsupportedException NotSpread(CollectionExpressionSyntax collection, ExpressionSyntax spread, string where)
    => new(spread, $"a spread of {Named(model.GetTypeInfo(spread).Type)} in {Named(this.CollectionType(collection))}{where}");

  private static string Named(ITypeSymbol? type) => type!.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

}
