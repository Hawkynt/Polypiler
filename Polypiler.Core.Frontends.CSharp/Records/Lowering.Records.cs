using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The structs of a file: <c>struct</c>, <c>readonly struct</c>, <c>record struct</c> and
/// <c>readonly record struct</c>, at the top of the file or nested in the static class. A struct has
/// fields; an automatic property is one, and so is a parameter of the primary constructor a member uses. A constructor
/// that gives every field a parameter or a constant is the value it builds, any other a function (<see cref="StructMakers"/>).
/// Its other members are functions of the module (<see cref="StructFunctions"/>), its operators among them. A record struct has
/// its positional parameters and the equality the compiler gives it.
/// </summary>
internal sealed partial class Lowering {

  private readonly Dictionary<INamedTypeSymbol, IrStructType> _structs = new(SymbolEqualityComparer.Default);
  private readonly Dictionary<ISymbol, IrField> _fields = new(SymbolEqualityComparer.Default);
  private readonly Dictionary<IMethodSymbol, IReadOnlyList<FieldSource>> _constructors = new(SymbolEqualityComparer.Default);
  private readonly List<IrTypeDeclaration> _types = [];

  /// <summary>Where a constructor takes the value of one field from: a parameter by its position, or a constant.</summary>
  /// <param name="Parameter">The position of the parameter, or -1.</param>
  /// <param name="Constant">The constant, converted to the type of the field, when there is no parameter.</param>
  private sealed record FieldSource(int Parameter, IrExpr? Constant);

  /// <summary>Whether a member declares a struct or a record struct.</summary>
  private static bool IsStruct(MemberDeclarationSyntax member)
    => member is StructDeclarationSyntax or RecordDeclarationSyntax { ClassOrStructKeyword.RawKind: (int)SyntaxKind.StructKeyword };

  /// <summary>
  /// Declares the structs of every file: first a type for each, so that a field may have the type of
  /// a struct declared later, then their fields and constructors.
  /// </summary>
  private void DeclareStructs(IReadOnlyList<(string Path, BoundModel Model, TypeDeclarationSyntax Type)> structs) {
    var names = new HashSet<string>();
    foreach (var (file, semantics, type) in structs) {
      path = file;
      model = semantics;
      var symbol = semantics.GetDeclaredSymbol(type)!;
      IrStructLayout? layout = null;
      try {
        layout = LayoutOf(symbol, type);
      } catch (UnsupportedException unsupported) {
        this.Report(unsupported);
      }

      var declared = new IrStructType(this.TypeName(symbol)) { IsEquatable = type is RecordDeclarationSyntax, Layout = layout };
      this._structs[symbol] = declared;
      this._types.Add(declared);
      if (!names.Add(declared.Name))
        this.Report(new UnsupportedException(type, $"a second struct named {symbol.Name}"));
      else if (this._enums.Values.Any(named => named.Name == declared.Name))
        this.Report(new UnsupportedException(type, $"a second type named {symbol.Name}"));
    }

    foreach (var (file, semantics, type) in structs) {
      path = file;
      model = semantics;
      var declared = this._structs[semantics.GetDeclaredSymbol(type)!];
      try {
        this.Struct(type, declared);
      } catch (UnsupportedException unsupported) {
        this.Report(unsupported);
        // A struct that is refused still has a type, so that its uses do not report it again.
        if (!declared.IsDefined)
          declared.Define([]);
      }
    }
  }

