using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The classes of a file, beside a static class or alone, also abstract ones and those other classes of the
/// file derive from (see the hierarchy part of this class), and <c>record</c>s - with instance and
/// static fields, constructors (also chained with <c>this(…)</c> or <c>base(…)</c>), instance and
/// static methods, auto-properties and computed properties. Each becomes an <see cref="IrClassType"/>;
/// its constructors and methods are functions of the module that take the receiver first. Generics,
/// events, operators, finalizers, static constructors and <c>with</c> are refused by name.
/// </summary>
internal sealed partial class Lowering {

  private readonly Dictionary<INamedTypeSymbol, IrClassType> _classes = new(SymbolEqualityComparer.Default);
  private readonly Dictionary<IMethodSymbol, IrMethod> _methods = new(SymbolEqualityComparer.Default);
  private readonly Dictionary<IMethodSymbol, IrConstructor> _creators = new(SymbolEqualityComparer.Default);
  private readonly Dictionary<IPropertySymbol, IrProperty> _properties = new(SymbolEqualityComparer.Default);
  private readonly Dictionary<ISymbol, IrClassType> _staticOwners = new(SymbolEqualityComparer.Default);

  /// <summary>The members of every class whose bodies are lowered after the globals: what each function is made of.</summary>
  private readonly List<(string Path, BoundModel Model, IrTypeDeclaration Owner, Func<IrFunction> Lower)> _bodies = [];

  /// <summary>The receiver of the member being lowered, <c>this</c>; <see langword="null"/> in a static function.</summary>
  private IrLocal? _receiver;

  /// <summary>Whether a member declares a class that holds objects - a class that is not static, or a record class - or an interface.</summary>
  private static bool IsClass(MemberDeclarationSyntax member)
    => member is ClassDeclarationSyntax type && !type.Modifiers.Any(SyntaxKind.StaticKeyword)
      || member is RecordDeclarationSyntax { ClassOrStructKeyword.RawKind: not (int)SyntaxKind.StructKeyword }
      || member is InterfaceDeclarationSyntax;

  /// <summary>
  /// Declares the classes of every file: first a type for each, so that a field may have the type of a
  /// class declared later; then their fields and the members whose bodies are lowered later.
  /// </summary>
  private void DeclareClasses(IReadOnlyList<(string Path, BoundModel Model, TypeDeclarationSyntax Type)> classes) {
    this.DeclareDisposable(classes);
    var names = new HashSet<string>(this._types.Select(type => type.Name));
    classes = this.GenericClasses(this.WithoutStrategies(classes));
    this.FindOwnEqualities(classes);
    foreach (var (file, semantics, type) in classes) {
      path = file;
      model = semantics;
      var symbol = semantics.GetDeclaredSymbol(type)!;
      IrTypeDeclaration made = type is InterfaceDeclarationSyntax
        ? this._interfaces[symbol] = new IrInterfaceType(this.TypeName(symbol)) { Visibility = this.VisibilityOf(symbol) }
        : this._classes[symbol] = new IrClassType(this.TypeName(symbol)) {
          IsRecord = type is RecordDeclarationSyntax && !this._ownEquality.Contains(symbol), Visibility = this.VisibilityOf(symbol), IsAbstract = symbol.IsAbstract, IsSealed = symbol.IsSealed
        };
      this._types.Add(made);
      if (!names.Add(made.Name))
        this.Report(new UnsupportedException(type, $"a second type named {symbol.Name}"));
    }

    this.NestTypes();
    this.RequireClassConstraints();
    var hierarchy = this.Hierarchy(classes);
    foreach (var (file, semantics, type) in hierarchy.OfType<InterfaceDeclarationSyntax>().Select(Find)) {
      path = file;
      model = semantics;
      try {
        this.Interface(type);
      } catch (UnsupportedException unsupported) {
        this.Report(unsupported);
      }
    }

    (string, BoundModel, TypeDeclarationSyntax) Find(TypeDeclarationSyntax type) => classes.First(entry => entry.Type == type);
    foreach (var (file, semantics, type) in hierarchy.Where(type => type is not InterfaceDeclarationSyntax).Select(Find)) {
      path = file;
      model = semantics;
      var declared = this._classes[semantics.GetDeclaredSymbol(type)!];
      try {
        this.Class(type, declared, classes.Select(entry => entry.Type));
      } catch (UnsupportedException unsupported) {
        this.Report(unsupported);
      }

      // A class that is refused still has a type, so that its uses do not report it again.
      if (!declared.IsDefined)
        declared.Define([]);
    }
  }

  private IrVisibility VisibilityOf(ISymbol symbol) => this.IsWidened(symbol) ? IrVisibility.Internal : symbol.DeclaredAccessibility switch {
    _ when symbol is INamedTypeSymbol type && this._showsInternals && this.IsShown(type) => IrVisibility.Public,
    Accessibility.Public => IrVisibility.Public,
    Accessibility.Private => IrVisibility.Private,
    Accessibility.Protected or Accessibility.ProtectedOrInternal or Accessibility.ProtectedAndInternal => IrVisibility.Protected,
    _ => IrVisibility.Internal
  };

