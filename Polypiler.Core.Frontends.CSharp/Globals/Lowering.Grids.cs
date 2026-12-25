using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Constant tables of several dimensions (#3083), <c>static readonly byte[,]</c>: a constant of one
/// dimension with the elements in the order .NET keeps them, the last index running fastest. Every
/// index is checked against its own dimension, as <c>T[0, columns]</c> throws although that position
/// exists; the check is left out where the form of the index shows that it holds.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The number of elements in each dimension of the tables of several dimensions.</summary>
  private readonly Dictionary<ISymbol, IReadOnlyList<int>> _extents = new(SymbolEqualityComparer.Default);

  /// <summary>Whether a type is an array of more than one dimension.</summary>
  private static bool IsGrid(ITypeSymbol? type) => type is IArrayTypeSymbol { Rank: > 1 };

  /// <summary>
  /// The type of the flat constant that holds a field of several dimensions. Anything but a table of
  /// constants that is only read is refused, and so is one that code outside the module reads.
  /// </summary>
  private IrType GridType(FieldDeclarationSyntax field, VariableDeclaratorSyntax variable, IFieldSymbol symbol) {
    var array = (IArrayTypeSymbol)symbol.Type;
    if (this.IsState(field, variable, symbol) || this._handedOnTables.Contains(symbol))
      throw new UnsupportedException(field.Declaration.Type, $"the array {symbol.Name} of the type {array.ToDisplayString()}, which is no table of constants that is only read");

    if (this.IsExported(symbol))
      throw new UnsupportedException(field.Declaration.Type, $"the public table {symbol.Name} of the type {array.ToDisplayString()}");

    var element = this.Map(array.ElementType, field.Declaration.Type);
    if (!element.IsNumeric && !element.IsString)
      throw new UnsupportedException(field.Declaration.Type, array.ToDisplayString());

    this._extents[symbol] = this.Extents(variable.Initializer!.Value, array.Rank);
    return IrType.Array(element);
  }

  /// <summary>The number of elements in each dimension: the sizes the source states, or those of its nested lists.</summary>
  private List<int> Extents(ExpressionSyntax initializer, int rank) {
    if (initializer is ArrayCreationExpressionSyntax { Type.RankSpecifiers: [{ Sizes: [not OmittedArraySizeExpressionSyntax, ..] sizes }, ..] })
      return [.. sizes.Select(size => System.Convert.ToInt32(model.GetConstantValue(size).Value))];

    var list = initializer switch {
      ArrayCreationExpressionSyntax creation => creation.Initializer,
      ImplicitArrayCreationExpressionSyntax creation => creation.Initializer,
      _ => (InitializerExpressionSyntax)initializer
    };
    var extents = new List<int>();
    while (extents.Count < rank) {
      extents.Add(list?.Expressions.Count ?? 0);
      list = list?.Expressions.FirstOrDefault() as InitializerExpressionSyntax;
    }

    return extents;
  }

  /// <summary>The elements of an initializer; those of a table of several dimensions stand in nested lists, in the order .NET keeps them.</summary>
  private static IEnumerable<ExpressionSyntax> Cells(InitializerExpressionSyntax list)
    => list.Expressions.SelectMany(element => element is InitializerExpressionSyntax nested ? Cells(nested) : [element]);

  /// <summary>The table of several dimensions an expression names.</summary>
  private (IrConstRef Table, IReadOnlyList<int> Extents) Grid(ExpressionSyntax expression) {
    // The field of a table that was refused has no constant.
    if (model.GetSymbolInfo(Bare(expression)).Symbol is not IFieldSymbol field || !this._constants.TryGetValue(field, out var constant))
      throw new UnsupportedException(expression, model.GetTypeInfo(expression).Type!.ToDisplayString());

    this._read.Add(constant.Name);
    return (new IrConstRef(constant), this._extents[field]);
  }

  /// <summary>
  /// <c>T[i, j]</c>: a load at <c>i * columns + j</c>. An index outside its dimension adds a negative
  /// number instead that the others do not make up for, so that the load traps once all are evaluated.
  /// </summary>
  private IrArrayLoad GridElement(ElementAccessExpressionSyntax access) {
    var (table, extents) = this.Grid(access.Expression);
    var row = Product(extents.Skip(1));
    var length = extents[0] * row;
    // The load finds a first index out of range by itself, unless the position could leave the integers.
    var (least, most) = this.IntervalOf(access.ArgumentList.Arguments[0].Expression);
    var reach = BigInteger.Max(length, (most + 1) * row);
    var isFound = reach <= int.MaxValue && least * row - reach * (extents.Count - 1) >= int.MinValue;
    var outside = isFound ? -(int)reach : -length;
    IrExpr? position = null;
    var constant = 0;
    for (var dimension = 0; dimension < extents.Count; ++dimension) {
      var (extent, stride) = (extents[dimension], Product(extents.Skip(dimension + 1)));
      var index = access.ArgumentList.Arguments[dimension].Expression;
      (least, most) = this.IntervalOf(index);
      var isInside = least >= 0 && most < extent;
      if (isInside && model.GetConstantValue(index).HasValue) {
        constant += (int)least * stride;
        continue;
      }

      var value = this.Index(index);
      var term = isInside || (dimension == 0 && isFound) ? Scaled(value, stride) : this.CheckedTerm(value, extent, stride, outside);
      position = position is null ? term : Sum(position, term);
    }

    return new(table, position is null ? new IrConst(IrType.I32, constant) : constant == 0 ? position : Sum(position, new IrConst(IrType.I32, constant)));

    static int Product(IEnumerable<int> extents) => extents.Aggregate(1, (product, extent) => product * extent);
    static IrBinary Sum(IrExpr left, IrExpr right) => new(IrBinaryOp.Add, left, right);
  }

  private static IrExpr Scaled(IrExpr index, int stride) {
    var value = Convert(index, IrType.I32);
    return stride == 1 ? value : new IrBinary(IrBinaryOp.Multiply, value, new IrConst(IrType.I32, stride));
  }

  /// <summary><c>0 &lt;= i &amp;&amp; i &lt; extent ? i * stride : outside</c>, with the index evaluated once.</summary>
  private IrConditional CheckedTerm(IrExpr index, int extent, int stride, int outside) {
    var (first, again) = this.Bound(index);
    IrExpr isInside = index.Type.IsSigned
      ? new IrBinary(IrBinaryOp.LogicalAnd,
        new IrBinary(IrBinaryOp.LessOrEqual, new IrConst(index.Type, 0), first),
        new IrBinary(IrBinaryOp.Less, again, new IrConst(index.Type, extent)))
      : new IrBinary(IrBinaryOp.Less, first, new IrConst(index.Type, extent));
    return new(isInside, Scaled(again, stride), new IrConst(IrType.I32, outside));
  }

  /// <summary>The table whose <c>GetLength</c> a call is, or <see langword="null"/> for any other call.</summary>
  private ExpressionSyntax? MeasuredGrid(InvocationExpressionSyntax call)
    => call.Expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "GetLength", Expression: var table } && IsGrid(model.GetTypeInfo(table).Type) ? table : null;

  /// <summary><c>T.GetLength(d)</c>, which is a constant of the table.</summary>
  private IrConst GridLength(InvocationExpressionSyntax call, ExpressionSyntax table) {
    var (_, extents) = this.Grid(table);
    var dimension = call.ArgumentList.Arguments[0].Expression;
    return model.GetConstantValue(dimension) is { HasValue: true, Value: int number } && number >= 0 && number < extents.Count
      ? new(IrType.I32, extents[number])
      : throw new UnsupportedException(dimension, "GetLength of a dimension that is not a constant one of the array");
  }

}
