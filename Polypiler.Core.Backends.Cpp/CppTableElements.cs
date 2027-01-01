using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The tables of <c>int</c> whose numbers all fit a smaller type (#4832): an S-box of JavaScript or of an <c>int[]</c> is a
/// <c>constexpr std::array&lt;std::uint8_t, 256&gt;</c>. C++ makes an <c>int</c> of such an element in every operation, so only the
/// places that take their type from what they are given would see the difference: a table that is read by one keeps its type.
/// </summary>
internal sealed class CppTableElements {

  /// <summary>A table of a module is itself, one of a function the function with its variable.</summary>
  private sealed class ByPlace : IEqualityComparer<object> {

    public static ByPlace Instance { get; } = new();

    public new bool Equals(object? left, object? right) => ReferenceEquals(left, right) || (left is ITuple && left.Equals(right));

    public int GetHashCode(object place) => place is ITuple ? place.GetHashCode() : RuntimeHelpers.GetHashCode(place);

  }

  /// <summary>The types a table may have instead, the first one that holds its numbers.</summary>
  private static readonly (IrType Type, int Least, int Most)[] Types = [
    (IrType.U8, byte.MinValue, byte.MaxValue), (IrType.I8, sbyte.MinValue, sbyte.MaxValue), (IrType.U16, ushort.MinValue, ushort.MaxValue), (IrType.I16, short.MinValue, short.MaxValue)
  ];

  private readonly CppTables _tables;
  private readonly Dictionary<object, IrType> _types = new(ByPlace.Instance);

  /// <summary>Finds the types of the tables of a module.</summary>
  /// <param name="module">The module as it is written.</param>
  /// <param name="tables">Its tables.</param>
  /// <param name="declared">The tables the header declares, whose types are those of the source.</param>
  public CppTableElements(IrModule module, CppTables tables, IEnumerable<IrGlobal> declared) {
    this._tables = tables;
    foreach (var constant in module.Constants)
      if (tables.Holds(constant))
        this.Add(constant, constant.Type.Element!, constant.Values);
    foreach (var global in module.Globals)
      if (tables.Holds(global))
        this.Add(global, global.Initializer!);
    foreach (var function in module.Functions)
      foreach (var tablesOfName in Statements(function).OfType<IrDeclare>().Where(declare => tables.Holds(function.Name, declare.Local) && declare.Initializer is not null).GroupBy(declare => declare.Local))
        // Two blocks beside each other may each have a table of one name.
        this.Add((function.Name, tablesOfName.Key), [.. tablesOfName.Select(declare => declare.Initializer!)]);

    foreach (var global in declared)
      this._types.Remove(global);
    foreach (var global in module.Globals)
      if (this._types.Count > 0 && global.Initializer is { } first)
        this.Look("", first, true);
    foreach (var function in module.Functions)
      if (this._types.Count > 0)
        this.Look(function);
  }

  /// <summary>The type the elements of a table have instead of <c>int</c>; <see langword="null"/> where they keep theirs.</summary>
  /// <param name="constant">A constant or a global of the module.</param>
  public IrType? Of(object constant) => this._types.GetValueOrDefault(constant);

  /// <summary>The same of a variable of a function.</summary>
  public IrType? Of(string function, IrLocal local) => this._types.GetValueOrDefault((function, local));

  /// <summary>The same of the table an element is read from.</summary>
  /// <param name="function">The function the element is read in.</param>
  /// <param name="element">The element, or any other value.</param>
  public IrType? OfElement(string function, IrExpr element) => this._types.Count > 0 && IsElement(element) && this._tables.PlaceOf(function, IrTree.Operands(element)[0]) is { } place ? this._types.GetValueOrDefault(place) : null;

  private static bool IsElement(IrExpr value) => value is { Type.Kind: IrTypeKind.I32 } and (IrArrayLoad or IrCollection { Op: IrCollectionOp.ListGet });

  private static IEnumerable<IrStmt> Statements(IrFunction function) => IrTree.Nodes(function.Body).Select(node => node switch {
    IrLambda lambda => lambda.Body,
    IrBlockValue block => block.Body,
    _ => null
  }).OfType<IrBlock>().Prepend(function.Body).SelectMany(CppTables.Statements);

  private void Add(object place, params IReadOnlyList<IrExpr> written) {
    var numbers = written.Select(Numbers).ToList();
    if (numbers.All(found => found is not null))
      this.Add(place, IrType.I32, [.. numbers.SelectMany(found => found!)]);
  }

  private void Add(object place, IrType element, IReadOnlyList<long> numbers) {
    if (element == IrType.I32 && numbers.Count > 0 && Types.FirstOrDefault(type => numbers.Min() >= type.Least && numbers.Max() <= type.Most).Type is { } narrow)
      this._types[place] = narrow;
  }

  /// <summary>The numbers of a table of <c>int</c>, or of its rows; <see langword="null"/> for one of another type and for one that names others.</summary>
  private static IReadOnlyList<long>? Numbers(IrExpr written) {
    if (CppTables.Elements(written) is { } elements)
      return written.Type.Element == IrType.I32 ? elements : null;

    var rows = CppTables.Listed(written)?.Select(Numbers).ToList();
    return rows is null || rows.Contains(null) ? null : [.. rows.SelectMany(row => row!)];
  }

  /// <summary>Takes out the tables a function uses in another way than to read a number C++ promotes or converts.</summary>
  private void Look(IrFunction function) {
    foreach (var statement in Statements(function)) {
      var converts = statement is IrDeclare or IrAssign or IrGlobalAssign or IrStore or IrFieldStore or IrReturn or IrExprStmt;
      foreach (var expression in IrTree.Expressions(statement))
        // A variable that is a reference to a row is looked at where it is read; a row nobody keeps is none.
        if (CppTables.HolderOf(expression) is not null && (statement is IrExprStmt || (statement is IrDeclare { Local: var local } && this._tables.PlaceOf(function.Name, new IrLocalRef(local)) is not null)))
          this.LookInside(function.Name, expression);
        else
          this.Look(function.Name, expression, converts);
    }
  }

  /// <summary>Looks at a value and what is in it.</summary>
  /// <param name="function">The function it stands in.</param>
  /// <param name="value">The value.</param>
  /// <param name="converts">Whether the place it stands in promotes or converts a number.</param>
  private void Look(string function, IrExpr value, bool converts) {
    if (!converts && this.OfElement(function, value) is not null)
      this.Drop(function, IrTree.Operands(value)[0]);
    // A whole table or row.
    this.Drop(function, value);
    this.LookInside(function, value, converts);
  }

  private void Drop(string function, IrExpr named) {
    if (this._tables.PlaceOf(function, named) is { } place)
      this._types.Remove(place);
  }

  private void LookInside(string function, IrExpr value, bool converts = false) {
    var operands = IrTree.Operands(value);
    for (var index = 0; index < operands.Count; ++index)
      if (index == 0 && IsMeasuredOrRead(value))
        this.LookAtHolder(function, operands[0]);
      else
        this.Look(function, operands[index], this.Converts(function, value, index, converts));
  }

  /// <summary>Looks at the indices on the way to a row; what is no table is a value like any other.</summary>
  private void LookAtHolder(string function, IrExpr holder) {
    if (this._tables.PlaceOf(function, holder) is null)
      this.Look(function, holder, false);
    else
      this.LookInside(function, holder);
  }

  /// <summary>Whether a value is the length, an element or a row of its first operand.</summary>
  private static bool IsMeasuredOrRead(IrExpr value) => value is IrArrayLength or IrArrayLoad or IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListCount };

  /// <summary>Whether the place of an operand promotes or converts a number.</summary>
  /// <param name="function">The function it stands in.</param>
  /// <param name="value">What the operand belongs to.</param>
  /// <param name="index">Which one it is.</param>
  /// <param name="converts">Whether the place of the value does.</param>
  private bool Converts(string function, IrExpr value, int index, bool converts) => value switch {
    IrBinary { Left: var left, Right: var right, Op: var op } => this.IsOpen(function, op, left, right) && this.IsOpen(function, Turned(op), right, left),
    IrConvert { Type: { IsBigInt: false, IsEnum: false } } or IrUnary => true,
    IrConditional => index == 0 || converts,
    IrArrayLoad or IrCall or IrMethodCall or IrNew or IrInvoke or IrStructNew => true,
    IrIntrinsic { Op: IrIntrinsicOp.RotateLeft or IrIntrinsicOp.RotateRight } => index == 1,
    IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } => true,
    IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListAdd or IrCollectionOp.ListOf or IrCollectionOp.ListSet } => true,
    _ => false
  };

  /// <summary>Whether the numbers decide a comparison of an element with a constant, and not its type, of which compilers warn.</summary>
  private bool IsOpen(string function, IrBinaryOp op, IrExpr element, IrExpr other) {
    if (CppNamedNumbers.Of(other) is not { } bound || this.OfElement(function, element) is not { } narrow)
      return true;

    var (_, least, most) = Types.First(type => type.Type == narrow);
    return op switch {
      IrBinaryOp.Equal or IrBinaryOp.NotEqual => bound >= least && bound <= most,
      IrBinaryOp.Less or IrBinaryOp.GreaterOrEqual => bound > least && bound <= most,
      IrBinaryOp.Greater or IrBinaryOp.LessOrEqual => bound >= least && bound < most,
      _ => true
    };
  }

  /// <summary>The same comparison with its sides exchanged.</summary>
  private static IrBinaryOp Turned(IrBinaryOp op) => op switch {
    IrBinaryOp.Less => IrBinaryOp.Greater,
    IrBinaryOp.LessOrEqual => IrBinaryOp.GreaterOrEqual,
    IrBinaryOp.Greater => IrBinaryOp.Less,
    IrBinaryOp.GreaterOrEqual => IrBinaryOp.LessOrEqual,
    _ => op
  };

}