  /// <summary>What a diagnostic calls a member a class of the subset cannot have.</summary>
  private static string? Refused(MemberDeclarationSyntax member) => member switch {
    EventDeclarationSyntax or EventFieldDeclarationSyntax => "an event",
    OperatorDeclarationSyntax or ConversionOperatorDeclarationSyntax => "an operator",
    DestructorDeclarationSyntax => "a finalizer",
    BaseTypeDeclarationSyntax or DelegateDeclarationSyntax => member.Parent is InterfaceDeclarationSyntax ? "a type nested in an interface" : "a type nested in a generic class",
    FieldDeclarationSyntax or ConstructorDeclarationSyntax or MethodDeclarationSyntax or PropertyDeclarationSyntax or IndexerDeclarationSyntax => null,
    _ => member.Kind().ToString()
  };

  private void Class(TypeDeclarationSyntax type, IrClassType declared, IEnumerable<TypeDeclarationSyntax> all) {
    var symbol = model.GetDeclaredSymbol(type)!;
    var parts = PartsOf(symbol);
    foreach (var part in parts)
      foreach (var modifier in part.Modifiers)
        if (modifier.Kind() is not (SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.SealedKeyword or SyntaxKind.AbstractKeyword or SyntaxKind.PartialKeyword or SyntaxKind.UnsafeKeyword) && !(modifier.IsKind(SyntaxKind.ReadOnlyKeyword) && this._heldStructs.Contains(symbol)))
          throw new UnsupportedException(part, $"a {modifier.Text} class");

    if (parts.SelectMany(part => part.AttributeLists).SelectMany(list => list.Attributes).FirstOrDefault() is { } attribute)
      throw new UnsupportedException(attribute, $"the attribute {attribute.Name}");

    if (type.TypeParameterList is not null && declared.Origin is null)
      throw new UnsupportedException(type.TypeParameterList, "a generic class");

    if (type is RecordDeclarationSyntax && (BasesOf(symbol).Any() || all.Any(other => SymbolEqualityComparer.Default.Equals(model.GetDeclaredSymbol(other)!.BaseType, symbol))))
      throw new UnsupportedException(type, "a record in a hierarchy");

    var members = MembersOfParts(symbol);
    if (members.FirstOrDefault(member => Refused(member) is not null && !(declared.Origin is null && IsType(member))) is { } refused)
      throw new UnsupportedException(refused, Refused(refused)!);

    if (declared.Origin is not null && members.FirstOrDefault(IsStaticConstructor) is { } started)
      throw new UnsupportedException(started, "a static constructor of a generic class");

    var fields = new List<IrField>();
    var initializers = new List<(IrField Field, ExpressionSyntax Value)>();
    var properties = new List<IrProperty>();
    var methods = new List<IrMethod>();
    var constructors = new List<IrConstructor>();
    var statics = new List<ISymbol>();
    var names = new MemberNames(declared.Name, symbol);
    this.FindNamedByInitializers(members);
    if (type is RecordDeclarationSyntax { ParameterList: { } positional } record) {
      foreach (var parameter in positional.Parameters) {
        if (parameter.Modifiers.Count > 0 || parameter.AttributeLists.Count > 0)
          throw new UnsupportedException(parameter, "a positional parameter with a modifier or an attribute");

        // A member written out in place of the parameter takes its value from its own initializer.
        if (symbol.GetMembers(parameter.Identifier.ValueText).OfType<IPropertySymbol>().FirstOrDefault(made => made.DeclaringSyntaxReferences[0].GetSyntax() == parameter) is not { } property)
          continue;

        var field = new IrField(property.Name, this.ClassFieldType(property.Type, parameter), false);
        this._fields[property] = field;
        fields.Add(field);
        properties.Add(new IrProperty(property.Name, field.Type) { BackingField = field, HasSetter = true, IsInitOnly = true });
      }

      var primary = symbol.InstanceConstructors.First(constructor => constructor.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() == type));
      var function = names.Next("ctor");
      var creator = new IrConstructor(function);
      constructors.Add(creator);
      this._creators[primary] = creator;
      var owner = declared;
      var components = fields.ToList();
      this.Body(declared, () => this.Function(function, false, primary, record, positional.Parameters, Receiver(owner), () => [
        .. this.Initializers(initializers, owner),
        .. components.Select(field => (IrStmt)new IrFieldStore(new IrLocalRef(this._receiver!), field, new IrLocalRef(this._variables[primary.Parameters.First(parameter => parameter.Name == field.Name)])))
      ], null, null));
    }

    if (type is ClassDeclarationSyntax { ParameterList: { } parameters })
      this.PrimaryConstructor(type, parameters, declared, fields, initializers, constructors, names);

    foreach (var member in members.OfType<FieldDeclarationSyntax>()) {
      this.Enter(member);
      foreach (var modifier in member.Modifiers)
        if (modifier.Kind() is not (SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ReadOnlyKeyword
            or SyntaxKind.StaticKeyword or SyntaxKind.ConstKeyword or SyntaxKind.RequiredKeyword or SyntaxKind.UnsafeKeyword))
          throw new UnsupportedException(member, $"a {modifier.Text} field");

      // A constant has been folded into every use of it by the compiler.
      if (member.Modifiers.Any(SyntaxKind.ConstKeyword))
        continue;

      foreach (var variable in member.Declaration.Variables) {
        var fieldSymbol = (IFieldSymbol)model.GetDeclaredSymbol(variable)!;
        // A private field of a base class shares the name: below ES2022 both would be one property of the object.
        this.NotHiding(fieldSymbol, variable);
        if (declared.Origin is null && this.IsTupleTable(member, variable, fieldSymbol)) {
          this._staticOwners[fieldSymbol] = declared;
          continue;
        }

        var fieldType = fieldSymbol.Type is IArrayTypeSymbol { Rank: > 1 } grid ? this.GridPlace(fieldSymbol, grid, variable, member.Declaration.Type) : this.ClassFieldType(fieldSymbol.Type, member.Declaration.Type);
        this.RefuseCompared(fieldType, member.Declaration.Type);
        if (fieldSymbol.IsStatic && declared.Origin is not null)
          throw new UnsupportedException(variable, "a static field of a generic class");

        if (fieldSymbol.IsStatic) {
          if (fieldType.IsMemory)
            throw new UnsupportedException(member, $"a static field of the type {fieldSymbol.Type.ToDisplayString()}");

          this._staticOwners[fieldSymbol] = declared;
          this.State(variable, variable.Initializer?.Value, fieldSymbol, fieldType, fieldSymbol.IsReadOnly, true);
          statics.Add(fieldSymbol);
          continue;
        }

        var field = new IrField(fieldSymbol.Name, fieldType, !this.StartsAbsent(fieldSymbol, fieldType, variable.Initializer) && fieldSymbol.IsReadOnly) { Visibility = this.VisibilityOf(fieldSymbol) };
        this._fields[fieldSymbol] = field;
        fields.Add(field);
        if (variable.Initializer is { } initializer)
          initializers.Add((field, initializer.Value));
      }
    }

