using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The hierarchies of the classes of a file: a base class of the file, interfaces of the file with
/// methods, properties and indexers, <c>abstract</c>, <c>virtual</c>, <c>override</c> and <c>sealed
/// override</c> methods, implicit and explicit implementations, <c>base.M(…)</c> and
/// <c>base(…)</c>, and the type tests <c>is</c>, <c>is T t</c>, <c>as</c> and casts. Hiding a member
/// of a base class, default interface methods, generic interfaces, overriding
/// a member of <c>object</c> and a virtual call on the object a constructor is making are refused.
/// </summary>
internal sealed partial class Lowering {

  private readonly Dictionary<INamedTypeSymbol, IrInterfaceType> _interfaces = new(SymbolEqualityComparer.Default);

  /// <summary>The source of every call of a method, by identity, which a diagnostic about the call points at.</summary>
  private readonly Dictionary<IrMethodCall, (string Path, SyntaxNode Node)> _sites = new(ReferenceEqualityComparer.Instance);

  /// <summary>The methods of the interfaces of the file.</summary>
  private readonly HashSet<IrMethod> _signatures = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// Gives every class its base class and its interfaces, refusing a base class or an interface the
  /// file does not declare, and orders the declarations so that an interface comes after those it
  /// extends and a class after its base class: a method can then name the one it overrides or implements.
  /// </summary>
  private List<TypeDeclarationSyntax> Hierarchy(IReadOnlyList<(string Path, BoundModel Model, TypeDeclarationSyntax Type)> declarations) {
    var depths = new Dictionary<TypeDeclarationSyntax, int>();
    foreach (var (file, semantics, type) in declarations) {
      path = file;
      model = semantics;
      var symbol = semantics.GetDeclaredSymbol(type)!;
      if (type is InterfaceDeclarationSyntax) {
        depths[type] = symbol.AllInterfaces.Length;
        continue;
      }

      var depth = 0;
      for (var ancestor = symbol.BaseType; this.ClassOf(ancestor) is not null; ancestor = ancestor!.BaseType)
        ++depth;

      depths[type] = depth + 1000;
      var declared = this._classes[symbol];
      IrClassType? @base = null;
      var interfaces = new List<IrInterfaceType>();
      try {
        foreach (var listed in type is RecordDeclarationSyntax ? [] : BasesOf(symbol)) {
          var named = semantics.GetTypeInfo(listed.Type).Type as INamedTypeSymbol;
          // Two parts of a class may list the same one.
          if (named is { TypeKind: TypeKind.Interface } && this._interfaces.TryGetValue(named, out var contract))
            interfaces.AddRange(interfaces.Contains(contract) ? [] : [contract]);
          else if (IsLeftOut(named) || (named is { TypeKind: TypeKind.Interface } && StreamClasses.Declares(listed)))
            continue;
          else if (named is { TypeKind: TypeKind.Interface })
            throw new UnsupportedException(listed, named.IsGenericType ? "a generic interface" : $"the interface {named.Name}, which the file does not declare");
          else
            @base = this.ClassOf(named) ?? throw new UnsupportedException(listed, $"inheritance from {named?.Name}, which the file does not declare");
        }
      } catch (UnsupportedException unsupported) {
        this.Report(unsupported);
      }

      declared.Inherit(@base, interfaces);
      this.FindLent(symbol);
    }

    return [.. declarations.Select(entry => entry.Type).OrderBy(type => depths[type])];
  }

