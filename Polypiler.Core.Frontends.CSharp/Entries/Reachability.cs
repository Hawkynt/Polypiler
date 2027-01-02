using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// What a set of entries needs of the types and members the files declare (#4570). It follows the names the
/// source has, not the calls a run makes: a member that is named is needed with its whole declaration. Of a
/// type that is needed, these are needed without being named: its instance fields, its static constructor,
/// the members that stand for an external or a needed one of a base or an interface, those the compiler
/// calls by themselves, and all its constructors where none is named.
/// </summary>
internal sealed class Reachability {

  /// <summary>Members a construct of the language calls without naming them.</summary>
  private static readonly HashSet<string> _implied = new(StringComparer.Ordinal) {
    "GetEnumerator", "GetAsyncEnumerator", "MoveNext", "MoveNextAsync", "Current", "Dispose", "DisposeAsync", "GetPinnableReference", "Slice", "Length", "Count",
    "GetAwaiter", "GetResult", "IsCompleted", "AppendLiteral", "AppendFormatted", "op_Implicit", "op_Explicit", "op_True", "op_False"
  };

  /// <summary>Operators the language wants declared in pairs, and the plain one beside a checked one.</summary>
  private static readonly Dictionary<string, string> _partners = new(StringComparer.Ordinal) {
    ["op_Equality"] = "op_Inequality", ["op_Inequality"] = "op_Equality", ["op_LessThan"] = "op_GreaterThan", ["op_GreaterThan"] = "op_LessThan",
    ["op_LessThanOrEqual"] = "op_GreaterThanOrEqual", ["op_GreaterThanOrEqual"] = "op_LessThanOrEqual", ["op_CheckedAddition"] = "op_Addition",
    ["op_CheckedSubtraction"] = "op_Subtraction", ["op_CheckedMultiply"] = "op_Multiply", ["op_CheckedDivision"] = "op_Division", ["op_CheckedExplicit"] = "op_Explicit",
    ["op_CheckedIncrement"] = "op_Increment", ["op_CheckedDecrement"] = "op_Decrement", ["op_CheckedUnaryNegation"] = "op_UnaryNegation"
  };

  private readonly CSharpCompilation _compilation;
  private readonly Dictionary<SyntaxTree, SemanticModel> _models = [];
  private readonly HashSet<ISymbol> _reached = new(SymbolEqualityComparer.Default);
  private readonly List<INamedTypeSymbol> _types = [];
  private readonly Queue<ISymbol> _pending = new();

  /// <summary>Static fields whose initializers were found to change nothing but themselves.</summary>
  private readonly HashSet<ISymbol> _quiet = new(SymbolEqualityComparer.Default);

  private Reachability(CSharpCompilation compilation) => this._compilation = compilation;

  /// <summary>Follows the entries.</summary>
  /// <param name="compilation">The files; they may have errors.</param>
  /// <param name="entries">The symbols to start from; a type stands for its public and protected members.</param>
  public static Reachability Of(CSharpCompilation compilation, IEnumerable<ISymbol> entries) {
    var reachability = new Reachability(compilation);
    foreach (var entry in entries) {
      reachability.Reach(entry);
      if (entry is INamedTypeSymbol type)
        foreach (var member in type.GetMembers().Where(member => member.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal))
          reachability.Reach(member);
    }

    reachability.Follow();
    return reachability;
  }

  /// <summary>Whether a declared type or member is needed.</summary>
  public bool Needs(ISymbol symbol) => this._reached.Contains(symbol);

  /// <summary>The model of a tree, made once.</summary>
  public SemanticModel Model(SyntaxTree tree) => this._models.TryGetValue(tree, out var model) ? model : this._models[tree] = this._compilation.GetSemanticModel(tree);