    foreach (var member in members.OfType<PropertyDeclarationSyntax>()) {
      this.Enter(member);
      if (IsShared(member)) {
        this.ClassProperty(member, declared, methods, statics, names);
        continue;
      }

      properties.Add(this.Property(member, declared, fields, initializers, methods, names));
    }

    this.StringFields(members, type.ParameterList is not null);
    declared.Define(fields);
    foreach (var member in members.OfType<MethodDeclarationSyntax>()) {
      this.Enter(member);
      foreach (var modifier in member.Modifiers)
        if (modifier.Kind() is not (SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.StaticKeyword or SyntaxKind.ProtectedKeyword
            or SyntaxKind.VirtualKeyword or SyntaxKind.AbstractKeyword or SyntaxKind.OverrideKeyword or SyntaxKind.SealedKeyword or SyntaxKind.UnsafeKeyword))
          throw new UnsupportedException(member, modifier.IsKind(SyntaxKind.NewKeyword) ? "new member hiding" : $"a {modifier.Text} method");

      if (member.TypeParameterList is not null)
        throw new UnsupportedException(member.TypeParameterList, "a generic method");

      var methodSymbol = model.GetDeclaredSymbol(member)!;
      if (this.IsLoose(methodSymbol)) {
        this.Loose(member, methodSymbol, declared);
        continue;
      }

      if (MayBeLoose(methodSymbol) && !IsOfInterface(methodSymbol))
        throw new UnsupportedException(member, $"the {(methodSymbol.DeclaredAccessibility == Accessibility.Public ? "public" : "protected")} method {methodSymbol.Name}, which takes a parameter by reference and which nothing in the source calls");

      var method = this.Dispatched(methodSymbol, member, new IrMethod(MemberNames.Of(methodSymbol), names.Next(MemberNames.Of(methodSymbol)), methodSymbol.IsStatic) {
        Visibility = methodSymbol.ExplicitInterfaceImplementations.Length > 0 ? IrVisibility.Public : this.VisibilityOf(methodSymbol)
      });
      methods.Add(method);
      this._methods[methodSymbol] = method;
      this.Body(declared, () => this.Function(method.Function, false, methodSymbol, member, member.ParameterList.Parameters,
        method.IsStatic ? null : Receiver(declared), null, member.Body, member.ExpressionBody?.Expression));
    }

    // One that implements an indexer of an interface takes the name its accessors have there, before any other takes it.
    foreach (var member in members.OfType<IndexerDeclarationSyntax>().OrderBy(member => this.IsContracted(model.GetDeclaredSymbol(member)!) ? 0 : 1)) {
      this.Enter(member);
      this.Indexer(member, declared, methods, names);
    }

    this.Enter(type);
    this.BorrowedMembers(symbol, type, declared, methods, properties, names);
    var explicitConstructors = members.OfType<ConstructorDeclarationSyntax>().Where(constructor => !IsStaticConstructor(constructor) && !StreamClasses.TakesCapacity(constructor)).ToList();
    foreach (var constructor in explicitConstructors) {
      var constructorSymbol = model.GetDeclaredSymbol(constructor)!;
      var creator = new IrConstructor(names.Next("ctor")) { Visibility = this.VisibilityOf(constructorSymbol) };
      constructors.Add(creator);
      this._creators[constructorSymbol] = creator;
    }

    foreach (var constructor in explicitConstructors) {
      this.Enter(constructor);
      var constructorSymbol = model.GetDeclaredSymbol(constructor)!;
      var creator = this._creators[constructorSymbol];
      this.Body(declared, () => this.Function(creator.Function, false, constructorSymbol, constructor, constructor.ParameterList.Parameters, Receiver(declared),
        () => this.Chain(constructor) ?? [
          .. this.BaseCall(symbol, constructor.Initializer, constructor.Initializer?.ArgumentList, constructor),
          .. IsCopyConstructor(constructorSymbol) ? [] : this.Initializers(initializers, declared)
        ],
        constructor.Body, constructor.ExpressionBody?.Expression));
    }