  /// <summary>An interface: methods, properties and indexers without bodies, each the signature of its implementations.</summary>
  private void Interface(TypeDeclarationSyntax type) {
    var symbol = model.GetDeclaredSymbol(type)!;
    var declared = this._interfaces[symbol];
    foreach (var modifier in type.Modifiers)
      if (modifier.Kind() is not (SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword))
        throw new UnsupportedException(type, $"a {modifier.Text} interface");

    if (type.TypeParameterList is { } parameters)
      throw new UnsupportedException(parameters, parameters.Parameters.Any(parameter => parameter.VarianceKeyword.RawKind != 0) ? "variance (in or out on a type parameter)" : "a generic interface");

    if (type.AttributeLists.SelectMany(list => list.Attributes).FirstOrDefault() is { } attribute)
      throw new UnsupportedException(attribute, $"the attribute {attribute.Name}");

    var bases = new List<IrInterfaceType>();
    foreach (var listed in type.BaseList?.Types ?? []) {
      var named = (INamedTypeSymbol)model.GetTypeInfo(listed.Type).Type!;
      if (IsLeftOut(named))
        continue;

      bases.Add(this._interfaces.TryGetValue(named, out var inherited)
        ? inherited
        : throw new UnsupportedException(listed, named.IsGenericType ? "a generic interface" : $"the interface {named.Name}, which the file does not declare"));
    }

    var methods = new List<IrMethod>();
    var properties = new List<IrProperty>();
    var receiver = IrType.Object(declared);
    var names = new MemberNames(declared.Name, model.GetDeclaredSymbol(type)!);
    var signature = (IMethodSymbol method, SyntaxNode node, string name, string function, IEnumerable<ParameterSyntax> parameters, IrMethodKind kind) => {
      var made = new IrMethod(name, function, false) { Dispatch = IrDispatch.Abstract, Kind = kind };
      methods.Add(made);
      this._signatures.Add(made);
      this._methods[method] = made;
      this.Body(declared, () => this.Function(function, false, method, node, parameters, new IrLocal("this", receiver), null, null, null));
      return made;
    };

    foreach (var member in type.Members) {
      if (RefuseStaticMember(member))
        continue;

      if (member.Modifiers.Count > 0)
        throw new UnsupportedException(member, $"a {member.Modifiers[0].Text} interface member");

      switch (member) {
        case MethodDeclarationSyntax method when method.Body is not null || method.ExpressionBody is not null:
          throw new UnsupportedException(method, "a default interface method");
        case MethodDeclarationSyntax { TypeParameterList: { } generic }:
          throw new UnsupportedException(generic, "a generic method");
        case MethodDeclarationSyntax method:
          var methodSymbol = model.GetDeclaredSymbol(method)!;
          signature(methodSymbol, method, methodSymbol.Name, names.Next(methodSymbol.Name), method.ParameterList.Parameters, IrMethodKind.Method);
          break;
        case PropertyDeclarationSyntax property when property.AccessorList?.Accessors.Any(accessor => accessor.Body is not null || accessor.ExpressionBody is not null) != false:
          throw new UnsupportedException(property, "a default interface method");
        case PropertyDeclarationSyntax property:
          var propertySymbol = model.GetDeclaredSymbol(property)!;
          var getter = propertySymbol.GetMethod is { } get ? signature(get, property, propertySymbol.Name, $"{declared.Name}.get_{propertySymbol.Name}", [], IrMethodKind.Getter) : null;
          var setter = propertySymbol.SetMethod is { } set ? signature(set, property, propertySymbol.Name, $"{declared.Name}.set_{propertySymbol.Name}", [], IrMethodKind.Setter) : null;
          var made = new IrProperty(propertySymbol.Name, this.ClassFieldType(propertySymbol.Type, property.Type)) { Getter = getter, Setter = setter };
          this._properties[propertySymbol] = made;
          properties.Add(made);
          break;
        case IndexerDeclarationSyntax indexer when indexer.AccessorList?.Accessors.Any(accessor => accessor.Body is not null || accessor.ExpressionBody is not null) != false:
          throw new UnsupportedException(indexer, "a default interface method");
        case IndexerDeclarationSyntax indexer:
          RefuseIndexer(indexer);
          foreach (var (accessor, _, _) in AccessorsOf(indexer, model.GetDeclaredSymbol(indexer)!)) {
            var item = this.KeptName(symbol, AccessorName(accessor), methods.Select(method => method.Name).Concat(this.ExtendedAccessors(symbol)));
            signature(accessor, indexer, item, names.Next(item), indexer.ParameterList.Parameters, IrMethodKind.Method);
          }

          break;
        default:
          throw new UnsupportedException(member, Refused(member) ?? "an interface member other than a method, a property or an indexer");
      }
    }

    declared.DefineMembers(methods, properties, bases);
  }