  private void Follow() {
    do {
      while (this._pending.TryDequeue(out var symbol))
        this.Declaration(symbol);

      for (var index = 0; index < this._types.Count; ++index)
        this.Implied(this._types[index]);
      if (this._pending.Count > 0)
        continue;

      // Only now is it known that nothing names a constructor of a type.
      foreach (var type in this._types.ToList())
        if (Constructors(type).ToList() is { Count: > 0 } constructors && !type.InstanceConstructors.Any(this._reached.Contains))
          constructors.ForEach(this.Reach);
    } while (this._pending.Count > 0);
  }

  private void Reach(ISymbol? symbol) {
    switch (symbol) {
      case null or INamespaceSymbol or IErrorTypeSymbol or ITypeParameterSymbol or IDynamicTypeSymbol:
        return;
      case IAliasSymbol alias:
        this.Reach(alias.Target);
        return;
      case IArrayTypeSymbol array:
        this.Reach(array.ElementType);
        return;
      case IPointerTypeSymbol pointer:
        this.Reach(pointer.PointedAtType);
        return;
      case INamedTypeSymbol type:
        foreach (var argument in type.TypeArguments)
          if (!SymbolEqualityComparer.Default.Equals(argument, type))
            this.Reach(argument);
        this.Reach(type.ContainingType);
        if (IsDeclared(type.OriginalDefinition) && this._reached.Add(type.OriginalDefinition)) {
          this._types.Add(type.OriginalDefinition);
          this._pending.Enqueue(type.OriginalDefinition);
        }

        return;
      case IMethodSymbol { ReducedFrom: { } extension }:
        this.Reach(extension);
        return;
      case IMethodSymbol { MethodKind: MethodKind.LocalFunction or MethodKind.AnonymousFunction }:
        return;
      case IMethodSymbol { AssociatedSymbol: { } owner }:
        this.Reach(owner);
        return;
      case IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol:
        break;
      default:
        return;
    }

    if (symbol is IMethodSymbol method)
      foreach (var argument in method.TypeArguments)
        this.Reach(argument);

    this.Reach(symbol.ContainingType);
    var member = symbol.OriginalDefinition;
    if (IsDeclared(member) && this._reached.Add(member))
      this._pending.Enqueue(member);
  }

  private static bool IsDeclared(ISymbol symbol) => !symbol.DeclaringSyntaxReferences.IsEmpty;

  /// <summary>What a declaration names: all of a member, and of a type that has members what is said before them.</summary>
  private void Declaration(ISymbol symbol) {
    if (symbol is IMethodSymbol method) {
      this.Reach(method.PartialDefinitionPart);
      this.Reach(method.PartialImplementationPart);
      this.Reach(method.OverriddenMethod);
      foreach (var implemented in method.ExplicitInterfaceImplementations)
        this.Reach(implemented);
    } else if (symbol is IPropertySymbol property) {
      this.Reach(property.PartialDefinitionPart);
      this.Reach(property.PartialImplementationPart);
      this.Reach(property.OverriddenProperty);
      foreach (var implemented in property.ExplicitInterfaceImplementations)
        this.Reach(implemented);
    } else if (symbol is IEventSymbol raised) {
      this.Reach(raised.OverriddenEvent);
    }

    if (_partners.TryGetValue(symbol.Name, out var partner))
      foreach (var other in symbol.ContainingType?.GetMembers(partner) ?? [])
        this.Reach(other);

    foreach (var reference in symbol.DeclaringSyntaxReferences) {
      var node = reference.GetSyntax();
      if (node is VariableDeclaratorSyntax)
        node = node.FirstAncestorOrSelf<BaseFieldDeclarationSyntax>() ?? node;

      if (symbol is not INamedTypeSymbol && node is TypeDeclarationSyntax)
        continue;

      foreach (var child in node is TypeDeclarationSyntax type ? type.ChildNodes().Where(child => child is not MemberDeclarationSyntax) : [node])
        this.Names(child, this.Reach);
    }
  }

