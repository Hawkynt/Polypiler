using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The members of structs other than fields and constructors (#3217). A struct of the IR has fields alone, so a
/// method and a computed property are functions of the module, <c>Rect_Right</c>, that take the struct first,
/// and what is static is named like a member of a static class beside the host. C# passes the struct by
/// reference and the function takes its value: a method that writes the struct is refused, and so is a call
/// during which the place the struct is in could change.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The structs that are not refused, with where they are declared.</summary>
  private readonly List<(string Path, BoundModel Model, TypeDeclarationSyntax Type)> _structParts = [];

  /// <summary>The properties of the structs that a function of the module computes.</summary>
  private readonly HashSet<ISymbol> _getters = new(SymbolEqualityComparer.Default);

  /// <summary>Checks a member of a struct that is not a field, a constructor or an operator and is lowered later.</summary>
  private static void RefuseStructMember(MemberDeclarationSyntax member) {
    switch (member) {
      case MethodDeclarationSyntax { ExplicitInterfaceSpecifier: not null } or PropertyDeclarationSyntax { ExplicitInterfaceSpecifier: not null }:
        throw new UnsupportedException(member, "an explicit implementation by a struct");
      // C# calls these without naming them: ==, a hash table and foreach.
      case MethodDeclarationSyntax { Identifier.Text: "Equals" or "GetHashCode" or "GetEnumerator" } when !TimeSource.Declares(member):
      case not (MethodDeclarationSyntax or PropertyDeclarationSyntax or IndexerDeclarationSyntax):
        throw new UnsupportedException(member, Describe(member));
      case IndexerDeclarationSyntax indexer:
        RefuseIndexer(indexer);
        break;
      case MethodDeclarationSyntax { TypeParameterList: not null } method when !method.Modifiers.Any(SyntaxKind.StaticKeyword):
        throw new UnsupportedException(member, "a generic method of a struct");
      case MethodDeclarationSyntax method when method.Modifiers.Any(SyntaxKind.AsyncKeyword) && !method.Modifiers.Any(SyntaxKind.StaticKeyword):
        throw new UnsupportedException(member, "an async method of a struct");
      case PropertyDeclarationSyntax property when !property.Modifiers.Any(SyntaxKind.StaticKeyword) && property.AccessorList?.Accessors is { } accessors
          && accessors is not [{ RawKind: (int)SyntaxKind.GetAccessorDeclaration }]:
        throw new UnsupportedException(member, Describe(member));
    }
  }

  /// <summary>Names the members of the structs that become members of the module, before anything that uses one is lowered.</summary>
  private void NameStructMembers() {
    foreach (var (_, semantics, type) in this._structParts) {
      model = semantics;
      var symbol = semantics.GetDeclaredSymbol(type)!;
      var members = symbol.GetMembers().Where(member => !member.IsImplicitlyDeclared && !this._fields.ContainsKey(member) && !this.IsCursorField(member) && member switch {
        IFieldSymbol or IPropertySymbol => true,
        IMethodSymbol { MethodKind: MethodKind.Ordinary } => true,
        _ => false
      });
      foreach (var group in members.GroupBy(member => member.Name)) {
        var name = this.Unused($"{this.TypeName(symbol)}_{group.Key}");
        foreach (var member in group)
          this._qualified[member] = name;
      }

      this.NameStructIndexers(type, symbol);
      foreach (var property in type.Members.OfType<PropertyDeclarationSyntax>())
        if (semantics.GetDeclaredSymbol(property) is { } computed && this._qualified.ContainsKey(computed) && (!computed.IsStatic || IsComputedStatic(semantics, property)))
          this._getters.Add(computed);
    }
  }

  /// <summary>Whether a static property has a getter that computes something other than a constant or a table.</summary>
  private static bool IsComputedStatic(BoundModel semantics, PropertyDeclarationSyntax property)
    => property.AccessorList?.Accessors is null or [{ RawKind: (int)SyntaxKind.GetAccessorDeclaration }]
      && (property.ExpressionBody is not null || property.AccessorList!.Accessors[0] is { Body: not null } or { ExpressionBody: not null })
      && !(GetterValue(property) is { } value && semantics.GetConstantValue(value).HasValue)
      && !(semantics.GetDeclaredSymbol(property)!.Type is INamedTypeSymbol type && ViewKind(type) == IrTypeKind.ReadOnlySpan);

  /// <summary>The functions of the module the methods, the computed properties and the indexers of the structs are.</summary>
  private IEnumerable<IrFunction> StructFunctions() {
    foreach (var (file, semantics, type) in this._structParts)
      foreach (var member in type.Members.Where(member => member is MethodDeclarationSyntax or PropertyDeclarationSyntax)) {
        (path, model) = (file, semantics);
        IrFunction? function = null;
        try {
          function = member is MethodDeclarationSyntax method ? this.StructMethod(method) : this.StructGetter((PropertyDeclarationSyntax)member);
        } catch (UnsupportedException unsupported) {
          this.Report(unsupported);
          this._receiver = null;
        }

        if (function is not null)
          yield return function;

        foreach (var lifted in this.LiftedFunctions())
          yield return lifted;
      }

    foreach (var (file, semantics, type) in this._structParts)
      foreach (var member in type.Members.OfType<IndexerDeclarationSyntax>())
        foreach (var (accessor, body, expression) in AccessorsOf(member, semantics.GetDeclaredSymbol(member)!)) {
          (path, model) = (file, semantics);
          IrFunction? function = null;
          try {
            function = this.StructFunction(accessor, accessor, member, member.ParameterList.Parameters, body, expression);
          } catch (UnsupportedException unsupported) {
            this.Report(unsupported);
            this._receiver = null;
          }

          if (function is not null)
            yield return function;

          foreach (var lifted in this.LiftedFunctions())
            yield return lifted;
        }
  }

  private IrFunction? StructMethod(MethodDeclarationSyntax method) {
    foreach (var modifier in method.Modifiers)
      if (modifier.Kind() is not (SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.StaticKeyword or SyntaxKind.ReadOnlyKeyword
          or SyntaxKind.OverrideKeyword or SyntaxKind.UnsafeKeyword or SyntaxKind.AsyncKeyword))
        throw new UnsupportedException(method, modifier.Text);

    if (method.TypeParameterList is not null) {
      this.Generic(method);
      return null;
    }

    NoAwaitUsing(method);
    var symbol = model.GetDeclaredSymbol(method)!;
    return this.StructFunction(symbol, symbol, method, method.ParameterList.Parameters, method.Body, method.ExpressionBody?.Expression);
  }

  /// <summary>The function a property computes its value with; <see langword="null"/> for one that is a field or a constant of the module.</summary>
  private IrFunction? StructGetter(PropertyDeclarationSyntax property) {
    var symbol = model.GetDeclaredSymbol(property)!;
    if (!this.IsGetter(symbol))
      return null;

    foreach (var modifier in property.Modifiers)
      if (modifier.Kind() is not (SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.StaticKeyword or SyntaxKind.ReadOnlyKeyword or SyntaxKind.UnsafeKeyword))
        throw new UnsupportedException(property, $"the modifier {modifier.Text} on a property");

    if (property.AttributeLists.SelectMany(list => list.Attributes).FirstOrDefault() is { } attribute)
      throw new UnsupportedException(attribute, $"the attribute [{attribute.Name}] on a property");

    var getter = property.AccessorList?.Accessors[0];
    return this.StructFunction(symbol, symbol.GetMethod!, property, [], getter?.Body, (property.ExpressionBody ?? getter?.ExpressionBody)?.Expression);
  }

  /// <summary>A member of a struct as a function, which takes the struct first unless the member is static.</summary>
  private IrFunction StructFunction(ISymbol member, IMethodSymbol method, MemberDeclarationSyntax node, IEnumerable<ParameterSyntax> parameters, BlockSyntax? block, ExpressionSyntax? expression) {
    var name = member is IMethodSymbol ? this.NameOf(method) : this.BaseName(member);
    if (!method.IsStatic && this._cursors.TryGetValue(method.ContainingType, out var cursor))
      return this.CursorFunction(cursor, name, method, node, parameters, block, expression);

    IrLocal? receiver = null;
    if (!method.IsStatic) {
      if (!method.IsReadOnly && !method.ContainingType.IsReadOnly && this.WritesReceiver(node))
        throw new UnsupportedException(node, $"{Describe(node)}, which writes the struct");

      receiver = new IrLocal(ReceiverName(node), IrType.Struct(this._structs[method.ContainingType]));
    }

    return this.Function(name, member.DeclaredAccessibility == Accessibility.Public && this.IsShown(method.ContainingType),
      method, node, parameters, receiver, null, block, expression);
  }

  /// <summary>Whether a body assigns the struct it belongs to, a field of it, or hands one out by reference.</summary>
  private bool WritesReceiver(MemberDeclarationSyntax member) => member.DescendantNodes().OfType<ExpressionSyntax>().Select(WrittenBy).OfType<ExpressionSyntax>().Any(this.IsInReceiver);

  /// <summary>Whether a place is the struct a member belongs to or lies in it.</summary>
  private bool IsInReceiver(ExpressionSyntax place) => Bare(place) switch {
    ThisExpressionSyntax => true,
    TupleExpressionSyntax targets => targets.Arguments.Any(target => this.IsInReceiver(target.Expression)),
    MemberAccessExpressionSyntax member => model.GetSymbolInfo(member.Expression).Symbol is not INamespaceOrTypeSymbol && this.IsStructValue(member.Expression) && this.IsInReceiver(member.Expression),
    IdentifierNameSyntax name => model.GetSymbolInfo(name).Symbol is IFieldSymbol { IsStatic: false } or IPropertySymbol { IsStatic: false } or IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Constructor } },
    _ => false
  };

  /// <summary>What an expression writes or hands out by reference, so that it may be written; <see langword="null"/> where it does neither.</summary>
  private static ExpressionSyntax? WrittenBy(ExpressionSyntax expression) => expression switch {
    // An entry of an object initializer writes the new object.
    AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } => null,
    AssignmentExpressionSyntax assignment => assignment.Left,
    PostfixUnaryExpressionSyntax postfix when !postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression) => postfix.Operand,
    PrefixUnaryExpressionSyntax prefix when prefix.Kind() is SyntaxKind.PreIncrementExpression or SyntaxKind.PreDecrementExpression or SyntaxKind.AddressOfExpression => prefix.Operand,
    RefExpressionSyntax reference => reference.Expression,
    _ when expression.Parent is ArgumentSyntax { RefKindKeyword.RawKind: not 0 and not (int)SyntaxKind.InKeyword } => expression,
    _ => null
  };

  /// <summary>The name of the parameter that takes the struct: <c>value</c>, or <c>owner</c> beside the value an indexer sets, or with the first number from 2 on that the member does not use.</summary>
  private static string ReceiverName(MemberDeclarationSyntax member) => FreeName(member, member is IndexerDeclarationSyntax ? "owner" : "value");

  /// <summary>A name, or that name with the first number from 2 on, that a member does not use.</summary>
  private static string FreeName(MemberDeclarationSyntax member, string name) {
    var used = member.DescendantTokens().Where(token => token.IsKind(SyntaxKind.IdentifierToken)).Select(token => token.ValueText).ToHashSet();
    var free = name;
    for (var number = 2; used.Contains(free); ++number)
      free = $"{name}{number}";

    return free;
  }

  /// <summary>Whether a property of a struct is computed by a function of the module.</summary>
  private bool IsGetter(IPropertySymbol property) => this._getters.Contains(property);

  /// <summary>
  /// What a name or a call that means a member of a struct is: a field of the struct the function was called on,
  /// or a call of the function of the member; <see langword="null"/> for any other expression.
  /// </summary>
  private IrExpr? StructMember(ExpressionSyntax expression, IrType type) {
    if (expression is not (IdentifierNameSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax) || this._structs.Count == 0
        || model.GetSymbolInfo(expression).Symbol is not { ContainingType: { } owner } member || !this._structs.ContainsKey(owner))
      return null;

    switch (member) {
      case IFieldSymbol or IPropertySymbol or IParameterSymbol when expression is IdentifierNameSyntax && this._fields.TryGetValue(member, out var field) && this._receiver is { } receiver:
        return new IrFieldLoad(new IrLocalRef(receiver), field);
      case IPropertySymbol property when this.IsGetter(property):
        return new IrCall(this.BaseName(property), type, property.IsStatic ? [] : [this.StructReceiver(PlaceOf(expression), expression, property.GetMethod!, [])]);
      case IMethodSymbol { IsStatic: false } method when this._qualified.ContainsKey(method):
        var arguments = ((InvocationExpressionSyntax)expression).ArgumentList.Arguments;
        return new IrCall(this.NameOf(method), type, [this.StructReceiver(PlaceOf(((InvocationExpressionSyntax)expression).Expression), expression, method, arguments), .. this.Arguments(method, arguments, expression)]);
      default:
        return null;
    }
  }

  /// <summary>
  /// The struct a member is reached through, as a value. C# hands over the place it is in, so neither the
  /// arguments nor the method may change that place.
  /// </summary>
  /// <param name="place">The place, or <see langword="null"/> where the member is reached by its name alone.</param>
  /// <param name="access">The use of the member.</param>
  /// <param name="method">The method, or an accessor of the property.</param>
  /// <param name="arguments">What is evaluated between the struct and the call.</param>
  private IrExpr StructReceiver(ExpressionSyntax? place, ExpressionSyntax access, IMethodSymbol method, IReadOnlyList<SyntaxNode> arguments) {
    if (place is null || Bare(place) is ThisExpressionSyntax)
      return this.OwnStruct(access, arguments);

    var value = this.Value(place);
    if (this.RootOf(place) is not { } root)
      return value;

    var name = method.AssociatedSymbol?.Name ?? method.Name;
    var isOwn = root is { IsReference: false } && Bare(place) is IdentifierNameSyntax or MemberAccessExpressionSyntax && IsVariable(value);
    var isCaptured = isOwn && this.IsCaptured(access, root.Name);
    if (arguments.Any(argument => isOwn ? WritesRoot(argument) || (isCaptured && RunsCode(argument)) : !this.LeavesPlaces(model, argument, [])))
      throw new UnsupportedException(access, $"a call of {method.ContainingType.Name}.{name} whose arguments may change the struct");

    return isOwn && !isCaptured || this.LeavesPlaces(method, [])
      ? value
      : throw new UnsupportedException(access, $"a call of {method.ContainingType.Name}.{name}, which may change the place the struct is in");

    bool RunsCode(SyntaxNode argument) => this.EffectsOf(argument as ExpressionSyntax ?? ((ArgumentSyntax)argument).Expression).AnyField;

    bool WritesRoot(SyntaxNode argument) => argument.DescendantNodes().OfType<ExpressionSyntax>().Select(WrittenBy).OfType<ExpressionSyntax>()
      .Any(target => target.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(name => this.VariableOf(name) == root));

    static bool IsVariable(IrExpr value) => value is IrLocalRef || value is IrFieldLoad { Target: var target } && target.Type.IsStruct && IsVariable(target);
  }

  /// <summary>What a member is reached through, or <see langword="null"/> for a name alone.</summary>
  private static ExpressionSyntax? PlaceOf(ExpressionSyntax access) => (access as MemberAccessExpressionSyntax)?.Expression;

  private static readonly IrLocal _elsewhere = new("$elsewhere", IrType.I32);

  /// <summary>The variable a place is in, <see cref="_elsewhere"/> for a place in an object, an array or a field, or <see langword="null"/> for a value that is in no place.</summary>
  private IrLocal? RootOf(ExpressionSyntax place) => Bare(place) switch {
    ThisExpressionSyntax => this._receiver,
    IdentifierNameSyntax name => this.VariableOf(name) ?? (this.IsReceiverField(name) ? this._receiver : _elsewhere),
    MemberAccessExpressionSyntax member when this.FieldOf(member) is not null && this.IsStructValue(member.Expression) => this.RootOf(member.Expression),
    MemberAccessExpressionSyntax member when model.GetSymbolInfo(member).Symbol is IPropertySymbol property && !this._fields.ContainsKey(property) => null,
    MemberAccessExpressionSyntax or ElementAccessExpressionSyntax => _elsewhere,
    _ => null
  };

  /// <summary>Whether a bare name is a field of the struct the function was called on.</summary>
  private bool IsReceiverField(IdentifierNameSyntax name) => this._receiver is { Type.IsStruct: true } && model.GetSymbolInfo(name).Symbol is { } symbol && this._fields.ContainsKey(symbol);

  /// <summary>Whether a function inside the member an expression stands in names a variable, which it could then change.</summary>
  private bool IsCaptured(ExpressionSyntax use, string variable) => use.Ancestors().OfType<MemberDeclarationSyntax>().First().DescendantNodes()
    .Where(node => node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
    .Any(function => function.DescendantTokens().Any(token => token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText == variable));

  /// <summary>
  /// Whether running a method cannot change a struct that is in a field or an array: it and everything of the
  /// source it calls writes variables of its own, and elsewhere only what is no struct and no part of one. A
  /// delegate and a method another class may override are taken to change one.
  /// </summary>
  private bool LeavesPlaces(ISymbol member, HashSet<ISymbol> seen) {
    if (!seen.Add(member))
      return true;

    if (member.IsVirtual || member.IsAbstract || member.IsOverride && !member.ContainingType.IsValueType || member.ContainingType.TypeKind == TypeKind.Interface)
      return false;

    return member.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax()).All(declaration => this.LeavesPlaces(model.Of(declaration.SyntaxTree), declaration, seen));
  }

  private bool LeavesPlaces(BoundModel semantics, SyntaxNode code, HashSet<ISymbol> seen) {
    foreach (var node in code.DescendantNodes().OfType<ExpressionSyntax>()) {
      if (WrittenBy(node) is { } target && !IsHarmless(semantics, target) || semantics.GetTypeInfo(node).Type?.TypeKind == TypeKind.Delegate)
        return false;

      var leaves = semantics.GetSymbolInfo(node).Symbol switch {
        // The constructor of a class of the source may do anything; that of a struct gives fields values, or is a function.
        IMethodSymbol { MethodKind: MethodKind.Constructor, ContainingType: var made } constructor => made.IsValueType ? this.LeavesPlacesMaking(constructor, seen) : made.DeclaringSyntaxReferences.IsEmpty,
        ISymbol member and (IPropertySymbol or IMethodSymbol) => this.LeavesPlaces(member, seen),
        _ => true
      };
      if (!leaves)
        return false;
    }

    return true;
  }

  /// <summary>Whether making a struct cannot change one that is in a field or an array.</summary>
  private bool LeavesPlacesMaking(IMethodSymbol constructor, HashSet<ISymbol> seen)
    => !this._makers.TryGetValue(constructor, out var maker) || this.LeavesPlaces(constructor, seen)
      && ((maker.Declaration as ConstructorDeclarationSyntax)?.Initializer is not { } chained || maker.Model.GetSymbolInfo(chained).Symbol is IMethodSymbol target && this.LeavesPlacesMaking(target, seen));

  /// <summary>Whether writing a target leaves every struct in a field or an array as it is.</summary>
  private static bool IsHarmless(BoundModel semantics, ExpressionSyntax target) {
    // A constructor of a struct writes the fields of the one it makes.
    if (Bare(target) is IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } && semantics.GetSymbolInfo(target).Symbol is { IsStatic: false, ContainingType.IsValueType: true } and (IFieldSymbol or IPropertySymbol)
        && target.Ancestors().OfType<MemberDeclarationSyntax>().First() is ConstructorDeclarationSyntax)
      return true;

    switch (Bare(target)) {
      case DeclarationExpressionSyntax:
        return true;
      case TupleExpressionSyntax targets:
        return targets.Arguments.All(element => IsHarmless(semantics, element.Expression));
      case ElementAccessExpressionSyntax element:
        return semantics.GetTypeInfo(element).Type is { SpecialType: not SpecialType.None };
      case MemberAccessExpressionSyntax { Expression: var owner } when semantics.GetTypeInfo(owner).Type is { IsValueType: true } && semantics.GetSymbolInfo(owner).Symbol is not INamedTypeSymbol:
        return IsHarmless(semantics, owner) && semantics.GetSymbolInfo(owner).Symbol is ILocalSymbol or IParameterSymbol;
      default:
        return semantics.GetSymbolInfo(target).Symbol switch {
          ILocalSymbol local => local.RefKind == RefKind.None,
          // What a parameter passed by reference reaches is looked at where it is passed.
          IParameterSymbol parameter => !parameter.IsThis,
          IDiscardSymbol => true,
          IFieldSymbol field => (field.IsStatic || !field.ContainingType.IsValueType) && field.Type.SpecialType != SpecialType.None,
          _ => false
        };
    }
  }

}