  /// <summary>
  /// A method with the dispatch its modifiers give it - abstract, virtual, an override of the method
  /// of a base class it replaces, or a sealed override - and the methods of interfaces it implements.
  /// </summary>
  private IrMethod Dispatched(IMethodSymbol symbol, MethodDeclarationSyntax node, IrMethod method) {
    this.NotHiding(symbol, node);
    if (symbol.IsStatic)
      return method;

    if (symbol.OverriddenMethod is { } overridden) {
      if (!this._methods.TryGetValue(overridden, out var replaced))
        throw new UnsupportedException(node, overridden.ContainingType.SpecialType == SpecialType.System_Object
          ? $"overriding the object member {overridden.Name}"
          : $"overriding {overridden.ContainingType.Name}.{overridden.Name}, which the file does not declare");

      method = method with { Dispatch = IrDispatch.Override, Overrides = replaced, IsSealedOverride = symbol.IsSealed };
    } else if (symbol.IsAbstract) {
      method = method with { Dispatch = IrDispatch.Abstract };
    } else if (symbol.IsVirtual) {
      method = method with { Dispatch = IrDispatch.Virtual };
    } else {
      method = method with { Dispatch = this.DispatchOf(symbol) };
    }

    if (this._lent.Contains(symbol))
      this._lentMethods[symbol] = (path, model, node);

    return method with { Implements = this.InterfaceMembers(symbol) };
  }

  /// <summary>
  /// Refuses a member that hides a member of the same name of a base class of the file, with or without <c>new</c>, and an
  /// explicit implementation that shares its name with another member (#3313): C# keeps <c>I.M</c> and <c>M</c> apart, but
  /// both are <c>M</c> in the IR, where a target would call the one for the other.
  /// </summary>
  private void NotHiding(ISymbol symbol, SyntaxNode node) {
    if (symbol.IsOverride)
      return;

    var name = MemberNames.Of(symbol);
    for (var ancestor = symbol.ContainingType.BaseType; this.ClassOf(ancestor) is not null; ancestor = ancestor!.BaseType)
      if (ancestor!.GetMembers().Any(member => !member.IsImplicitlyDeclared && MemberNames.Of(member) == name))
        throw new UnsupportedException(node, "new member hiding");

    if (MemberNames.Implemented(symbol) is not null && symbol.ContainingType.GetMembers().Any(member => !SymbolEqualityComparer.Default.Equals(member, symbol)
        && MemberNames.Of(member) == name && !AreOverloads(member, symbol)))
      throw new UnsupportedException(node, $"an explicit implementation beside a member of its name, {name}");
  }

  /// <summary>Whether two members of one name are methods whose parameters differ, which a call tells apart.</summary>
  private static bool AreOverloads(ISymbol first, ISymbol second)
    => first is IMethodSymbol { Parameters: var some } && second is IMethodSymbol { Parameters: var others }
      && !some.Select(parameter => parameter.Type).SequenceEqual(others.Select(parameter => parameter.Type), SymbolEqualityComparer.Default);

  /// <summary>The methods of the interfaces of the file that a method of a class implements, implicitly or explicitly, or by an override of the abstract method that does.</summary>
  private List<IrMethod> InterfaceMembers(IMethodSymbol? symbol) {
    if (symbol is null)
      return [];

    var owner = symbol.ContainingType;
    return [.. owner.AllInterfaces.Where(this._interfaces.ContainsKey).SelectMany(contract => contract.GetMembers().OfType<IMethodSymbol>())
      .Where(member => owner.FindImplementationForInterfaceMember(member) is { } made
        && (SymbolEqualityComparer.Default.Equals(made, symbol) || made.IsAbstract && SymbolEqualityComparer.Default.Equals(made, symbol.OverriddenMethod)))
      .Select(member => this._methods.GetValueOrDefault(member)).OfType<IrMethod>()];
  }