  private void Struct(TypeDeclarationSyntax type, IrStructType declared) {
    foreach (var modifier in type.Modifiers)
      if (modifier.Kind() is not (SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ReadOnlyKeyword))
        throw new UnsupportedException(type, $"a {modifier.Text} struct");

    if (type.AttributeLists.SelectMany(list => list.Attributes).FirstOrDefault(attribute => !IsLayoutAttribute(attribute)) is { } attribute)
      throw new UnsupportedException(attribute, $"the attribute {attribute.Name}");

    if (type.TypeParameterList is not null)
      throw new UnsupportedException(type.TypeParameterList, "a generic struct");

    this.StructInterfaces(type);

    var readOnly = type.Modifiers.Any(SyntaxKind.ReadOnlyKeyword);
    var fields = new List<IrField>();
    var symbol = model.GetDeclaredSymbol(type)!;
    if (type is StructDeclarationSyntax { ParameterList: not null } primary)
      this.KeptParameters(primary, symbol, fields);

    var positional = (type as RecordDeclarationSyntax)?.ParameterList;
    foreach (var parameter in positional?.Parameters ?? []) {
      if (parameter.Modifiers.Count > 0 || parameter.AttributeLists.Count > 0)
        throw new UnsupportedException(parameter, "a positional parameter with a modifier or an attribute");

      var property = symbol.GetMembers(parameter.Identifier.Text).OfType<IPropertySymbol>().Single();
      if (property.DeclaringSyntaxReferences[0].GetSyntax() is not PropertyDeclarationSyntax written)
        this.AddField(fields, property, property.Type, parameter, readOnly);
      else if (declared.Layout is not null || !IsAutomatic(written))
        throw new UnsupportedException(written, $"{Describe(written)} in place of a parameter");
      else
        this.AutomaticProperty(written, fields, readOnly);
    }

    foreach (var member in type.Members)
      if (member is FieldDeclarationSyntax field && !IsShared(field))
        this.InstanceField(field, fields, readOnly);
      else if (member is PropertyDeclarationSyntax property && !IsShared(property) && IsAutomatic(property) && !this._fields.ContainsKey(model.GetDeclaredSymbol(property)!))
        this.AutomaticProperty(property, fields, readOnly);

    declared.Define(fields);
    foreach (var member in type.Members)
      if (member is OperatorDeclarationSyntax or ConversionOperatorDeclarationSyntax)
        this.DeclareStructOperator((BaseMethodDeclarationSyntax)member);
      else if (member is not (FieldDeclarationSyntax or ConstructorDeclarationSyntax) && !(member is PropertyDeclarationSyntax property && !IsShared(property) && IsAutomatic(property)))
        RefuseStructMember(member);

    this.StructConstructors(type, symbol, declared);
    this._structParts.Add((path, model, type));
  }

  private void InstanceField(FieldDeclarationSyntax member, List<IrField> fields, bool readOnly) {
    foreach (var modifier in member.Modifiers)
      if (modifier.Kind() is not (SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ReadOnlyKeyword))
        throw new UnsupportedException(member, $"a {modifier.Text} field of a struct");

    foreach (var variable in member.Declaration.Variables) {
      var symbol = (IFieldSymbol)model.GetDeclaredSymbol(variable)!;
      this.AddField(fields, symbol, symbol.Type, member.Declaration.Type, readOnly || symbol.IsReadOnly, variable.Initializer);
    }
  }

  private void AddField(List<IrField> fields, ISymbol symbol, ITypeSymbol type, SyntaxNode node, bool readOnly, EqualsValueClauseSyntax? initializer = null) {
    var field = new IrField(symbol.Name, this.FieldType(type, node), readOnly);
    this._fields[symbol] = field;
    this._symbolOf[field] = symbol;
    if (initializer is not null)
      this._initial[field] = initializer.Value;

    fields.Add(field);
  }

  /// <summary>What a diagnostic calls a member of a struct that is not a field or a constructor.</summary>
  private static string Describe(MemberDeclarationSyntax member) => member switch {
    MethodDeclarationSyntax method => $"the method {method.Identifier.Text} of a struct",
    PropertyDeclarationSyntax property => $"the property {property.Identifier.Text} of a struct",
    OperatorDeclarationSyntax or ConversionOperatorDeclarationSyntax => "an operator of a struct",
    BaseTypeDeclarationSyntax => "a type nested in a struct",
    IndexerDeclarationSyntax => "the indexer of a struct",
    _ => $"a {member.Kind()} of a struct"
  };

  /// <summary>The type of a field: a truth value, a number, either of them that may be absent, a struct, or an array of numbers. A type no struct of the IR holds is refused.</summary>
  private IrType FieldType(ITypeSymbol type, SyntaxNode node) {
    var mapped = this.Map(type, node);
    if (mapped.Element is { IsStruct: true })
      throw new UnsupportedException(node, $"an array of {mapped.Element} as a field");

    return IsHeld(mapped) || mapped is { IsOptional: true, Underlying: { } value } && IsHeld(value) && !value.IsStruct || mapped is { IsMemory: false, IsView: false, Element.IsNumeric: true }
      ? mapped
      : throw new UnsupportedException(node, $"a field of the type {type.ToDisplayString()} of a struct");

    static bool IsHeld(IrType type) => type.IsStruct || type.IsNumeric || type.Representation == IrType.Bool;
  }