  /// <summary>Gives every symbol a piece of source names, or has the compiler call, to an action.</summary>
  private void Names(SyntaxNode root, Action<ISymbol?> found) {
    var model = this.Model(root.SyntaxTree);
    foreach (var node in root.DescendantNodesAndSelf()) {
      if (node is not (ExpressionSyntax or AttributeSyntax or ConstructorInitializerSyntax or PrimaryConstructorBaseTypeSyntax or SelectOrGroupClauseSyntax or OrderingSyntax or QueryClauseSyntax or StatementSyntax or PositionalPatternClauseSyntax))
        continue;

      switch (node) {
        case CommonForEachStatementSyntax loop:
          var each = model.GetForEachStatementInfo(loop);
          found(each.GetEnumeratorMethod);
          found(each.MoveNextMethod);
          found(each.CurrentProperty);
          found(each.DisposeMethod);
          found(each.ElementConversion.MethodSymbol);
          if (loop is ForEachVariableStatementSyntax parts)
            Deconstructed(model.GetDeconstructionInfo(parts));
          continue;
        case StatementSyntax:
          continue;
        case QueryClauseSyntax clause:
          var query = model.GetQueryClauseInfo(clause);
          found(query.CastInfo.Symbol);
          found(query.OperationInfo.Symbol);
          continue;
        case AwaitExpressionSyntax wait:
          found(model.GetAwaitExpressionInfo(wait).GetAwaiterMethod);
          break;
        case AssignmentExpressionSyntax { Left: TupleExpressionSyntax or DeclarationExpressionSyntax } taken:
          Deconstructed(model.GetDeconstructionInfo(taken));
          break;
        case InitializerExpressionSyntax { RawKind: (int)SyntaxKind.CollectionInitializerExpression } added:
          foreach (var element in added.Expressions)
            found(model.GetCollectionInitializerSymbolInfo(element).Symbol);
          break;
      }

      var info = model.GetSymbolInfo(node);
      found(info.Symbol);
      foreach (var candidate in info.CandidateSymbols)
        found(candidate);
      if (node is ExpressionSyntax expression)
        found(model.GetConversion(expression).MethodSymbol);
    }

    void Deconstructed(DeconstructionInfo taken) {
      found(taken.Method);
      found(taken.Conversion?.MethodSymbol);
      foreach (var nested in taken.Nested)
        Deconstructed(nested);
    }
  }

  /// <summary>What a needed type brings with it without being named.</summary>
  private void Implied(INamedTypeSymbol type) {
    foreach (var member in type.GetMembers())
      if (member is not INamedTypeSymbol && IsDeclared(member) && !this._reached.Contains(member) && this.IsImplied(type, member))
        this.Reach(member);

    if (type.TypeKind is TypeKind.Class or TypeKind.Struct)
      foreach (var member in type.AllInterfaces.SelectMany(implemented => implemented.GetMembers()))
        if (this.IsNeeded(member) && type.FindImplementationForInterfaceMember(member) is { } implementation)
          this.Reach(implementation);

    // A constructor that names no other calls the one of the base without arguments.
    if (type.BaseType is { } inherited && IsDeclared(inherited.OriginalDefinition) && (!Constructors(type).Any() || Constructors(type).Any(made => this._reached.Contains(made) && made.DeclaringSyntaxReferences[0].GetSyntax() is ConstructorDeclarationSyntax { Initializer: null })))
      foreach (var constructor in Constructors(inherited.OriginalDefinition).Where(constructor => constructor.Parameters.All(parameter => parameter.IsOptional || parameter.IsParams)))
        this.Reach(constructor);
  }