  /// <summary>How a call written as an access selects its method: <c>base.</c> statically, a method of an interface through it, a virtual method by the receiver's class.</summary>
  private IrMethodCallKind CallKind(ExpressionSyntax access, IrMethod method)
    => access is MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax } && !this.IsDirectInLoose(access, method) ? IrMethodCallKind.Base
      : this._signatures.Contains(method) ? IrMethodCallKind.Interface
      : method.IsVirtual ? IrMethodCallKind.Virtual
      : IrMethodCallKind.Direct;

  /// <summary>The source of a call, which a diagnostic about it points at.</summary>
  private IrMethodCall Site(IrMethodCall call, SyntaxNode node) {
    this._sites[call] = (path, node);
    return call;
  }

  /// <summary>
  /// The call of the constructor of the base class a constructor of a derived class begins with: the
  /// one <c>base(…)</c> names, or the base class's constructor without parameters; nothing for a
  /// class without a base class.
  /// </summary>
  private List<IrStmt> BaseCall(INamedTypeSymbol type, SyntaxNode? initializer, ArgumentListSyntax? list, SyntaxNode node) {
    if (this.ClassOf(type)?.Base is null)
      return [];

    // Without base(…) the compiler takes the one without parameters before one whose parameters all have a default.
    var target = initializer is not null
      ? (IMethodSymbol)model.GetSymbolInfo(initializer).Symbol!
      : type.BaseType!.InstanceConstructors.Where(constructor => constructor.Parameters.All(parameter => parameter.IsOptional) && model.Compilation.IsSymbolAccessibleWithin(constructor, type))
        .MinBy(constructor => constructor.Parameters.Length)
        ?? throw new UnsupportedException(node, "a constructor without base(...) in a class whose base class has no constructor without parameters");
    IReadOnlyList<ArgumentSyntax> given = list is null ? [] : list.Arguments;
    var (creator, arguments) = LibraryClass(target.ContainingType) is { } library
      ? this.LibraryCreation(library, target, given, initializer ?? node)
      : this._creators.TryGetValue(target, out var made)
        ? (made, this.ByValue(target, given, initializer ?? node))
        : throw new UnsupportedException(node, $"deriving from {target.ContainingType.Name}, which is refused");
    return [new IrExprStmt(new IrCall(creator.Function, IrType.Void, [new IrLocalRef(this._receiver!), .. arguments]))];
  }

  /// <summary>A reference as its own type, for a type test or a cast.</summary>
  private IrExpr ObjectValue(ExpressionSyntax expression) {
    var value = this.Natural(expression, this.Map(model.GetTypeInfo(expression).Type, expression));
    return value.Type.IsObject ? value : throw new UnsupportedException(expression, $"a type test or a cast of a value of the type {value.Type}");
  }

  /// <summary>
  /// <c>base</c>, a type test, a cast or an <c>as</c> to a class or an interface of the file, or
  /// <see langword="null"/> for any other expression. An upcast is the value itself.
  /// </summary>
  private IrExpr? Conversion(ExpressionSyntax expression, IrType type) {
    switch (expression) {
      case BaseExpressionSyntax:
        return this._receiver is { } receiver ? new IrLocalRef(receiver) : null;
      case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.IsExpression } test when this.ReferenceOf(model.GetTypeInfo(test.Right).Type) is { } tested:
        return new IrTypeTest(this.ObjectValue(test.Left), tested);
      case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AsExpression } conversion when this.ReferenceOf(model.GetTypeInfo(conversion.Right).Type) is { } converted:
        return new IrAsCast(converted, this.ObjectValue(conversion.Left));
      case CastExpressionSyntax cast when this.ReferenceOf(model.GetTypeInfo(cast.Type).Type) is { } target:
        var value = this.ObjectValue(cast.Expression);
        return value.Type.IsAssignableTo(target) ? value : new IrCast(target, value);
      case IsPatternExpressionSyntax { Pattern: var pattern } test when this.PatternType(pattern) is { } tested:
        return new IrTypeTest(this.ObjectValue(test.Expression), tested);
      case IsPatternExpressionSyntax { Pattern: UnaryPatternSyntax { Pattern: var pattern } } test when this.PatternType(pattern) is { } tested:
        return new IrUnary(IrUnaryOp.LogicalNot, new IrTypeTest(this.ObjectValue(test.Expression), tested));
      case IsPatternExpressionSyntax { Pattern: DeclarationPatternSyntax } pattern:
        throw new UnsupportedException(pattern, "a pattern declaration outside the condition of an if");
      default:
        return null;
    }
  }

  /// <summary>The class or interface of the file a pattern tests for - <c>T</c>, which the parser may read as a constant - or <see langword="null"/>.</summary>
  private IrType? PatternType(PatternSyntax pattern) => pattern switch {
    TypePatternSyntax type => this.ReferenceOf(model.GetTypeInfo(type.Type).Type),
    ConstantPatternSyntax constant when model.GetSymbolInfo(constant.Expression).Symbol is INamedTypeSymbol named => this.ReferenceOf(named),
    _ => null
  };

  /// <summary>
  /// <c>if (x is T t) …</c>: the test of <c>x</c>, and in the branch taken the variable <c>t</c>
  /// declared with <c>x</c> cast to <c>T</c>; says whether the statement was one. The variable may be
  /// used only in that branch.
  /// </summary>
  private bool PatternIf(IfStatementSyntax conditional, List<IrStmt> into) {
    if (conditional.Condition is not IsPatternExpressionSyntax { Pattern: DeclarationPatternSyntax { Designation: SingleVariableDesignationSyntax name } declaration } pattern)
      return false;

    var isValueTested = this.ValueTested(declaration) is not null;
    if (this.ReferenceOf(model.GetTypeInfo(declaration.Type).Type) is not { } target)
      return isValueTested ? false : throw new UnsupportedException(declaration, "a pattern declaration of a type other than a class or an interface");

    var symbol = (ILocalSymbol)model.GetDeclaredSymbol(name)!;
    var scope = conditional.Parent!;
    if (scope.DescendantNodes().OfType<IdentifierNameSyntax>().Any(use => use.Identifier.Text == symbol.Name && !conditional.Statement.Contains(use)
        && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(use).Symbol, symbol)))
      return isValueTested ? false : throw new UnsupportedException(name, "a pattern variable used outside the statement its if guards");

    var value = this.ObjectValue(pattern.Expression);
    if (value is not IrLocalRef) {
      var temporary = this.Local($"$t{this._localBase + this._locals.Count}", value.Type);
      into.Add(new IrDeclare(temporary, value));
      value = new IrLocalRef(temporary);
    }

    var variable = this.Local(symbol.Name, target);
    this._variables[symbol] = variable;
    var then = this.Body(conditional.Statement);
    var cast = value.Type.IsAssignableTo(target) ? value : new IrCast(target, value);
    into.Add(new IrIf(new IrTypeTest(value, target), new IrBlock([new IrDeclare(variable, cast), .. then.Statements]),
      conditional.Else is null ? null : this.Body(conditional.Else.Statement)));
    return true;
  }

  /// <summary>Refuses every virtual or interface call on the object a constructor is making, which the module would reach (see <see cref="IrConstruction"/>).</summary>
  private void Constructed(IrModule module) {
    // A field initializer of C# runs before the base constructor: no call an override implements is the same in its order (#1402).
    foreach (var (_, call) in IrConstruction.VirtualCalls(module, strict: true)) {
      if (this.IsLentSlot(call.Method))
        continue;

      var (file, node) = this._sites[call];
      path = file;
      this.Report(new UnsupportedException(node, "a virtual call on 'this' during construction"));
    }
  }

}
