using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Records with a field the IR's record does not hold (#4406): a string, a collection of more than numbers, an array of
/// anything else, a delegate, a memory, a tuple of objects, a struct that may be missing, or another such record; and records that write their own <c>Equals</c>. Each
/// is a class like any other, and a function of the module compares two of them as C# defines it: the same reference, or
/// both present and every field equal. Where a field has no comparison here, the comparison of two such records is refused.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The records that compare by a function of their own.</summary>
  private readonly HashSet<INamedTypeSymbol> _ownEquality = new(SymbolEqualityComparer.Default);

  /// <summary>The functions that compare them, by the class, in the order they were asked for.</summary>
  private readonly Dictionary<IrClassType, IrFunction?> _equalities = [];

  /// <summary>Decides for every record of the files which of the two it is, before a field of one is declared.</summary>
  private void FindOwnEqualities(IEnumerable<(string Path, BoundModel Model, TypeDeclarationSyntax Type)> classes) {
    var records = classes.Where(entry => entry.Type is RecordDeclarationSyntax).Select(entry => entry.Model.GetDeclaredSymbol(entry.Type)!).Where(record => !record.IsGenericType).ToHashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
    List<INamedTypeSymbol> found = [.. records.Where(record => EqualsOf(record) is not null || FieldTypes(record).Any(type => IsHeldByClassesOnly(type) || type is INamedTypeSymbol named && this._heldStructs.Contains(named)))];
    // A record that holds one of them is one itself.
    while (found.Count > 0) {
      this._ownEquality.UnionWith(found);
      records.ExceptWith(found);
      found = [.. records.Where(record => FieldTypes(record).Any(type => type is INamedTypeSymbol named && this._ownEquality.Contains(named)))];
    }
  }

  /// <summary>The types of the fields of an object, those behind its automatic properties among them.</summary>
  private static IEnumerable<ITypeSymbol> FieldTypes(INamedTypeSymbol type) => type.GetMembers().OfType<IFieldSymbol>().Where(field => !field.IsStatic).Select(field => field.Type);

  /// <summary>Whether a field of a type is one of classes only: the IR's record has none, for not every target compares it as .NET does.</summary>
  private static bool IsHeldByClassesOnly(ITypeSymbol type) => type switch {
    ITypeSymbol { SpecialType: SpecialType.System_String } or { TypeKind: TypeKind.Delegate } => true,
    IArrayTypeSymbol { Rank: 1, ElementType: var element } => !IsNumberOrEnum(element),
    INamedTypeSymbol { IsTupleType: true } tuple => tuple.TupleElements.Any(element => !element.Type.IsUnmanagedType),
    INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [var held] } => held is not { TypeKind: TypeKind.Enum } and { SpecialType: SpecialType.None },
    INamedTypeSymbol { IsGenericType: true } named when CollectionName(named) is not null => !IsNumberOrEnum(named.TypeArguments[^1]),
    INamedTypeSymbol { MetadataName: "Memory`1" or "ReadOnlyMemory`1", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } => true,
    _ => false
  };

  private static bool IsNumberOrEnum(ITypeSymbol type) => type.TypeKind is TypeKind.Enum or TypeKind.TypeParameter || type.SpecialType is >= SpecialType.System_Char and <= SpecialType.System_Double and not SpecialType.System_Decimal;

  /// <summary>The <c>Equals(R)</c> a record writes itself, which its operators call; <see langword="null"/> for one the compiler makes.</summary>
  private static IMethodSymbol? EqualsOf(INamedTypeSymbol record) => record.GetMembers("Equals").OfType<IMethodSymbol>()
    .FirstOrDefault(method => method is { IsImplicitlyDeclared: false, Parameters: [{ Type: var other }] } && SymbolEqualityComparer.Default.Equals(other, record));

  /// <summary>The same as a method of the class; <see langword="null"/> for none.</summary>
  private IrMethod? EqualsOf(IrClassType type) => this._ownEquality.FirstOrDefault(record => this._classes.GetValueOrDefault(record) == type) is { } record && EqualsOf(record) is { } written ? this._methods.GetValueOrDefault(written) : null;

  /// <summary>Whether a class is a record, however it compares.</summary>
  private bool IsRecordClass(INamedTypeSymbol type) => this.ClassOf(type) is { IsRecord: true } || this._ownEquality.Contains(type);

  /// <summary>Whether the objects of a type compare by a function of their own.</summary>
  private bool HasOwnEquality(IrType type) => type.ClassType is { } owner && this.HasOwnEquality(owner);

  private bool HasOwnEquality(IrTypeDeclaration type) => this._ownEquality.Any(record => this._classes.GetValueOrDefault(record) == type);

  /// <summary>The comparison of two records by the function of their class; <see langword="null"/> for records the IR compares.</summary>
  private IrExpr? OwnEquality(IrExpr left, IrExpr right, SyntaxNode node) {
    if (!this.HasOwnEquality(left.Type))
      return null;

    if (left is IrNull || right is IrNull)
      return new IrReferenceEquals(left, right);

    this.RequireEquality(left.Type.ClassType!, node, []);
    this._equalities.TryAdd(left.Type.ClassType!, null);
    return new IrCall(this.EqualityName(left.Type.ClassType!), IrType.Bool, [left, right]);
  }

  /// <summary><c>a.Equals(b)</c>, which throws for an <c>a</c> that is <c>null</c>, as reading a field of it does; <see langword="null"/> for records the IR compares.</summary>
  private IrExpr? OwnEquals(IrExpr left, IrExpr right, SyntaxNode node) {
    if (!this.HasOwnEquality(left.Type))
      return null;

    var type = left.Type.ClassType!;
    this.RequireEquality(type, node, []);
    this._equalities.TryAdd(type, null);
    if (left is IrNew || this.IsHeldStruct(left.Type))
      return new IrCall(this.EqualityName(type), IrType.Bool, [left, right]);

    IrLocal a = new("a", left.Type), b = new("b", left.Type);
    var name = this.NameOf($"{type.Name}_EqualTo");
    this._equalTo.TryAdd(type, new(name, false, IrType.Bool, [a, b], [], new IrBlock([
      new IrExprStmt(new IrFieldLoad(new IrLocalRef(a), type.Fields.FirstOrDefault(field => field.Type.IsNumeric) ?? type.Fields[0])), new IrReturn(new IrCall(this.EqualityName(type), IrType.Bool, [new IrLocalRef(a), new IrLocalRef(b)]))
    ])));
    return new IrCall(name, IrType.Bool, [left, right]);
  }

  /// <summary>The functions <c>Equals</c> is where its receiver may be <c>null</c>, by the class.</summary>
  private readonly Dictionary<IrClassType, IrFunction> _equalTo = [];

  /// <summary>The names of these functions, no other function of the module has one of them.</summary>
  private readonly Dictionary<string, string> _equalityNames = [];

  private string EqualityName(IrClassType type) => this.NameOf($"{type.Name}_Equals");

  private string NameOf(string wanted) => this._equalityNames.TryGetValue(wanted, out var name) ? name : this._equalityNames[wanted] = this.Unused(wanted);

  /// <summary>Refuses the comparison of two records of which a field has none, its own or one of a record it holds.</summary>
  private void RequireEquality(IrClassType type, SyntaxNode node, HashSet<IrClassType> seen) {
    if (!seen.Add(type) || this.EqualsOf(type) is not null)
      return;

    foreach (var field in type.Fields)
      if (this.HasOwnEquality(field.Type))
        this.RequireEquality(field.Type.ClassType!, node, seen);
      else if (!this.IsComparable(field.Type))
        throw new UnsupportedException(node, $"the equality of {type.Name}, whose field {field.Name} has the type {field.Type}");
  }

  /// <summary>Whether two values of a field are compared here as <c>EqualityComparer&lt;T&gt;.Default</c> compares them.</summary>
  private bool IsComparable(IrType type) => type switch {
    { IsOptional: true, Underlying: { } held } => !held.IsStruct && this.IsComparable(held),
    { StructType: { } value } => value.IsEquatable && !this.HoldsTime(type, []),
    // The object behind an interface may be a record.
    { IsObject: true } => type.InterfaceType is null && !this.IsHeldTuple(type) && !(this.IsHeldStruct(type) && type.ClassType is { IsRecord: false }) && !this.HoldsTime(type, []),
    _ => type.IsNumeric || type.Representation == IrType.Bool || type.IsString || type.IsArray || type.IsCollection
  };

  /// <summary>
  /// The functions that compare the records the module compares, and those of the public ones whose fields every target
  /// compares, which are the equality of the class for its callers.
  /// </summary>
  private IEnumerable<IrFunction> OwnEqualities() {
    foreach (var type in this._ownEquality.Select(record => this._classes.GetValueOrDefault(record)).OfType<IrClassType>().Where(type => type is { Visibility: IrVisibility.Public, HasMembers: true } && this.IsComparedAnywhere(type, [])))
      this._equalities.TryAdd(type, null);

    // The comparison of a record asks for the ones of the records it holds.
    while (this._equalities.FirstOrDefault(entry => entry.Value is null).Key is { } next)
      this._equalities[next] = this.EqualityOf(next);

    foreach (var type in this._equalities.Keys.Where(type => type is { Visibility: IrVisibility.Public, HasMembers: true } && this.EqualsOf(type) is null))
      type.DefineValue(this.EqualityName(type), [.. type.Fields.Where(field => field.Type.IsInteger || field.Type.Representation == IrType.Bool || field.Type.IsString)], null);

    return this._equalities.Values.OfType<IrFunction>().Concat(this._equalTo.Values);
  }

  /// <summary>Whether every field compares, and none by the identity of an array or a collection, which not every target has.</summary>
  private bool IsComparedAnywhere(IrClassType type, HashSet<IrClassType> seen) => !seen.Add(type) || this.EqualsOf(type) is null && type.Fields.All(field => this.HasOwnEquality(field.Type) ? this.IsComparedAnywhere(field.Type.ClassType!, seen) : this.IsComparable(field.Type) && !field.Type.IsArray && !field.Type.IsCollection);

  /// <summary><c>ReferenceEquals(a, b) || a is not null &amp;&amp; b is not null &amp;&amp; a.F == b.F &amp;&amp; …</c>, or with the <c>a.Equals(b)</c> the record writes.</summary>
  private IrFunction EqualityOf(IrClassType type) {
    var self = IrType.Object(type);
    IrLocal a = new("a", self), b = new("b", self);
    IEnumerable<IrExpr> compared = this.EqualsOf(type) is { } written ? [new IrMethodCall(IrType.Bool, written, new IrLocalRef(a), [new IrLocalRef(b)])]
      : type.Fields.Select(field => this.Same(field.Type, () => new IrFieldLoad(new IrLocalRef(a), field), () => new IrFieldLoad(new IrLocalRef(b), field))).Prepend(IsPresent(b));
    var equal = compared.Prepend(IsPresent(a)).Aggregate((all, next) => new IrBinary(IrBinaryOp.LogicalAnd, all, next));
    return new(this.EqualityName(type), false, IrType.Bool, [a, b], [], new IrBlock([
      new IrReturn(new IrBinary(IrBinaryOp.LogicalOr, new IrReferenceEquals(new IrLocalRef(a), new IrLocalRef(b)), equal))
    ]));

    IrExpr IsPresent(IrLocal value) => Not(new IrReferenceEquals(new IrLocalRef(value), new IrNull(self)));
  }

  /// <summary>Whether two values of a field are equal: a <c>NaN</c> equals a <c>NaN</c>, a missing value a missing one, and an object that is no record itself alone.</summary>
  private IrExpr Same(IrType type, System.Func<IrExpr> left, System.Func<IrExpr> right) {
    if (type is { IsOptional: true, Underlying: { } held })
      return new IrConditional(new IrIsNone(left()), new IrIsNone(right()), new IrBinary(IrBinaryOp.LogicalAnd, Not(new IrIsNone(right())), this.Same(held, () => Held(left()), () => Held(right()))));

    if (this.HasOwnEquality(type)) {
      this._equalities.TryAdd(type.ClassType!, null);
      return new IrCall(this.EqualityName(type.ClassType!), IrType.Bool, [left(), right()]);
    }

    return type switch {
      IrType { IsString: true } => Str(IrIntrinsicOp.StrEquals, IrType.Bool, left(), right()),
      IrType { IsFloat: true } => new IrGenericEquals(left(), right()),
      IrType { StructType: not null } or { ClassType.IsRecord: true } => new IrStructEquals(left(), right()),
      IrType { IsObject: true } or { IsArray: true } or { IsCollection: true } => new IrReferenceEquals(left(), right()),
      _ => new IrBinary(IrBinaryOp.Equal, Compared(left()), Compared(right()))
    };
  }

}
