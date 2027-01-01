using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Constant tables of tuples (#3115), <c>static readonly (int Offset, int Bits)[]</c>: one constant
/// table per element, <c>T_Offset</c> and <c>T_Bits</c>, made when it is first read. An entry has no object
/// of its own, so a table is only read by element, by entry or in a loop; one that nothing names is left out.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>A table of tuples as the source lists it, with the constants made of its elements so far.</summary>
  private sealed record TupleTable(IFieldSymbol Symbol, string Path, BoundModel Model, IReadOnlyList<IReadOnlyList<ExpressionSyntax>> Rows) {

    public IReadOnlyList<IFieldSymbol> Elements { get; } = ((INamedTypeSymbol)((IArrayTypeSymbol)Symbol.Type).ElementType).TupleElements;

    public SortedDictionary<int, IrModuleConst> Columns { get; } = [];

  }

  private readonly Dictionary<ISymbol, TupleTable> _tupleTables = new(SymbolEqualityComparer.Default);

  /// <summary>The constants made of the tables of tuples, in the order of the tables in the sources.</summary>
  private IEnumerable<IrModuleConst> TupleColumns => this._tupleTables.Values.SelectMany(table => table.Columns.Values);

  /// <summary>Takes note of a field that is a table of tuples of constants no code outside the module can name; <see langword="false"/> for any other field.</summary>
  private bool IsTupleTable(FieldDeclarationSyntax field, VariableDeclaratorSyntax variable, IFieldSymbol symbol) {
    if (symbol is not { IsReadOnly: true, Type: IArrayTypeSymbol { Rank: 1, ElementType: INamedTypeSymbol { IsTupleType: true } } }
        || field.AttributeLists.Count > 0
        || this.IsExported(symbol)
        || Listed(variable.Initializer?.Value) is not { } entries)
      return false;

    var rows = entries.Select(entry => Bare(entry) is TupleExpressionSyntax tuple ? tuple.Arguments.Select(argument => argument.Expression).ToList() : null).ToList();
    if (!rows.All(row => row is not null && row.All(IsData)))
      return false;

    this._tupleTables[symbol] = new(symbol, path, model, rows!);
    return true;

    bool IsData(ExpressionSyntax value)
      => model.GetConstantValue(value).HasValue
        || (Bare(value) is TupleExpressionSyntax nested ? nested.Arguments.All(argument => IsData(argument.Expression)) : Listed(value) is { } elements && elements.All(IsData));
  }

  /// <summary>The elements an initializer lists, or <see langword="null"/> where it is no list of them alone.</summary>
  private static IEnumerable<ExpressionSyntax>? Listed(ExpressionSyntax? initializer) => initializer switch {
    InitializerExpressionSyntax list => Cells(list),
    ArrayCreationExpressionSyntax { Initializer: { } list } => Cells(list),
    ImplicitArrayCreationExpressionSyntax creation => Cells(creation.Initializer),
    CollectionExpressionSyntax collection when collection.Elements.All(element => element is ExpressionElementSyntax)
      => collection.Elements.Cast<ExpressionElementSyntax>().Select(element => element.Expression),
    _ => null
  };

  /// <summary>The table of tuples an expression names, or <see langword="null"/> for any other expression.</summary>
  private TupleTable? TupleTableOf(ExpressionSyntax expression)
    => this._tupleTables.Count > 0 && model.GetSymbolInfo(Bare(expression)).Symbol is IFieldSymbol field ? this._tupleTables.GetValueOrDefault(field) : null;

  /// <summary>The table and the index of <c>T[i]</c>, or <see langword="null"/> for any other expression, <c>T[^i]</c> and <c>T[i..]</c> among them.</summary>
  private (TupleTable Table, ExpressionSyntax Index)? EntryOf(ExpressionSyntax expression)
    => Bare(expression) is ElementAccessExpressionSyntax { ArgumentList.Arguments: [{ Expression: var index }] } access
      && this.TupleTableOf(access.Expression) is { } table
      && index is not (RangeExpressionSyntax or PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.IndexExpression })
        ? (table, index)
        : null;

  /// <summary>
  /// What reads a table of tuples: an element of an entry, an entry, the number of entries; <see langword="null"/>
  /// for an expression that names no such table. The table itself is no value.
  /// </summary>
  private IrExpr? TupleTableValue(ExpressionSyntax expression, IrType type) {
    if (expression is MemberAccessExpressionSyntax member) {
      if (this.EntryOf(member.Expression) is var (table, index) && model.GetSymbolInfo(member).Symbol is IFieldSymbol element)
        return this.Load(table, PositionOf(element), this.ArrayIndex(index), expression);

      if (member.Name.Identifier.Text == "Length" && this.TupleTableOf(member.Expression) is { } measured)
        return new IrArrayLength(this.Column(measured, 0, expression));
    }

    if (this.EntryOf(expression) is var (entries, position)) {
      var (first, again) = this.Bound(this.ArrayIndex(position));
      return this.Entry(entries, type, first, again, expression);
    }

    return this.TupleTableOf(expression) is { } whole ? throw NotRead(whole, expression) : null;
  }

  private static UnsupportedException NotRead(TupleTable table, SyntaxNode use) => new(use, $"the table {table.Symbol.Name} of tuples, which is not only read by element");

  /// <summary>An entry as a tuple of its own: a struct, or with a text the object that stands for one (#4480).</summary>
  private IrExpr Entry(TupleTable table, IrType type, IrExpr index, IrExpr again, SyntaxNode use)
    => MadeTuple(type, [.. table.Elements.Select((_, position) => this.Load(table, position, position == 0 ? index : again, use))]);

  private IrArrayLoad Load(TupleTable table, int element, IrExpr index, SyntaxNode use) => new(this.Column(table, element, use), index);

  /// <summary>The constant table that holds one element of every entry.</summary>
  private IrConstRef Column(TupleTable table, int element, SyntaxNode use) {
    // No element of an array is static in the IR.
    if (this._isInitializing)
      throw new UnsupportedException(use, $"an initializer that reads the table {table.Symbol.Name} of tuples");

    if (!table.Columns.TryGetValue(element, out var column))
      table.Columns[element] = column = this.MadeColumn(table, element, use);

    this._read.Add(column.Name);
    return new(column);
  }

  private IrModuleConst MadeColumn(TupleTable table, int element, SyntaxNode use) {
    var symbol = table.Elements[element];
    var cells = table.Rows.Select(row => row[element]).ToList();
    var type = this.Map(symbol.Type, use);
    if (!(type.IsNumeric || type.IsString) || cells.Any(cell => table.Model.GetConstantValue(cell).Value is null))
      throw new UnsupportedException(use, $"the table {table.Symbol.Name} of tuples with an element of the type {symbol.Type.ToDisplayString()}{(type.IsString ? " that is null" : "")}");

    // A field of a class that is no static one has no name of its own in the module.
    var owner = this._staticOwners.TryGetValue(table.Symbol, out var declared) ? $"{declared.Name}_" : "";
    var name = this.Unused($"{owner}{this.BaseName(table.Symbol)}_{symbol.Name}");
    var (file, semantics) = (path, model);
    (path, model) = (table.Path, table.Model);
    var values = cells.Select(cell => Convert(this.Value(cell), type)).ToList();
    (path, model) = (file, semantics);
    return type.IsString
      ? IrModuleConst.OfStrings(name, IrType.Array(type), [.. values.Select(value => ((IrStrConst)value).Value)])
      : new(name, IrType.Array(type), [.. values.Select(value => ((IrConst)value).Value)]);
  }

  /// <summary>The position of an element in its tuple, which its name <c>Item1</c>, <c>Item2</c>, … states.</summary>
  private static int PositionOf(IFieldSymbol element) => element.ContainingType.TupleElements.Select(other => other.CorrespondingTupleField!.Name).ToList().IndexOf(element.CorrespondingTupleField!.Name);

  /// <summary><c>(a, _) = T[i]</c>: the index once, then a load per element that is stored; one load alone checks the index where none is.</summary>
  private void StoreEntry(TupleTable table, IrExpr index, IReadOnlyList<ElementTarget?> targets, SyntaxNode use, List<IrStmt> into) {
    for (var element = 0; element < targets.Count; ++element)
      if (targets[element] is { } target)
        into.Add(target.Write(this.Converted(this.Load(table, element, index, use), target.Type)));

    if (targets.All(target => target is null))
      into.Add(new IrExprStmt(this.Load(table, 0, index, use)));
  }

  /// <summary>
  /// A <c>foreach</c> over a table of tuples, which counts its entries and reads the elements the loop
  /// takes; <see langword="null"/> for any other loop.
  /// </summary>
  private IrBlock? TupleTableForEach(CommonForEachStatementSyntax loop) {
    if (this.TupleTableOf(loop.Expression) is not { } table)
      return null;

    var index = this.Local($"$t{this._localBase + this._locals.Count}", IrType.I32);
    var position = new IrLocalRef(index);
    var pass = new List<IrStmt>();
    var measured = 0;
    if (loop is ForEachStatementSyntax single) {
      var symbol = model.GetDeclaredSymbol(single)!;
      var item = this.Local(symbol.Name, this.Map(symbol.Type, single.Type));
      this._variables[symbol] = item;
      var type = this.Map(((IArrayTypeSymbol)table.Symbol.Type).ElementType, single.Type);
      pass.Add(new IrDeclare(item, this.Converted(this.Entry(table, type, position, position, loop.Expression), item.Type, this.IsChecked(loop))));
    } else {
      var places = Elements(((ForEachVariableStatementSyntax)loop).Variable);
      RefuseNested(places);
      var targets = places.Select(place => this.TargetOf(place, null, false, pass)).ToList();
      measured = System.Math.Max(0, targets.FindIndex(target => target is not null));
      // The index of a loop is inside the table, so that nothing is left to check for a discard.
      if (targets.Any(target => target is not null))
        this.StoreEntry(table, position, targets, loop.Expression, pass);
    }

    var body = new IrBlock([.. pass, .. this.Body(loop.Statement).Statements]);
    var condition = new IrBinary(IrBinaryOp.Less, position, new IrArrayLength(this.Column(table, measured, loop.Expression)));
    var advance = new IrAssign(index, new IrBinary(IrBinaryOp.Add, position, new IrConst(IrType.I32, 1)));
    return new IrBlock([new IrDeclare(index, new IrConst(IrType.I32, 0)), Loop(condition, body, [advance], loop.Statement)]);
  }

}
