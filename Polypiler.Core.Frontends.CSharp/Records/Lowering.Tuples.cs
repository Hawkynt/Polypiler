using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Value tuples (#3105). The names of the elements are no part of the type, so every list of element
/// types is one struct of the module, whose fields take the names the sources agree on. A tuple with an
/// element no struct of the IR holds, a text or a list, is an object of a sealed class (<c>Lowering.HeldTuples.cs</c>).
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The structs and classes made for tuple types, by the types of their elements.</summary>
  private readonly List<(IReadOnlyList<IrType> Elements, IrType Type)> _tuples = [];

  /// <summary>The tuple types the sources write with a name for an element.</summary>
  private readonly List<INamedTypeSymbol> _namedTuples = [];

  /// <summary>Whether the sources write an element of a tuple anywhere.</summary>
  private bool _writesTuples;

  /// <summary>Whether the sources pass an element of a tuple by reference, which the property of a record cannot be.</summary>
  private bool _refersToTuples;

  /// <summary>Finds the names the sources give the elements of tuple types, and whether they write one.</summary>
  private void FindTuples(IEnumerable<(string Path, BoundModel Model, CompilationUnitSyntax Root)> parts) {
    foreach (var (_, semantics, root) in parts)
      foreach (var node in root.DescendantNodes())
        if (node is TupleTypeSyntax written && semantics.GetTypeInfo(written).Type is INamedTypeSymbol { IsTupleType: true } named && named.TupleElements.Any(element => element.IsExplicitlyNamedTupleElement))
          this._namedTuples.Add(named);
        else if (WrittenPlaces(node).Any(place => IsInTuple(semantics, place)))
          (this._writesTuples, this._refersToTuples) = (true, this._refersToTuples || node is ArgumentSyntax);
  }

  /// <summary>The places a node writes: the target of an assignment or each of a deconstruction, what a step steps, a <c>ref</c> or <c>out</c> argument.</summary>
  private static IEnumerable<ExpressionSyntax> WrittenPlaces(SyntaxNode node) => node switch {
    AssignmentExpressionSyntax { Left: TupleExpressionSyntax targets } => targets.Arguments.Select(argument => argument.Expression),
    AssignmentExpressionSyntax assignment => [assignment.Left],
    ArgumentSyntax { RefKindKeyword.RawKind: (int)SyntaxKind.RefKeyword or (int)SyntaxKind.OutKeyword } argument => [argument.Expression],
    ExpressionSyntax expression when StepOf(expression) is { } stepped => [stepped],
    _ => []
  };

  /// <summary>Whether a place is an element of a tuple or lies in one.</summary>
  private static bool IsInTuple(BoundModel semantics, ExpressionSyntax place)
    => Bare(place) is MemberAccessExpressionSyntax member && (IsTupleElement(semantics.GetSymbolInfo(member).Symbol) || IsInTuple(semantics, member.Expression));

  private static bool IsTupleElement(ISymbol? symbol) => symbol is IFieldSymbol { ContainingType.IsTupleType: true };

  /// <summary>The struct or the class a tuple type is, or <see langword="null"/> for any other type.</summary>
  private IrType? TupleType(ITypeSymbol? type, SyntaxNode node) {
    if (type is not INamedTypeSymbol { IsTupleType: true } tuple)
      return null;

    var elements = tuple.TupleElements.Select(element => this.Map(element.Type, node)).ToList();
    if (this._tuples.FirstOrDefault(made => made.Elements.SequenceEqual(elements)).Type is { } known)
      return known;

    var names = this.ElementNames(tuple);
    IrType made;
    if (elements.All(IsElement)) {
      var declared = new IrStructType(this.TupleName(elements), [.. elements.Select((element, index) => new IrField(names[index], element, !this._writesTuples))]) { IsEquatable = !this._refersToTuples && elements.All(IsExact) };
      this._types.Add(declared);
      made = IrType.Struct(declared);
    } else {
      made = this.HeldTuple(elements, names, node);
    }

    this._tuples.Add((elements, made));
    return made;
  }

  /// <summary>Whether a struct of the IR holds an element of a type.</summary>
  private static bool IsElement(IrType element) {
    return IsValue(element) || element is { IsArray: true, Element: { } item } && IsValue(item);

    static bool IsValue(IrType type) => type.IsNumeric || type.IsStruct || type.Representation == IrType.Bool;
  }

  /// <summary>Whether <c>==</c> of C# compares two values as the equality of a struct does, which it does not do with a NaN and with arrays.</summary>
  private static bool IsExact(IrType type) => type.StructType is { } nested ? nested.IsEquatable : !type.IsArray && !type.IsFloat;

  /// <summary>
  /// The names of the fields of a tuple: those of its elements where every tuple type of these element
  /// types that the sources write with names gives the same ones, and <c>Item1</c>, <c>Item2</c>, … elsewhere.
  /// </summary>
  private IReadOnlyList<string> ElementNames(INamedTypeSymbol tuple) {
    var given = this._namedTuples
      .Where(named => model.Compilation.ClassifyCommonConversion(named, tuple).IsIdentity)
      .Select(named => named.TupleElements.Select((element, index) => element.IsExplicitlyNamedTupleElement ? element.Name : ItemName(index)).ToList())
      .ToList();
    return given is [var first, .. var others] && others.All(first.SequenceEqual) ? first : [.. tuple.TupleElements.Select((_, index) => ItemName(index))];
  }

  private static string ItemName(int index) => $"Item{index + 1}";

  /// <summary>The name of the struct of a tuple, after the types of its elements; one no type or member of the sources and no type of the module has.</summary>
  private string TupleName(IEnumerable<IrType> elements) {
    var name = $"Tuple_{string.Join('_', elements)}";
    name = string.Concat(name.Select(letter => char.IsAsciiLetterOrDigit(letter) ? letter : '_'));
    while (this._types.Any(type => type.Name == name) || model.Compilation.ContainsSymbolsWithName(name, SymbolFilter.Type | SymbolFilter.Member))
      name += "_";

    return name;
  }

  /// <summary>Whether a type is one made for a tuple type, a struct or a class.</summary>
  private bool IsTuple(IrType type) => this._tuples.Exists(made => made.Type == type);

  /// <summary>The fields of the struct or the class of a tuple, one per element.</summary>
  private static IReadOnlyList<IrField> TupleFields(IrType type) => type.Declaration!.Fields;

  /// <summary>The field of a tuple an element is, by the position its name <c>Item1</c>, <c>Item2</c>, … states.</summary>
  private IrField TupleField(IFieldSymbol element, SyntaxNode node)
    => TupleFields(this.Map(element.ContainingType, node))[int.Parse(element.CorrespondingTupleField!.Name.AsSpan("Item".Length), CultureInfo.InvariantCulture) - 1];

  /// <summary><c>(x, y)</c>: the struct or object made of its elements, each converted to the type the element has where the literal stands.</summary>
  private IrExpr TupleValue(TupleExpressionSyntax literal, ITypeSymbol? target) {
    var type = this.Map(target, literal);
    var made = this.TupleOf(literal, type.Underlying ?? type, argument => this.Value(argument));
    return type.IsOptional ? new IrSome(made) : made;
  }

  private IrExpr TupleOf(TupleExpressionSyntax literal, IrType type, Func<ExpressionSyntax, IrExpr> value, bool trap = false)
    => MadeTuple(type, [.. literal.Arguments.Select((argument, index) => this.Converted(value(argument.Expression), TupleFields(type)[index].Type, trap))]);

  private static IrExpr MadeTuple(IrType type, IReadOnlyList<IrExpr> values)
    => type.ClassType is { } held ? new IrNew(type, held.Constructors[0], values) : new IrStructNew(type, values);

  /// <summary><c>((byte, byte))(x, y)</c>: each element converted from the type it has itself, which traps in a checked context.</summary>
  private IrExpr TupleCast(TupleExpressionSyntax literal, IrType type, bool trap) {
    return this.TupleOf(literal, type, Own, trap);

    IrExpr Own(ExpressionSyntax element) {
      if (model.GetTypeInfo(element).Type is not { } own)
        return this.Value(element);

      var natural = this.Map(own, element);
      return Bare(element) is TupleExpressionSyntax inner ? this.TupleCast(inner, natural, false) : natural.IsNumeric ? this.Natural(element, natural) : this.Value(element);
    }
  }

  /// <summary>
  /// A literal whose elements take steps that are stores of their own, <c>(data[pos++], pos)</c>: the
  /// elements one after the other in front of the statement; <see langword="null"/> for any other value.
  /// </summary>
  private IrExpr? TupleInFront(ExpressionSyntax value, List<IrStmt> into) {
    if (Bare(value) is not TupleExpressionSyntax literal || !this.TakesStep(literal) || this.Map(model.GetTypeInfo(literal).ConvertedType, literal) is not { IsOptional: false } type)
      return null;

    var outer = this._moving;
    var moving = this.EffectsOf(literal).Variables;
    var made = this.TupleOf(literal, type, element => {
      this.StepsInFront(element, into);
      this._moving = moving;
      var taken = this.Once(this.Value(element), into);
      this._moving = outer;
      return taken;
    });
    return made;
  }

  /// <summary>A tuple converted to one of other element types, element by element; the tuple is evaluated once.</summary>
  private IrExpr ConvertedTuple(IrExpr tuple, IrType type, bool trap) {
    var (first, again) = this.Bound(tuple);
    var fields = TupleFields(tuple.Type);
    return MadeTuple(type, [.. fields.Zip(TupleFields(type), (from, to) => this.Converted(new IrFieldLoad(ReferenceEquals(from, fields[0]) ? first : again, from), to.Type, trap))]);
  }

  /// <summary>
  /// <c>t == u</c> and <c>t != u</c> of tuples. C# compares element by element in the type both promote to, which for
  /// two tuples of the same types is the same as comparing them unconverted.
  /// </summary>
  private IrExpr? TupleEquality(BinaryExpressionSyntax binary) {
    if (model.GetTypeInfo(binary.Left).Type is not INamedTypeSymbol { IsTupleType: true } left || model.GetTypeInfo(binary.Right).Type is not INamedTypeSymbol { IsTupleType: true } right)
      return null;

    var type = this.Map(left, binary.Left);
    var isAlike = type == this.Map(right, binary.Right);
    return this.Equality(binary.IsKind(SyntaxKind.EqualsExpression) ? IrBinaryOp.Equal : IrBinaryOp.NotEqual, Operand(binary.Left), Operand(binary.Right), binary);

    IrExpr Operand(ExpressionSyntax operand)
      => !isAlike ? this.Value(operand) : Bare(operand) is TupleExpressionSyntax literal ? this.TupleOf(literal, type, this.Value) : this.Natural(operand, type);
  }

}