    this.Enter(type);
    // A record has it beside a copy constructor too, written or not. A struct has it beside any other, for its default value alone.
    if (symbol.InstanceConstructors.FirstOrDefault(constructor => constructor is { IsImplicitlyDeclared: true, Parameters.IsEmpty: true }) is { } implicitConstructor && !(this._heldStructs.Contains(symbol) && constructors.Count > 0)) {
      var creator = new IrConstructor(names.Next("ctor")) { Visibility = this.VisibilityOf(implicitConstructor) };
      constructors.Add(creator);
      this._creators[implicitConstructor] = creator;
      this.Body(declared, () => this.Function(creator.Function, false, implicitConstructor, type, [], Receiver(declared),
        () => [.. this.BaseCall(symbol, null, null, type), .. this.Initializers(initializers, declared)], null, null));
    }

    this._members[declared] = (constructors, methods, properties, statics);
  }

  /// <summary>Whether a constructor makes a copy of a record: C# runs no initializers in it, the fields it does not assign are zero.</summary>
  private static bool IsCopyConstructor(IMethodSymbol constructor)
    => constructor.ContainingType.IsRecord && constructor.Parameters is [{ RefKind: RefKind.None } other] && SymbolEqualityComparer.Default.Equals(other.Type, constructor.ContainingType);

  /// <summary>The members of each class, until the globals its static fields are have been made.</summary>
  private readonly Dictionary<IrClassType, (List<IrConstructor>, List<IrMethod>, List<IrProperty>, List<ISymbol>)> _members = [];

  /// <summary>The receiver of a member of a class: the parameter <c>this</c>.</summary>
  private static IrLocal Receiver(IrClassType owner) => new("this", IrType.Object(owner));

  private void Body(IrTypeDeclaration owner, Func<IrFunction> lower) => this._bodies.Add((path, model, owner, lower));

  /// <summary>
  /// Gives every class its members and lowers their bodies, after the globals: a static field of a
  /// class is one of them, and a body may read any.
  /// </summary>
  private List<IrFunction> ClassBodies() {
    this._membersDefined = true;
    this.DefineMembers();
    var functions = new List<IrFunction>();
    // A body may instantiate a generic class, whose members are defined and whose bodies follow.
    for (; this._lowered < this._bodies.Count; ++this._lowered) {
      var (file, semantics, _, lower) = this._bodies[this._lowered];
      path = file;
      model = semantics;
      try {
        functions.Add(lower());
      } catch (UnsupportedException unsupported) {
        this.Report(unsupported);
        this._receiver = null;
      }

      this.DefineMembers();
    }

    return functions;
  }

  /// <summary>The number of the bodies of <see cref="_bodies"/> that have been lowered.</summary>
  private int _lowered;

  /// <summary>Whether the classes have been given their members, after which a class instantiated later gets them at once.</summary>
  private bool _membersDefined;

  /// <summary>Gives every class that has none yet its members.</summary>
  private void DefineMembers() {
    foreach (var (owner, (constructors, methods, properties, statics)) in this._members.Where(entry => !entry.Key.HasMembers).ToList())
      owner.DefineMembers(constructors, methods, properties, [.. statics.Select(field => this._globals.GetValueOrDefault(field)).OfType<IrGlobal>()]);
  }

  /// <summary>
  /// The type of a field of a class: a truth value, a number, a struct, an array of numbers, of truth values or of rows, a collection,
  /// which in a record the IR compares holds numbers (#4050), a reference to an object, or where the IR compares no field (<see cref="IsCompared"/>)
  /// a string, or a <c>Memory&lt;T&gt;</c> or <c>ReadOnlyMemory&lt;T&gt;</c> of a number type.
  /// </summary>
  private IrType ClassFieldType(ITypeSymbol type, SyntaxNode node) {
    var mapped = this.Map(type, node);
    if (mapped.IsMemory && this.IsCompared(node))
      throw new UnsupportedException(node, $"a field of the type {type.ToDisplayString()} in a record, which compares it");

    this.RefuseCompared(mapped, node);
    return mapped.IsString && this.IsCompared(node) || mapped.Element is { IsNumeric: false } element && !(mapped.IsArray && element == IrType.Bool) && !(mapped.IsCollection && !this.IsCompared(node)) && !this.IsStandIn(element) && !IsRow(element) && !(element.IsObject && !this.IsCompared(node)) ? throw new UnsupportedException(node, $"a field of the type {mapped}") : mapped;
  }

  /// <summary>Refuses a field of a record of a type whose values not every target compares as .NET does (#3898): rows, truth values, functions, structs that may be missing (#4231).</summary>
  private void RefuseCompared(IrType type, SyntaxNode node) {
    if ((type.IsFunction || type is { IsOptional: true, Underlying.IsStruct: true } || this.IsHeldTuple(type) || type.IsArray && (type.Element == IrType.Bool || IsRow(type.Element!) || this.IsHeldTuple(type.Element!))) && this.IsCompared(node))
      throw new UnsupportedException(node, $"a field of the type {type} in a record, which compares it");
  }

  /// <summary>Whether a member is an array that may be <c>null</c> once its object is made, which is noted for the views of it (#4427).</summary>
  private bool StartsAbsent(ISymbol member, IrType type, EqualsValueClauseSyntax? initializer) {
    if (!type.IsArray || !this.MayBeAbsent(member, initializer))
      return false;

    this._nullArrays.Add(member.OriginalDefinition);
    return true;
  }

  /// <summary>
  /// Whether a constructor can leave an array field or property without an array (#3680), <c>null</c>, for no statement at the top
  /// of its body gives it one. The IR has an array in every read-only field, so such a field is not read-only there.
  /// </summary>
  private bool MayBeAbsent(ISymbol member, EqualsValueClauseSyntax? initializer) {
    if (initializer is not null)
      return false;

    var constructors = MembersOfParts(member.ContainingType).OfType<ConstructorDeclarationSyntax>().Where(constructor => !constructor.Modifiers.Any(SyntaxKind.StaticKeyword)).ToList();
    return constructors.Count == 0 || constructors.Any(constructor => constructor.Initializer?.IsKind(SyntaxKind.ThisConstructorInitializer) != true && !Gives(constructor));

    bool Gives(ConstructorDeclarationSyntax constructor)
      => (constructor.ExpressionBody is { } arrow ? [arrow.Expression] : constructor.Body!.Statements.OfType<ExpressionStatementSyntax>().Select(statement => statement.Expression))
        .SelectMany(expression => expression.DescendantNodesAndSelf().OfType<AssignmentExpressionSyntax>())
        .Any(assignment => assignment.Left.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(name => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, member)));
  }

  /// <summary>
  /// A property: an auto-property is a field of the class, written by its initializer at the start of
  /// every constructor that does not chain; a computed property is a pair of accessor methods. An explicit
  /// implementation is a public one with the name of the property of the interface, as an explicit method is.
  /// </summary>
  private IrProperty Property(PropertyDeclarationSyntax member, IrClassType owner, List<IrField> fields, List<(IrField Field, ExpressionSyntax Value)> initializers,
      List<IrMethod> methods, MemberNames names) {
    var symbol = model.GetDeclaredSymbol(member)!;
    foreach (var modifier in member.Modifiers)
      if (modifier.Kind() is not (SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ProtectedKeyword or SyntaxKind.RequiredKeyword or SyntaxKind.UnsafeKeyword))
        throw new UnsupportedException(member, modifier.Kind() switch {
          SyntaxKind.NewKeyword => "new member hiding",
          SyntaxKind.VirtualKeyword or SyntaxKind.AbstractKeyword or SyntaxKind.OverrideKeyword or SyntaxKind.SealedKeyword => "a virtual, abstract or overriding property",
          _ => $"a {modifier.Text} property"
        });

    this.NotHiding(symbol, member);

    var type = this.ClassFieldType(symbol.Type, member.Type);
    var name = MemberNames.Of(symbol);
    var visibility = MemberNames.Implemented(symbol) is null ? this.VisibilityOf(symbol) : IrVisibility.Public;
    var accessors = member.AccessorList?.Accessors ?? [];
    if (accessors.FirstOrDefault(accessor => accessor.Body is null && accessor.ExpressionBody is null) is not null) {
      if (accessors.FirstOrDefault(accessor => accessor.Body is not null || accessor.ExpressionBody is not null) is { } mixed)
        throw new UnsupportedException(mixed, "a property with an automatic and a written accessor");

      if (this.IsContracted(symbol)) {
        var contracted = this.ContractedProperty(symbol, type, member.Initializer, visibility, owner, fields, methods, names);
        if (member.Initializer is { } given)
          initializers.Add((this._fields[symbol], given.Value));

        return contracted;
      }

      var setter = accessors.FirstOrDefault(accessor => accessor.Kind() is SyntaxKind.SetAccessorDeclaration or SyntaxKind.InitAccessorDeclaration);
      var field = new IrField(symbol.Name, type, !this.StartsAbsent(symbol, type, member.Initializer) && setter is null) { Visibility = visibility };
      this._fields[symbol] = field;
      fields.Add(field);
      if (member.Initializer is { } initializer)
        initializers.Add((field, initializer.Value));

      return new IrProperty(symbol.Name, type) {
        BackingField = field, HasSetter = setter is not null, IsInitOnly = setter?.IsKind(SyntaxKind.InitAccessorDeclaration) == true, Visibility = visibility
      };
    }

    if (member.Initializer is not null)
      throw new UnsupportedException(member.Initializer, "an initializer of a property that is not automatic");

    IrMethod? Accessor(IMethodSymbol? accessorSymbol, IrMethodKind kind, SyntaxNode node, BlockSyntax? body, ExpressionSyntax? expression) {
      if (accessorSymbol is null)
        return null;

      var method = new IrMethod(name, names.Next((kind == IrMethodKind.Getter ? "get_" : "set_") + name), false) {
        Kind = kind, Visibility = visibility, Dispatch = this.DispatchOf(accessorSymbol), Implements = this.InterfaceMembers(accessorSymbol)
      };
      methods.Add(method);
      this._methods[accessorSymbol] = method;
      if (this._lent.Contains(accessorSymbol))
        this._lentAccessors[accessorSymbol] = (path, model, node, body, expression);

      this.Body(owner, () => this.Function(method.Function, false, accessorSymbol, node, [], Receiver(owner), null, body, expression));
      return method;
    }

    IrMethod? getter, written = null;
    if (member.ExpressionBody is { } arrow) {
      getter = Accessor(symbol.GetMethod, IrMethodKind.Getter, member, null, arrow.Expression);
    } else {
      var get = accessors.FirstOrDefault(accessor => accessor.IsKind(SyntaxKind.GetAccessorDeclaration));
      var set = accessors.FirstOrDefault(accessor => !accessor.IsKind(SyntaxKind.GetAccessorDeclaration));
      if (accessors.FirstOrDefault(accessor => accessor.Modifiers.Count > 0) is { } restricted)
        throw new UnsupportedException(restricted, "an accessor with an accessibility of its own");

      if (set?.IsKind(SyntaxKind.InitAccessorDeclaration) == true)
        throw new UnsupportedException(set, "an init accessor that is not automatic");

      getter = get is null ? null : Accessor(symbol.GetMethod, IrMethodKind.Getter, get, get.Body, get.ExpressionBody?.Expression);
      written = set is null ? null : Accessor(symbol.SetMethod, IrMethodKind.Setter, set, set.Body, set.ExpressionBody?.Expression);
    }

    var property = new IrProperty(name, type) { Getter = getter, Setter = written, Visibility = visibility };
    this._properties[symbol] = property;
    return property;
  }

  /// <summary>
  /// The field initializers of a class as stores into the new object, in declaration order. C# runs
  /// those of a derived class before the constructor of its base class, the IR after it: an
  /// initializer of a derived class may therefore have no effect and read nothing that could change. A
  /// string field that starts as <c>null</c> is given it here, so that every target sees that it may be (#4346).
  /// </summary>
  private List<IrStmt> Initializers(List<(IrField Field, ExpressionSyntax Value)> initializers, IrClassType? owner = null) {
    var (file, semantics) = (path, model);
    List<IrStmt> statements = [.. (owner?.Fields ?? []).Where(this._nullFields.Contains).Select(field => new IrFieldStore(new IrLocalRef(this._receiver!), field, new IrNull(field.Type)))];
    foreach (var entry in initializers) {
      this.Enter(entry.Value);
      var value = Convert(this.CollectionInitialized(entry.Value, statements, null)?.Value ?? this.Written(entry.Value, entry.Field.Type), entry.Field.Type);
      if (owner?.Base is not null && !IrTree.Nodes(value).All(node => node is IrConst or IrStrConst or IrConstRef or IrUnary or IrBinary or IrConvert or IrConditional
          or IrNewArray or IrNull or IrStructNew or IrStructDefault or IrIntrinsic) && !this.IsParameterOnly(value))
        throw new UnsupportedException(entry.Value, "an initializer of a field of a derived class that is not a constant");

      statements.Add(new IrFieldStore(new IrLocalRef(this._receiver!), entry.Field, value));
    }

    (path, model) = (file, semantics);
    return statements;
  }

  /// <summary>The call of the constructor <c>this(…)</c> names, as the first statement; <see langword="null"/> for a constructor without one.</summary>
  private List<IrStmt>? Chain(ConstructorDeclarationSyntax constructor) {
    if (constructor.Initializer is not { } initializer)
      return null;

    if (initializer.IsKind(SyntaxKind.BaseConstructorInitializer))
      return null;

    var target = (IMethodSymbol)model.GetSymbolInfo(initializer).Symbol!;
    var arguments = this.ByValue(target, initializer.ArgumentList.Arguments, initializer);
    return [new IrExprStmt(new IrCall(this._creators[target].Function, IrType.Void, [new IrLocalRef(this._receiver!), .. arguments]))];
  }

  /// <summary>The class a type symbol names, or <see langword="null"/>.</summary>
  private IrClassType? ClassOf(ITypeSymbol? type) => type is INamedTypeSymbol named ? this._classes.GetValueOrDefault(named) ?? this.Instantiated(named) ?? LibraryClass(named) ?? this.DeclaredException(named) : null;

  /// <summary>
  /// The lowered method of a class, or <see langword="null"/>. The method may be the first thing that names an
  /// instantiation of a generic class, which has methods only once its class was asked for.
  /// </summary>
  private IrMethod? MethodOf(IMethodSymbol method) {
    if (!this._methods.ContainsKey(method))
      this.ClassOf(method.ContainingType);

    return this._methods.GetValueOrDefault(method);
  }

  /// <summary>The reference type of a class or an interface of the file a type symbol names, or <see langword="null"/>.</summary>
  private IrType? ReferenceOf(ITypeSymbol? type)
    => this.ClassOf(type) is { } owner ? IrType.Object(owner)
      : type is INamedTypeSymbol named && this._interfaces.TryGetValue(named, out var contract) ? IrType.Object(contract)
      : null;

  /// <summary>Whether a type symbol is a class or an interface of the file.</summary>
  private bool IsFileType(ITypeSymbol? type) => this.ReferenceOf(type) is not null;

  /// <summary>The object a member is reached through: the target of a member access, or the receiver for a bare name.</summary>
  private IrExpr Owner(ExpressionSyntax access, SyntaxNode node) => access is MemberAccessExpressionSyntax member
    ? this.Value(member.Expression)
    : this._receiver is { } receiver ? new IrLocalRef(receiver) : throw new UnsupportedException(node, "an instance member used without an object");

  /// <summary>
  /// An expression about objects as its natural value, or <see langword="null"/> for any other: <c>this</c>,
  /// a field or a property of an object, a method of a class called, a new object, <c>is null</c> and
  /// <c>ReferenceEquals</c>.
  /// </summary>
  private IrExpr? ObjectNatural(ExpressionSyntax expression, IrType type) {
    switch (expression) {
      case ThisExpressionSyntax:
        return this._receiver is { } receiver ? new IrLocalRef(receiver) : this._making is null ? null : this.Made();
      // A reference in parentheses is the reference, not the object the operator around it converts it to.
      case ParenthesizedExpressionSyntax parenthesized when type.IsObject:
        return this.Natural(parenthesized.Expression, type);
      case IdentifierNameSyntax or MemberAccessExpressionSyntax when this.InstanceMember(expression) is { } member
          && member.ContainingType is { } owner && this.IsFileType(owner):
        if (this.AccessedProperty(member, expression) is { } computed)
          return computed.Getter is { } getter
            ? this.Site(new IrMethodCall(type, getter, this.Owner(expression, expression), []) { Kind = this.CallKind(expression, getter) }, expression)
            : throw new UnsupportedException(expression, $"a read of the property {computed.Name}, which has no getter");

        return this.AccessedField(member, expression) is { } field ? new IrFieldLoad(this.Owner(expression, expression), field) : null;
      case InvocationExpressionSyntax invocation when model.GetSymbolInfo(invocation).Symbol is IMethodSymbol { MethodKind: not MethodKind.LocalFunction } method:
        if (method is { Name: "ReferenceEquals", ContainingType.SpecialType: SpecialType.System_Object } && invocation.ArgumentList.Arguments is [var first, var second])
          // Each struct would be put in an object of its own, so .NET never finds them the same.
          return model.GetTypeInfo(first.Expression).Type?.IsValueType == true || model.GetTypeInfo(second.Expression).Type?.IsValueType == true ? throw new UnsupportedException(invocation, "ReferenceEquals of a struct")
            : this.Identity(first.Expression, second.Expression, invocation);

        if (method is { Name: "Equals", IsImplicitlyDeclared: true, Parameters: [{ Type: var other }] } && this.IsRecordClass(method.ContainingType)
            && SymbolEqualityComparer.Default.Equals(other, method.ContainingType) && invocation.Expression is MemberAccessExpressionSyntax receiver2) {
          var (left, right) = (this.Value(receiver2.Expression), this.Value(invocation.ArgumentList.Arguments[0].Expression));
          return this.OwnEquals(left, right, invocation) ?? this.RecordEquality(left, right, invocation);
        }

        if (this.LooseCall(invocation, method, type) is { } loose)
          return loose;

        if (this.MethodOf(method) is not { } called)
          return this.ClassOf(method.ContainingType) is null ? null : throw new UnsupportedException(invocation, $"{method.ContainingType.Name}.{method.Name}");

        var target = called.IsStatic ? null : this.Owner(invocation.Expression, invocation);
        return this.Site(new IrMethodCall(type, called, target, this.ByValue(method, invocation.ArgumentList.Arguments, invocation)) {
          Kind = this.CallKind(invocation.Expression, called)
        }, invocation);
      case BaseObjectCreationExpressionSyntax creation when this.IsHeldTuple(type):
        throw this.NoDefault(type, creation);
      case BaseObjectCreationExpressionSyntax creation when this.IsHeldStruct(type) && model.GetSymbolInfo(creation).Symbol is IMethodSymbol { IsImplicitlyDeclared: true, Parameters.IsEmpty: true } empty && !this._creators.ContainsKey(empty):
        throw this.NoDefault(type, creation);
      case BaseObjectCreationExpressionSyntax creation when type.IsObject:
        if (this._stepped.TryGetValue(creation, out var made))
          return made;

        if (creation.Initializer is not null)
          throw new UnsupportedException(creation, "an object initializer inside an expression");

        return this.Created(creation, type);
      case IsPatternExpressionSyntax { Pattern: ConstantPatternSyntax constant } pattern when IsNull(constant.Expression):
        return this.Identity(pattern.Expression, constant.Expression, pattern);
      case IsPatternExpressionSyntax { Pattern: UnaryPatternSyntax { Pattern: ConstantPatternSyntax constant } } pattern when IsNull(constant.Expression):
        return new IrUnary(IrUnaryOp.LogicalNot, this.Identity(pattern.Expression, constant.Expression, pattern));
      default:
        return this.Conversion(expression, type);
    }
  }

  /// <summary>An object of a class without the entries of its initializer. The capacity of a stream is only checked: it starts empty and grows.</summary>
  private IrNew Created(BaseObjectCreationExpressionSyntax creation, IrType type) {
    var constructor = (IMethodSymbol)model.GetSymbolInfo(creation).Symbol!;
    if (this.CapacityOf(creation) is not { } capacity)
      return new IrNew(type, this.CreatorOf(constructor, creation), this.ByValue(constructor, creation.ArgumentList?.Arguments ?? [], creation));

    return this.IsSized(creation, capacity)
      ? new IrNew(type, this.CreatorOf(constructor.ContainingType.InstanceConstructors.First(empty => empty.Parameters.IsEmpty), creation), [])
      : throw new UnsupportedException(creation, UncheckedCapacity("new MemoryStream(int)"));
  }

  /// <summary>The lowered constructor; a class that is refused - an instantiation of a generic class among them - has none.</summary>
  private IrConstructor CreatorOf(IMethodSymbol constructor, SyntaxNode node) => this._creators.TryGetValue(constructor, out var creator)
    ? creator
    : throw new UnsupportedException(node, $"a new object of {constructor.ContainingType.Name}, which is refused");

  /// <summary>Whether an expression is the literal <c>null</c>.</summary>
  private static bool IsNull(ExpressionSyntax expression) => expression.IsKind(SyntaxKind.NullLiteralExpression);

  /// <summary>A reference as its own type, not the <c>object</c> a comparison converts it to; <c>null</c> as the other side's type.</summary>
  private IrExpr Reference(ExpressionSyntax expression, ExpressionSyntax other, SyntaxNode node) {
    if (IsNull(expression))
      return this.ReferenceOf(model.GetTypeInfo(other).Type) is { } owner
        ? new IrNull(owner)
        : throw new UnsupportedException(node, "a comparison of null with null");

    var value = this.Natural(expression, this.Map(model.GetTypeInfo(expression).Type, expression));
    return value.Type.IsObject ? value : throw new UnsupportedException(node, $"a comparison of references of the type {value.Type}");
  }

  /// <summary>Whether two references name the same object.</summary>
  private IrExpr Identity(ExpressionSyntax left, ExpressionSyntax right, SyntaxNode node) {
    var first = this.Reference(left, right, node);
    var second = this.Reference(right, left, node);
    return first.Type.IsAssignableTo(second.Type) || second.Type.IsAssignableTo(first.Type)
      ? new IrReferenceEquals(first, second)
      : throw new UnsupportedException(node, $"a comparison of {first.Type} with {second.Type}");
  }

  /// <summary>Two records compared field by field, by the IR or by the function of their class.</summary>
  private IrExpr RecordEquality(IrExpr left, IrExpr right, SyntaxNode node) {
    if (this.OwnEquality(left, right, node) is { } own)
      return own;

    this.RefuseComparison(left.Type, node, "the equality of");
    return new IrStructEquals(left, right);
  }

  /// <summary>
  /// <c>==</c> and <c>!=</c> where an operand is an object or <c>null</c>: identity, and for a record
  /// the field-wise equality its operators define; <see langword="null"/> for a comparison of anything else.
  /// </summary>
  private IrExpr? ObjectEquality(BinaryExpressionSyntax binary) {
    if (binary.Kind() is not (SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression))
      return null;

    var owner = this.ReferenceOf(model.GetTypeInfo(binary.Left).Type) ?? this.ReferenceOf(model.GetTypeInfo(binary.Right).Type);
    if (owner is null)
      return null;

    var equal = owner.ClassType is { IsRecord: true } || this.HasOwnEquality(owner)
      ? this.RecordEquality(this.Reference(binary.Left, binary.Right, binary), this.Reference(binary.Right, binary.Left, binary), binary)
      : this.Identity(binary.Left, binary.Right, binary);
    return binary.IsKind(SyntaxKind.EqualsExpression) ? equal : new IrUnary(IrUnaryOp.LogicalNot, equal);
  }

  /// <summary>
  /// What an assignment to a field or a property of an object writes and, for a compound assignment,
  /// reads: the object is evaluated once into a temporary when it is read as well; <see langword="null"/> for any other target.
  /// </summary>
  private (Func<IrExpr> Read, Func<IrExpr, IrStmt> Write)? ObjectTarget(ExpressionSyntax target, List<IrStmt> into, bool alsoRead) {
    if (target is not (IdentifierNameSyntax or MemberAccessExpressionSyntax) || this.InstanceMember(target) is not { } member
        || member.ContainingType is not { } owner || !this.IsFileType(owner))
      return null;

    var computed = this.AccessedProperty(member, target);
    if (computed is null && !this._fields.ContainsKey(member))
      return null;

    var holder = this.Owner(target, target);
    if (alsoRead)
      holder = this.Once(holder, into);

    if (computed is not null) {
      if (computed.Setter is not { } setter)
        throw new UnsupportedException(target, $"a write of the property {computed.Name}, which has no setter");

      return (() => computed.Getter is { } getter
          ? this.Site(new IrMethodCall(computed.Type, getter, holder, []) { Kind = this.CallKind(target, getter) }, target)
          : throw new UnsupportedException(target, $"a read of the property {computed.Name}, which has no getter"),
        value => new IrExprStmt(this.Site(new IrMethodCall(IrType.Void, setter, holder, [value]) { Kind = this.CallKind(target, setter) }, target)));
    }

    var field = this._fields[member];
    return (() => new IrFieldLoad(holder, field), value => new IrFieldStore(holder, field, value));
  }

  /// <summary>
  /// <c>new C(…) { P = v, … }</c> of a class: the object made into a temporary, or into the variable
  /// being declared where that is of the class itself, and the entries stored into it one after the other.
  /// </summary>
  private (IrExpr Value, List<IrStmt> After) ObjectInitialized(BaseObjectCreationExpressionSyntax creation, InitializerExpressionSyntax initializer, IrType type, List<IrStmt> into, IrLocal? declared) {
    var start = this.Created(creation, type);
    var own = declared?.Type == type ? declared : null;
    var target = own ?? this.Local($"$t{this._localBase + this._locals.Count}", type);
    var stores = new List<IrStmt>();
    foreach (var expression in initializer.Expressions) {
      if (expression is not AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression, Left: IdentifierNameSyntax name } entry
          || model.GetSymbolInfo(name).Symbol is not { } member)
        throw new UnsupportedException(expression, "an object initializer entry other than a member and its value");

      // What an entry needs in front of it stands behind the entries before it, as C# evaluates them.
      this.StepsInFront(entry.Right, stores);
      var value = this.Initialized(entry.Right, stores).Value;
      if (this.AccessedProperty(member, name) is { } computed)
        stores.Add(computed.Setter is { } setter
          ? new IrExprStmt(new IrMethodCall(IrType.Void, setter, new IrLocalRef(target), [value]) { Kind = setter.IsVirtual ? IrMethodCallKind.Virtual : IrMethodCallKind.Direct })
          : throw new UnsupportedException(expression, $"a write of the property {computed.Name}, which has no setter"));
      else
        stores.Add(this.AccessedField(member, name) is { } field
          ? new IrFieldStore(new IrLocalRef(target), field, value)
          : throw new UnsupportedException(expression, $"the member {member.Name} of {member.ContainingType.Name}, which is refused"));
    }

    if (own is not null)
      return (start, stores);

    into.Add(new IrDeclare(target, start));
    into.AddRange(stores);
    return (new IrLocalRef(target), []);
  }

}