  /// <summary>
  /// Where a constructor takes each field from whose every statement gives one field a parameter or a constant, and every
  /// field a value exactly once; <see langword="null"/> for one that does anything else. Calls of it become an <see cref="IrStructNew"/>.
  /// </summary>
  private List<FieldSource>? PlainSources(ConstructorDeclarationSyntax constructor, IrStructType declared) {
    IEnumerable<SyntaxNode> statements = constructor.ExpressionBody is { } body ? [body.Expression] : constructor.Body!.Statements;
    var sources = new FieldSource?[declared.Fields.Count];
    foreach (var statement in statements) {
      if ((statement is ExpressionStatementSyntax { Expression: var inner } ? inner : statement) is not AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } assignment
          || assignment.Left is not (IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax })
          || this.FieldOf(assignment.Left) is not { } field
          || this.SourceOf(assignment.Right, field.Type, model.GetDeclaredSymbol(constructor)!.ContainingType) is not { } source)
        return null;

      var index = declared.Fields.ToList().IndexOf(field);
      if (sources[index] is not null)
        return null;

      sources[index] = source;
    }

    return sources.Contains(null) ? null : [.. sources.Select(source => source!)];
  }

  /// <summary>The struct a field of the subset belongs to, as a member access names it, or <see langword="null"/>.</summary>
  private IrField? FieldOf(ExpressionSyntax access) => model.GetSymbolInfo(access).Symbol switch {
    { } element when IsTupleElement(element) => this.TupleField((IFieldSymbol)element, access),
    { } symbol => this.AccessedField(symbol, access),
    _ => null
  };

  /// <summary>
  /// <c>new T(…)</c>, <c>new T()</c>, <c>new()</c> and <c>new T { F = v }</c> of a struct. The
  /// parameterless form is the default value; a constructor is inlined into the value it builds.
  /// </summary>
  private IrExpr Creation(BaseObjectCreationExpressionSyntax creation, IrType type) {
    var arguments = creation.ArgumentList?.Arguments ?? [];
    if (creation.Initializer is { } initializer) {
      if (arguments.Count > 0)
        throw new UnsupportedException(creation, "a constructor call with an object initializer");

      return this.Built(type, this.Entries(initializer), creation);
    }

    var constructor = (IMethodSymbol)model.GetSymbolInfo(creation).Symbol!;
    if (constructor.IsImplicitlyDeclared && constructor.Parameters.Length == 0)
      return this.Default(type, creation);

    return this.Made(type, constructor, arguments, creation);
  }

  /// <summary>What a constructor makes of its arguments: the value it builds, or a call of the function it is.</summary>
  private IrExpr Made(IrType type, IMethodSymbol constructor, IReadOnlyList<ArgumentSyntax> arguments, SyntaxNode creation) {
    var values = this.Arguments(constructor, arguments, creation);
    if (this._makers.TryGetValue(constructor, out var maker))
      return new IrCall(maker.Name, type, values);

    // The struct or its constructor was refused: that is reported, and the module is never used.
    if (!this._constructors.TryGetValue(constructor, out var sources) || sources.Count != type.StructType!.Fields.Count)
      return new IrStructNew(type, []);

    var fields = type.StructType!.Fields;
    var taken = sources.Where(source => source.Parameter >= 0).Select(source => source.Parameter).ToList();
    // The arguments are evaluated left to right, the fields of the IR in declaration order: where the
    // two orders differ or an argument is not used, only arguments without effects can be moved.
    var inOrder = taken.SequenceEqual(Enumerable.Range(0, values.Count));
    if (!inOrder && !values.All(Simple))
      throw new UnsupportedException(creation, "a constructor call whose arguments the constructor does not take in field order");

    return new IrStructNew(type, [.. sources.Select((source, index) => source.Constant ?? Convert(values[source.Parameter], fields[index].Type))]);
  }

  /// <summary>The fields an object initializer gives values, in source order.</summary>
  private List<(IrField Field, ExpressionSyntax Value)> Entries(InitializerExpressionSyntax initializer) {
    var entries = new List<(IrField Field, ExpressionSyntax Value)>();
    foreach (var expression in initializer.Expressions) {
      if (expression is not AssignmentExpressionSyntax { Left: IdentifierNameSyntax target } entry || this.FieldOf(target) is not { } field)
        throw new UnsupportedException(expression, "an object initializer entry other than a field and its value");

      if (entry.Right is InitializerExpressionSyntax)
        throw new UnsupportedException(entry.Right, "a nested object initializer");

      entries.Add((field, entry.Right));
    }

    return entries;
  }

  /// <summary>
  /// An object initializer where it stands inside an expression: the value built from all fields at
  /// once, every field the initializer leaves out at its default. The entries are evaluated in
  /// source order and the fields in declaration order, so where the two differ only values without
  /// effects can stand.
  /// </summary>
  private IrExpr Built(IrType type, List<(IrField Field, ExpressionSyntax Value)> entries, SyntaxNode node) {
    var fields = type.StructType!.Fields;
    var values = entries.Select(entry => Convert(this.Value(entry.Value), entry.Field.Type)).ToList();
    var positions = entries.Select(entry => fields.ToList().IndexOf(entry.Field)).ToList();
    if (!IsInFieldOrder(type, entries) && !values.All(Simple))
      throw new UnsupportedException(node, "an object initializer with effects in an order other than that of the fields");

    return new IrStructNew(type, [.. fields.Select((field, index) => positions.IndexOf(index) is var at and >= 0 ? values[at] : this.Zero(field.Type, node))]);
  }

  /// <summary>
  /// Lowers the value of a declaration, an assignment or a <c>return</c>. An object initializer of a
  /// struct is, as C# defines it, the default value with the entries stored into it one after the
  /// other: into the variable a declaration declares - the stores then follow the declaration -
  /// otherwise into a temporary declared in front of the statement.
  /// </summary>
  private (IrExpr Value, List<IrStmt> After) Initialized(ExpressionSyntax value, List<IrStmt> into, IrLocal? declared = null) {
    if (this.ChainValue(value, into) is { } assigned)
      return (assigned, []);

    if (this.TupleInFront(value, into) is { } tuple)
      return (tuple, []);

    if (this.CollectionInitialized(value, into, declared) is { } collection)
      return collection;

    if (value is BaseObjectCreationExpressionSyntax { Initializer: { } entries } made && this.ClassOf(model.GetTypeInfo(made).Type) is { } owner)
      return this.ObjectInitialized(made, entries, IrType.Object(owner), into, declared);

    if (value is not BaseObjectCreationExpressionSyntax { Initializer: { } initializer } creation
        || creation.ArgumentList is { Arguments.Count: > 0 }
        || this.Map(model.GetTypeInfo(creation).Type, creation) is not { IsStruct: true } type)
      return (this.Value(value), []);

    // A read-only field is given its value where the struct is made. So is a struct the compiler converts on its way, to
    // its nullable type or by an operator of the source (#4231), unless the entries stand in another order than the fields.
    var entered = this.Entries(initializer);
    var info = model.GetTypeInfo(creation);
    var isConverted = !SymbolEqualityComparer.Default.Equals(info.Type, info.ConvertedType);
    if (entered.Any(entry => entry.Field.IsReadOnly) || isConverted && !(IsNullableValue(info.ConvertedType) && this.ConversionInserted(creation) is null && !IsInFieldOrder(type, entered)))
      return (this.Value(creation), []);

    var start = this.Default(type, creation);
    if (isConverted)
      declared = null;

    var target = declared ?? this.Local($"$t{this._localBase + this._locals.Count}", type);
    var stores = entered
      .Select(entry => (IrStmt)new IrFieldStore(new IrLocalRef(target), entry.Field, Convert(this.Value(entry.Value), entry.Field.Type)))
      .ToList();
    if (declared is not null)
      return (start, stores);

    into.Add(new IrDeclare(target, start));
    into.AddRange(stores);
    var filled = new IrLocalRef(target);
    return (isConverted ? this.Converted(filled, this.Map(info.ConvertedType, creation)) : filled, []);
  }

  /// <summary>Whether the entries of an object initializer stand in the order of the fields they give values.</summary>
  private static bool IsInFieldOrder(IrType type, List<(IrField Field, ExpressionSyntax Value)> entries) {
    var fields = type.StructType!.Fields.ToList();
    var positions = entries.ConvertAll(entry => fields.IndexOf(entry.Field));
    return positions.SequenceEqual(positions.Order());
  }

  /// <summary>The default value of a struct type, which one with a field of an array type has none of.</summary>
  private IrExpr Default(IrType type, SyntaxNode node)
    => type.StructType!.HasDefault ? new IrStructDefault(type) : throw new UnsupportedException(node, $"the default value of {type}, which has a field of an array type");

  /// <summary>The zero of a field's type: a constant, or the default of a struct.</summary>
  private IrExpr Zero(IrType type, SyntaxNode node)
    => type.IsStruct ? this.Default(type, node) : type.IsArray ? throw new UnsupportedException(node, $"an object initializer that leaves an array field without a value") : new IrConst(type, 0);

  /// <summary>Whether an expression can be evaluated in another order without a difference: a constant, a variable or a field of one.</summary>
  private static bool Simple(IrExpr expression) => expression switch {
    IrConst or IrConstRef or IrLocalRef or IrStructDefault => true,
    IrFieldLoad load => !load.Target.Type.IsObject && Simple(load.Target),
    IrConvert conversion => conversion.Contract == IrConversion.Wrap && Simple(conversion.Operand),
    _ => false
  };

  /// <summary>
  /// A place a field is written in: a variable, an array element or a field of a place. When the
  /// place is also read, an array and an index that are more than a variable or a constant are
  /// evaluated once.
  /// </summary>
  private IrExpr Place(ExpressionSyntax expression, List<IrStmt> into, bool alsoRead) {
    // A struct field of an object is a place in the object, which the reference reaches.
    if (this.ClassOf(model.GetTypeInfo(expression).Type) is not null)
      return alsoRead ? this.Once(this.Value(expression), into) : this.Value(expression);

    switch (expression) {
      case ParenthesizedExpressionSyntax parenthesized:
        return this.Place(parenthesized.Expression, into, alsoRead);
      case IdentifierNameSyntax when this.Value(expression) is IrLocalRef or IrRefLoad:
        return this.Value(expression);
      case ElementAccessExpressionSyntax { ArgumentList.Arguments.Count: 1 } element:
        var (array, index) = this.Written(this.Written(element.Expression), element, into, alsoRead);
        return new IrArrayLoad(array, index);
      case MemberAccessExpressionSyntax member when this._making is not null && this.CursorVariable(member) is { } variable:
        return new IrLocalRef(variable);
      case MemberAccessExpressionSyntax member when this.FieldOf(member) is { } field:
        return new IrFieldLoad(this.Place(member.Expression, into, alsoRead), field);
      default:
        throw new UnsupportedException(expression, $"a field written of {expression.Kind()}");
    }
  }

  /// <summary>
  /// A method called on a struct other than <c>Equals(T)</c> of a record struct - <c>ToString</c>,
  /// <c>GetHashCode</c>, <c>Equals(object)</c> - by the type that declares it and its name, or
  /// <see langword="null"/>. It is named before its result, which may be no type of the subset, is looked at.
  /// </summary>
  private string? MemberOfStruct(ExpressionSyntax expression)
    => expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } call
      && model.GetTypeInfo(access.Expression).Type is INamedTypeSymbol receiver && (receiver.IsTupleType || this._structs.ContainsKey(receiver))
      && model.GetSymbolInfo(call).Symbol is IMethodSymbol method && !this._qualified.ContainsKey(method.OriginalDefinition)
      && !(!receiver.IsTupleType && method is { Name: "Equals", Parameters: [{ Type: var other }] } && SymbolEqualityComparer.Default.Equals(other, receiver))
        ? $"{(receiver.IsTupleType ? receiver.ToDisplayString() : method.ContainingType.Name)}.{method.Name}"
        : null;

  /// <summary>
  /// <c>==</c> and <c>!=</c> of two values of a record struct, which compare field by field; a plain
  /// struct has no such operator.
  /// </summary>
  private IrExpr Equality(IrBinaryOp op, IrExpr left, IrExpr right, SyntaxNode node) {
    if (op is not (IrBinaryOp.Equal or IrBinaryOp.NotEqual) || left.Type != right.Type || left.Type.StructType is not { IsEquatable: true })
      throw new UnsupportedException(node, $"{node.Kind()} on {left.Type} and {right.Type}");

    this.RefuseComparison(left.Type, node, "the equality of");
    var equal = new IrStructEquals(left, right);
    return op == IrBinaryOp.Equal ? equal : new IrUnary(IrUnaryOp.LogicalNot, equal);
  }

  /// <summary>
  /// Whether a struct declared without a value is given one field after the other (#3668): C# has the variable from its
  /// declaration on, a target that makes an object for it needs that object first.
  /// </summary>
  private bool IsFilledByFields(VariableDeclaratorSyntax variable, ILocalSymbol symbol)
    => ScopeOf(variable.Parent!.Parent!).DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(assignment => {
      var place = assignment.Left;
      while (place is MemberAccessExpressionSyntax { Expression: var outer })
        place = outer;

      return place != assignment.Left && place is IdentifierNameSyntax name && name.Identifier.ValueText == symbol.Name && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, symbol);
    });

}