  private bool IsImplied(INamedTypeSymbol type, ISymbol member) => member switch {
    _ when _implied.Contains(member.Name) || type.TypeKind == TypeKind.Enum => true,
    IFieldSymbol { IsConst: true } => false,
    IFieldSymbol { IsStatic: true } field => !this.IsQuiet(field),
    IFieldSymbol => true,
    IMethodSymbol { MethodKind: MethodKind.StaticConstructor or MethodKind.Destructor } => true,
    IMethodSymbol { OverriddenMethod: { } overridden } => this.IsNeeded(overridden),
    IPropertySymbol { OverriddenProperty: { } overridden } => this.IsNeeded(overridden),
    IEventSymbol { OverriddenEvent: { } overridden } => this.IsNeeded(overridden),
    // The equality of a record and the layout of a struct have every property that is a field.
    IPropertySymbol { IsStatic: false } property => (type.IsRecord || type.IsValueType) && property.DeclaringSyntaxReferences[0].GetSyntax() is PropertyDeclarationSyntax { AccessorList.Accessors: var accessors } && accessors.Any(accessor => accessor.Body is null && accessor.ExpressionBody is null),
    _ => false
  };

  /// <summary>Whether a member of a base or an interface is one something may call: an external one, or one that is needed.</summary>
  private bool IsNeeded(ISymbol member) => !IsDeclared(member.OriginalDefinition) || this._reached.Contains(member.OriginalDefinition);

  /// <summary>The instance constructors a type writes as such; a primary constructor is a part of the type.</summary>
  private static IEnumerable<IMethodSymbol> Constructors(INamedTypeSymbol type) => type.InstanceConstructors.Where(constructor => IsDeclared(constructor) && constructor.DeclaringSyntaxReferences[0].GetSyntax() is ConstructorDeclarationSyntax);

  /// <summary>
  /// Whether the initializer of a static field, and whatever it calls, changes no static state, so that
  /// nothing shows its absence.
  /// </summary>
  private bool IsQuiet(IFieldSymbol field) {
    var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default) { field };
    var pending = new Stack<ISymbol>(seen);
    while (pending.TryPop(out var symbol))
      foreach (var reference in symbol.DeclaringSyntaxReferences) {
        var node = reference.GetSyntax();
        if (node is BaseTypeDeclarationSyntax)
          continue;

        if (this.ChangesStatics(node))
          return false;

        this.Names(node, named => {
          var member = (named as IMethodSymbol)?.ReducedFrom ?? (named as IMethodSymbol)?.AssociatedSymbol ?? named;
          if (member is IMethodSymbol or IPropertySymbol && IsDeclared(member.OriginalDefinition) && !this._quiet.Contains(member.OriginalDefinition) && seen.Add(member.OriginalDefinition))
            pending.Push(member.OriginalDefinition);
        });
      }

    this._quiet.UnionWith(seen);
    return true;
  }

  /// <summary>Whether a piece of source writes to a static field, or calls a method on one that may.</summary>
  private bool ChangesStatics(SyntaxNode root) {
    var model = this.Model(root.SyntaxTree);
    return root.DescendantNodes().Any(node => node switch {
      AssignmentExpressionSyntax assignment => IsStatic(assignment.Left),
      PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PreIncrementExpression or (int)SyntaxKind.PreDecrementExpression } step => IsStatic(step.Operand),
      PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PostIncrementExpression or (int)SyntaxKind.PostDecrementExpression } step => IsStatic(step.Operand),
      ArgumentSyntax { RefKindKeyword.RawKind: not 0 } argument => IsStatic(argument.Expression),
      InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } => IsStatic(access.Expression),
      _ => false
    });

    bool IsStatic(ExpressionSyntax target) => target switch {
      TupleExpressionSyntax parts => parts.Arguments.Any(part => IsStatic(part.Expression)),
      _ when model.GetSymbolInfo(target).Symbol is IFieldSymbol { IsStatic: true, IsConst: false } or IPropertySymbol { IsStatic: true } => true,
      MemberAccessExpressionSyntax access => IsStatic(access.Expression),
      ElementAccessExpressionSyntax access => IsStatic(access.Expression),
      ParenthesizedExpressionSyntax inner => IsStatic(inner.Expression),
      PostfixUnaryExpressionSyntax inner => IsStatic(inner.Operand),
      _ => false
    };
  }

}
