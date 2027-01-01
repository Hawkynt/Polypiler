using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Arrays of several dimensions whose sizes are constants, <c>byte[,]</c>: a table of constants (#3083), and
/// a local variable or a field whose elements are written (#3730). Each is one array of one
/// dimension with the elements in the order .NET keeps them, the last index running fastest. Every
/// index is checked against its own dimension, as <c>T[0, columns]</c> throws although that position
/// exists; the check is left out where the form of the index shows that it holds.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The number of elements in each dimension of the variables and fields of several dimensions.</summary>
  private readonly Dictionary<ISymbol, IReadOnlyList<int>> _extents = new(SymbolEqualityComparer.Default);

  /// <summary>Whether a type is an array of more than one dimension.</summary>
  private static bool IsGrid(ITypeSymbol? type) => type is IArrayTypeSymbol { Rank: > 1 };

  /// <summary>The type of the flat constant that holds a table of constants of several dimensions, or of the flat global of any other static field.</summary>
  private IrType GridType(FieldDeclarationSyntax field, VariableDeclaratorSyntax variable, IFieldSymbol symbol) {
    if (this.IsState(field, variable, symbol))
      return this.GridPlace(symbol, (IArrayTypeSymbol)symbol.Type, variable, field.Declaration.Type);

    var array = (IArrayTypeSymbol)symbol.Type;
    if (this.IsExported(symbol))
      throw new UnsupportedException(field.Declaration.Type, $"the public table {symbol.Name} of the type {array.ToDisplayString()}");

    var element = this.Map(array.ElementType, field.Declaration.Type);
    if (!element.IsNumeric && !element.IsString)
      throw new UnsupportedException(field.Declaration.Type, array.ToDisplayString());

    this._extents[symbol] = this.Extents(variable.Initializer!.Value, array.Rank)!;
    return IrType.Array(element);
  }

  /// <summary>
  /// The type of the flat array of a variable or a field whose elements are written. All arrays it ever
  /// holds have the sizes of the one it is declared with, or of the first one a member of the class
  /// gives it: <see cref="NewGrid"/> compares every other. A field that code outside the assembly can
  /// name is refused, as its type would change.
  /// </summary>
  private IrType GridPlace(ISymbol symbol, IArrayTypeSymbol array, VariableDeclaratorSyntax variable, SyntaxNode node) {
    var type = array.ToDisplayString();
    if (symbol is IFieldSymbol && IsVisibleOutside(symbol))
      throw new UnsupportedException(node, $"the public array {symbol.Name} of the type {type}");

    var element = this.Map(array.ElementType, node);
    if (!element.IsNumeric && element != IrType.Bool)
      throw new UnsupportedException(node, type);

    var made = variable.Initializer?.Value ?? (symbol is IFieldSymbol ? this.FirstGiven(symbol) : null);
    this._extents[symbol.OriginalDefinition] = (made is null ? null : this.Extents(made, array.Rank))
      ?? throw new UnsupportedException(node, $"the array {symbol.Name} of the type {type}, which is not made with constant sizes");
    return IrType.Array(element);
  }

  /// <summary>Whether code outside the assembly of the source can name a member.</summary>
  private static bool IsVisibleOutside(ISymbol symbol) {
    for (var part = symbol; part is not null; part = part.ContainingType)
      if (part.DeclaredAccessibility is Accessibility.Private or Accessibility.Internal or Accessibility.ProtectedAndInternal)
        return false;

    return true;
  }

  /// <summary>The first array a member of its class assigns to a field that has no initializer.</summary>
  private ExpressionSyntax? FirstGiven(ISymbol field)
    => MembersOfParts(field.ContainingType)
      .SelectMany(member => member.DescendantNodes().OfType<AssignmentExpressionSyntax>())
      .FirstOrDefault(assignment => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(assignment.Left).Symbol?.OriginalDefinition, field.OriginalDefinition))?.Right;

  /// <summary>
  /// The number of elements in each dimension of an array that is made: the sizes the source states, or those of its nested
  /// lists. <see langword="null"/> where one is no constant, or is one no array can have.
  /// </summary>
  private List<int>? Extents(ExpressionSyntax initializer, int rank) {
    var extents = new List<int>();
    if (initializer is ArrayCreationExpressionSyntax { Type.RankSpecifiers: [{ Sizes: [not OmittedArraySizeExpressionSyntax, ..] sizes }, ..] }) {
      foreach (var size in sizes) {
        if (model.GetConstantValue(size) is not { HasValue: true, Value: { } constant } || IntegerOf(constant) is not { } count || count > Array.MaxLength)
          return null;

        extents.Add((int)count);
      }

      return extents.Aggregate(BigInteger.One, (product, extent) => product * extent) <= Array.MaxLength ? extents : null;
    }

    var list = initializer switch {
      ArrayCreationExpressionSyntax creation => creation.Initializer,
      ImplicitArrayCreationExpressionSyntax creation => creation.Initializer,
      _ => initializer as InitializerExpressionSyntax
    };
    if (list is null)
      return null;

    while (extents.Count < rank) {
      extents.Add(list?.Expressions.Count ?? 0);
      list = list?.Expressions.FirstOrDefault() as InitializerExpressionSyntax;
    }

    return extents;
  }

  /// <summary>
  /// An array of several dimensions as a value, which only a new one is that a variable or a field gets:
  /// its elements in one dimension. Refused where the sizes are not those the variable or field has.
  /// </summary>
  private IrExpr NewGrid(ExpressionSyntax expression, IArrayTypeSymbol array) {
    var place = expression.Parent switch {
      EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax variable } => model.GetDeclaredSymbol(variable),
      AssignmentExpressionSyntax assignment => model.GetSymbolInfo(assignment.Left).Symbol,
      _ => null
    };
    if (expression is not (ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax) || place is null || !this._extents.TryGetValue(place.OriginalDefinition, out var extents))
      throw new UnsupportedException(expression, $"the array {expression} of the type {array.ToDisplayString()} used as a whole");

    if (this.Extents(expression, array.Rank)?.SequenceEqual(extents) != true)
      throw new UnsupportedException(expression, $"an array of other sizes given to {place.Name}");

    var type = IrType.Array(this.Map(array.ElementType, expression));
    return expression is ArrayCreationExpressionSyntax { Initializer: null } ? new IrNewArray(type, new IrConst(IrType.I32, Product(extents))) : this.ArrayOf(type, expression);
  }

  /// <summary>The elements of an initializer; those of a table of several dimensions stand in nested lists, in the order .NET keeps them.</summary>
  private static IEnumerable<ExpressionSyntax> Cells(InitializerExpressionSyntax list)
    => list.Expressions.SelectMany(element => element is InitializerExpressionSyntax nested ? Cells(nested) : [element]);

  /// <summary>Refuses to give an array of several dimensions a second name, <c>a = b = new int[2, 2]</c>, whose sizes nothing compares.</summary>
  private void RefuseSecondName(AssignmentExpressionSyntax assignment) {
    if (assignment.Right is AssignmentExpressionSyntax && model.GetTypeInfo(assignment.Right).Type is IArrayTypeSymbol { Rank: > 1 } array)
      throw new UnsupportedException(assignment.Right, $"the array {assignment.Right} of the type {array.ToDisplayString()} used as a whole");
  }

  /// <summary>Refuses a copy between an array of several dimensions and one of another type; .NET ends one between different numbers of dimensions with a <c>RankException</c>.</summary>
  private void RefuseRanks(ExpressionSyntax from, ExpressionSyntax to, string name) {
    var (source, target) = (model.GetTypeInfo(from).Type!, model.GetTypeInfo(to).Type!);
    if ((IsGrid(source) || IsGrid(target)) && !SymbolEqualityComparer.Default.Equals(source, target))
      throw new UnsupportedException(to, $"{name} from {source.ToDisplayString()} to {target.ToDisplayString()}");
  }

  /// <summary>The array of several dimensions an expression names, in one dimension.</summary>
  private (IrExpr Array, IReadOnlyList<int> Extents) Grid(ExpressionSyntax expression) {
    // The field of an array that was refused has no sizes.
    var named = Bare(expression);
    var type = (IArrayTypeSymbol)model.GetTypeInfo(expression).Type!;
    if (model.GetSymbolInfo(named).Symbol?.OriginalDefinition is not { } symbol || !this._extents.TryGetValue(symbol, out var extents))
      throw new UnsupportedException(expression, type.ToDisplayString());

    return (this.Natural(named, IrType.Array(this.Map(type.ElementType, expression))), extents);
  }

  /// <summary>
  /// <c>T[i, j]</c>: a load at <c>i * columns + j</c>. An index outside its dimension adds a negative
  /// number instead that the others do not make up for, so that the load traps once all are evaluated.
  /// </summary>
  private IrArrayLoad GridElement(ElementAccessExpressionSyntax access) {
    var (array, extents) = this.Grid(access.Expression);
    return new(array, this.GridPosition(access, extents));
  }

  /// <summary>The position of <c>T[i, j]</c> in the array, <c>i * columns + j</c>.</summary>
  private IrExpr GridPosition(ElementAccessExpressionSyntax access, IReadOnlyList<int> extents) {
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

    return position is null ? new IrConst(IrType.I32, constant) : constant == 0 ? position : Sum(position, new IrConst(IrType.I32, constant));

    static IrBinary Sum(IrExpr left, IrExpr right) => new(IrBinaryOp.Add, left, right);
  }

  private static int Product(IEnumerable<int> extents) => extents.Aggregate(1, (product, extent) => product * extent);

  /// <summary>What an assignment to <c>t[i, j]</c> writes to; the array and the position are evaluated once where the element is also read.</summary>
  private (Func<IrExpr> Read, Func<IrExpr, IrStmt> Write) GridTarget(ElementAccessExpressionSyntax access, List<IrStmt> into, bool alsoRead) {
    var (array, extents) = this.Grid(access.Expression);
    if (alsoRead)
      array = this.Once(array, into);

    var position = this.GridPosition(access, extents);
    if (alsoRead)
      position = this.Once(position, into);

    return (() => new IrArrayLoad(array, position), value => new IrStore(array, position, value));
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

  /// <summary><c>T.GetLength(d)</c>, which is a constant of the array. A field that a constructor makes may still be <c>null</c>, where the call throws.</summary>
  private IrConst GridLength(InvocationExpressionSyntax call, ExpressionSyntax table) {
    var (_, extents) = this.Grid(table);
    var symbol = model.GetSymbolInfo(Bare(table)).Symbol!;
    if (symbol.DeclaringSyntaxReferences[0].GetSyntax() is VariableDeclaratorSyntax { Initializer: null })
      throw new UnsupportedException(call, $"GetLength of the array {symbol.Name}, which may be null");

    var dimension = call.ArgumentList.Arguments[0].Expression;
    return model.GetConstantValue(dimension) is { HasValue: true, Value: int number } && number >= 0 && number < extents.Count
      ? new(IrType.I32, extents[number])
      : throw new UnsupportedException(dimension, "GetLength of a dimension that is not a constant one of the array");
  }

}
