using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Which strings (#4346) or arrays (#4427) of the sources may be <c>null</c>. A <c>null</c>, a <c>?.</c> and a field that
/// starts as <c>null</c> are where one comes from; assignments, arguments, returned values and initializers lead it on to
/// other places: a field, a property, a variable, a parameter or the result of a method. A place that is not known by its
/// name alone - a virtual or interface member, a function value, a <c>ref</c> variable - may hold one as soon as one
/// of them is given one. Where a <c>null</c> string would go to anything else, the module is refused; once a <c>null</c>
/// array goes there - an element, a collection, a tuple -, whatever is read from such a place may be one.
/// </summary>
internal sealed class Nullness {

  /// <summary>A value an expression gives, or a place holds, on its way to a place.</summary>
  /// <param name="Value">The expression, or <see langword="null"/> for what <paramref name="From"/> holds.</param>
  /// <param name="From">The place the value is read from, or <see langword="null"/>.</param>
  /// <param name="To">The place it is stored in, or <see langword="null"/> where no <c>null</c> may go.</param>
  /// <param name="Node">What a refusal names.</param>
  /// <param name="What">Where the value would go, for a refusal.</param>
  /// <param name="IsKept">Whether a place without a name keeps it, from which it may be read again.</param>
  private sealed record Way(IOperation? Value, ISymbol? From, ISymbol? To, SyntaxNode Node, string What, bool IsKept = true);

  private readonly HashSet<ISymbol> _places = new(SymbolEqualityComparer.Default);
  private readonly HashSet<ISymbol> _handedOn = new(SymbolEqualityComparer.Default);
  private readonly Dictionary<ISymbol, bool> _open = new(SymbolEqualityComparer.Default);
  private readonly List<Way> _ways = [];

  /// <summary>Whether a place that is not known by its name alone may hold <c>null</c>.</summary>
  private bool _anyOpen;

  /// <summary>Whether a place without a name, an element or an entry of a collection, may hold an array that is <c>null</c>.</summary>
  private bool _anyKept;

  /// <summary>Whether arrays are followed, not strings.</summary>
  private bool _ofArrays;

  /// <summary>Whether the sources write no <c>null</c> of the type string and no field starts as one.</summary>
  public bool IsEmpty { get; private init; }

  /// <summary>Follows the strings, or the arrays, of the sources.</summary>
  /// <param name="models">The semantic model of every tree.</param>
  /// <param name="started">The fields and properties that start as <c>null</c>.</param>
  /// <param name="ofArrays">Whether arrays are followed, not strings.</param>
  /// <returns>What may be <c>null</c>.</returns>
  public static Nullness Of(IReadOnlyCollection<SemanticModel> models, IReadOnlyCollection<ISymbol> started, bool ofArrays = false) {
    var nullness = new Nullness { _ofArrays = ofArrays };
    if (started.Count == 0 && !models.Any(nullness.NamesNull))
      return new() { IsEmpty = true };

    foreach (var model in models) {
      nullness.Read(model, model.SyntaxTree.GetRoot());
      nullness.ReadPositional(model);
    }

    // A property that starts as null may be read by the name the interface has for it.
    foreach (var place in started)
      nullness.Reach(place);

    nullness.Follow();
    return nullness;
  }

  /// <summary>The places a <c>null</c> would go to that take none, with the words of the refusal.</summary>
  public IEnumerable<(SyntaxNode Node, string What)> Refused => this._ways.Where(way => way.To is null && this.MayArrive(way)).Select(way => (way.Node, $"a string that may be null {way.What}"));

  /// <summary>Whether an expression of the followed type may give <c>null</c>.</summary>
  /// <param name="model">The semantic model of its tree.</param>
  /// <param name="expression">The expression.</param>
  /// <returns><see langword="false"/> only where it never does.</returns>
  public bool MayBeNull(SemanticModel model, ExpressionSyntax expression) {
    if (this.IsEmpty)
      return false;

    while (expression is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression })
      expression = expression is ParenthesizedExpressionSyntax inner ? inner.Expression : ((PostfixUnaryExpressionSyntax)expression).Operand;

    return model.GetOperation(expression) is { } operation && this.MayBeNull(operation);
  }

  /// <summary>Whether a tree writes <c>null</c> or <c>default</c> as a string or an array, or a <c>?.</c> that gives one.</summary>
  private bool NamesNull(SemanticModel model) => model.SyntaxTree.GetRoot().DescendantNodes().Any(node => node switch {
    LiteralExpressionSyntax literal when literal.Kind() is SyntaxKind.NullLiteralExpression or SyntaxKind.DefaultLiteralExpression => this.IsFollowed(model.GetTypeInfo(literal).ConvertedType),
    DefaultExpressionSyntax or ConditionalAccessExpressionSyntax => this.IsFollowed(model.GetTypeInfo(node).Type),
    _ => false
  });

  /// <summary>Whether a type is the one that is followed.</summary>
  private bool IsFollowed(ITypeSymbol? type) => this._ofArrays ? type is IArrayTypeSymbol : type?.SpecialType == SpecialType.System_String;

  /// <summary>Notes the ways of the strings in a body, an initializer or the bodies and initializers below a node.</summary>
  private void Read(SemanticModel model, SyntaxNode node) {
    foreach (var child in node.ChildNodes())
      if (child is not (BaseMethodDeclarationSyntax or AccessorDeclarationSyntax or ArrowExpressionClauseSyntax or EqualsValueClauseSyntax or PrimaryConstructorBaseTypeSyntax) || model.GetOperation(child) is not { } root)
        this.Read(model, child);
      else {
        foreach (var operation in root.DescendantsAndSelf())
          this.Note(model, operation);

        // The defaults of the parameters are no part of the body.
        if (child is BaseMethodDeclarationSyntax method)
          this.Read(model, method.ParameterList);
      }
  }

  /// <summary>Notes the ways from the positional parameters of the records to their properties, which no operation of the source states.</summary>
  private void ReadPositional(SemanticModel model) {
    foreach (var stated in model.SyntaxTree.GetRoot().DescendantNodes().OfType<RecordDeclarationSyntax>().SelectMany(record => record.ParameterList?.Parameters ?? [])) {
      var parameter = model.GetDeclaredSymbol(stated)!;
      if (this.IsFollowed(parameter.Type) && parameter.ContainingType.GetMembers(parameter.Name).FirstOrDefault(member => member.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() == stated)) is { } property)
        this._ways.Add(new(null, parameter.OriginalDefinition, property.OriginalDefinition, stated, ""));
    }
  }

  private void Note(SemanticModel model, IOperation operation) {
    switch (operation) {
      case IMethodReferenceOperation reference:
        this._handedOn.Add(reference.Method.OriginalDefinition);
        break;
      // What a method leaves in a variable it is handed by reference.
      case IArgumentOperation { Parameter: { RefKind: RefKind.Ref or RefKind.Out } parameter, Value: var place } when this.IsFollowed(place.Type) && IsOfSource(parameter):
        this._ways.Add(new(null, parameter.OriginalDefinition, this.PlaceOf(place), operation.Syntax, "in a variable passed by reference"));
        break;
    }

    if (this.IsFollowed(operation.Type) && !IsWritten(operation) && this.WayOf(model, operation) is { } way)
      this._ways.Add(way);
  }

  /// <summary>Whether an operation names a place that is only written.</summary>
  private static bool IsWritten(IOperation operation) => operation.Parent switch {
    ISimpleAssignmentOperation assignment => assignment.Target == operation,
    IArgumentOperation { Parameter.RefKind: RefKind.Out } or IDeclarationExpressionOperation => true,
    ITupleOperation tuple => IsAssigned(tuple),
    _ => false
  };

  /// <summary>Whether a tuple is the left side of a deconstruction, or stands in it.</summary>
  private static bool IsAssigned(IOperation tuple) => tuple.Parent is ITupleOperation around ? IsAssigned(around) : tuple.Parent is IDeconstructionAssignmentOperation assignment && assignment.Target == tuple;

  /// <summary>The way of the value of an operation, or <see langword="null"/> where it ends: it is tested, joined, read from, or given on by the operation around it.</summary>
  private Way? WayOf(SemanticModel model, IOperation value) {
    var place = value.Parent;
    switch (place) {
      case ISimpleAssignmentOperation assignment:
        return To(this.PlaceOf(assignment.Target), "in a place that is no field, property or variable");
      case ICoalesceAssignmentOperation assignment:
        return assignment.Target == value ? null : To(this.PlaceOf(assignment.Target), "in a place that is no field, property or variable");
      case IVariableInitializerOperation:
        return To(((IVariableDeclaratorOperation)place.Parent!).Symbol, "");
      case IFieldInitializerOperation initializer:
        return To(initializer.InitializedFields[0], "");
      case IPropertyInitializerOperation initializer:
        return To(initializer.InitializedProperties[0], "");
      case IParameterInitializerOperation initializer:
        return To(initializer.Parameter, "");
      case IReturnOperation { Kind: OperationKind.Return }:
        return To(ReturnedFrom(model, value), "as the result of a function that is async or an iterator");
      case IArgumentOperation { Parameter: { } parameter }:
        return this.Argument(parameter, value);
      case IArrayInitializerOperation or ICollectionExpressionOperation when ListedFor(place) is { } listed:
        return this.Argument(listed, value);
      // An argument of the type object, as of ThrowIfNull and of a concatenation with a number.
      case IConversionOperation { Parent: IArgumentOperation or IArrayInitializerOperation or ICollectionExpressionOperation } boxed when boxed.Type!.SpecialType == SpecialType.System_Object:
        return this.WayOf(model, place);
      case IInvocationOperation { TargetMethod.Name: "Equals" }:
        return To(null, "whose Equals is called");
      // A view of an array that is null holds none.
      case IConversionOperation { Type: { ContainingNamespace.Name: "System", Name: "Span" or "ReadOnlySpan" or "Memory" or "ReadOnlyMemory" } } when this._ofArrays:
        return null;
      case IConversionOperation conversion:
        return this.IsFollowed(conversion.Type) && conversion.OperatorMethod is null ? null : To(null, $"as {conversion.Type!.ToDisplayString()}");
      case IBinaryOperation { OperatorMethod: { } method } when IsOfSource(method):
        return To(null, $"as an operand of the operator {method.Name}");
      // The value of the operation around it, which is noted itself.
      case IConditionalOperation or ISwitchExpressionArmOperation or ICoalesceOperation or IConditionalAccessOperation:
      // Joined, tested or read from.
      case IBinaryOperation or ICompoundAssignmentOperation or IInterpolationOperation or IIsPatternOperation or ISwitchOperation or ISwitchExpressionOperation or IPropertySubpatternOperation
          or IMemberReferenceOperation or IInvocationOperation or IArrayElementReferenceOperation or IImplicitIndexerReferenceOperation or IForEachLoopOperation or IExpressionStatementOperation or IObjectOrCollectionInitializerOperation or IConstantPatternOperation or INameOfOperation or null:
        return null;
      default:
        return To(null, $"in {place.Syntax.Kind()}");
    }

    Way To(ISymbol? to, string what) => new(value, null, to?.OriginalDefinition, value.Syntax, what);
  }

  /// <summary>The parameter whose arguments the compiler lists in an array or a collection of its own, or <see langword="null"/> for one the source writes.</summary>
  private static IParameterSymbol? ListedFor(IOperation list) => (list is IArrayInitializerOperation ? list.Parent : list) is { IsImplicit: true, Parent: IArgumentOperation argument } ? argument.Parameter : null;

  /// <summary>The way of an argument: to the parameter of a method of the sources; a method of .NET takes no <c>null</c> but those the lowering knows.</summary>
  private Way? Argument(IParameterSymbol parameter, IOperation value) {
    var method = (parameter.ContainingSymbol as IMethodSymbol)?.OriginalDefinition;
    var stated = parameter.OriginalDefinition;
    if (IsOfSource(stated) && this.IsFollowed(stated.Type) && !stated.IsParams)
      return new(value, null, stated, value.Syntax, "");

    var what = $"as the argument {parameter.Name} of {method?.ContainingType.ToDisplayString()}.{method?.Name}";
    // Of the parameters of .NET one of a type parameter, as of List<T>.Add, keeps an array.
    return method is not null && !IsOfSource(stated) && TakesNull(method, value) ? null
      : new(value, null, null, value.Syntax, what, IsOfSource(stated) || stated.Type is ITypeParameterSymbol);
  }

  /// <summary>The methods of .NET that take a string that is <c>null</c> and are lowered so: the tests, those that join, and an argument exception that names a parameter and has no message.</summary>
  private static bool TakesNull(IMethodSymbol method, IOperation value) => method.ContainingType.ToDisplayString() switch {
    "string" => method.IsStatic && method.Name is "IsNullOrEmpty" or "IsNullOrWhiteSpace" or "Concat" or "Join" or "Equals",
    "System.Console" => true,
    "System.ArgumentException" or "System.ArgumentNullException" or "System.ArgumentOutOfRangeException" => method.MethodKind == MethodKind.Ordinary || value.ConstantValue is { HasValue: true, Value: null } && method.Parameters.Any(parameter => parameter.Name == "paramName"),
    _ => false
  };

  /// <summary>The method or property a value is returned from, or <see langword="null"/> for a function whose result is more than the value.</summary>
  private static ISymbol? ReturnedFrom(SemanticModel model, IOperation value) => model.GetEnclosingSymbol(value.Syntax.SpanStart) switch {
    IMethodSymbol { IsAsync: false } method => method.AssociatedSymbol ?? method,
    _ => null
  };

  /// <summary>The place an expression names, or <see langword="null"/> for one that takes no <c>null</c>.</summary>
  private ISymbol? PlaceOf(IOperation target) => target switch {
    ILocalReferenceOperation local => local.Local,
    IDeclarationExpressionOperation { Expression: ILocalReferenceOperation local } => local.Local,
    IParameterReferenceOperation parameter => parameter.Parameter,
    IFieldReferenceOperation { Field: var field } when this.IsFollowed(field.OriginalDefinition.Type) && IsOfSource(field) => field,
    IPropertyReferenceOperation { Property: var property } when this.IsFollowed(property.OriginalDefinition.Type) && IsOfSource(property) => property,
    _ => null
  };

  private static bool IsOfSource(ISymbol symbol) => !symbol.OriginalDefinition.DeclaringSyntaxReferences.IsEmpty;

  /// <summary>Leads every <c>null</c> on until no new place is reached.</summary>
  private void Follow() {
    for (var isNew = true; isNew;) {
      isNew = false;
      foreach (var way in this._ways)
        if (way.To is { } to) {
          if (this.MayArrive(way))
            isNew |= this.Reach(to);
        } else if (this._ofArrays && !this._anyKept && way.IsKept && this.MayArrive(way))
          isNew = this._anyKept = true;
    }
  }

  private bool MayArrive(Way way) => way.Value is { } value ? this.MayBeNull(value) : this.MayHold(way.From!);

  private bool Reach(ISymbol place) {
    var isNew = this._places.Add(place);
    // What a property is given is the parameter of its setter as well.
    if (place is IPropertySymbol { SetMethod.Parameters: [.., var given] })
      isNew |= this._places.Add(given.OriginalDefinition);

    // The key of an indexer is a parameter of each of its accessors, which read it.
    if (place is IParameterSymbol { ContainingSymbol: IPropertySymbol indexer, Ordinal: var ordinal })
      foreach (var accessor in new[] { indexer.GetMethod, indexer.SetMethod })
        if (accessor is not null)
          isNew |= this._places.Add(accessor.Parameters[ordinal]);

    if (!this._anyOpen && this.IsOpen(place))
      isNew = this._anyOpen = true;

    return isNew;
  }

  private bool MayHold(ISymbol place) => this._places.Contains(place) || (this._anyOpen || this._anyKept) && this.IsOpen(place);

  /// <summary>Whether a place may be written or read under another name than its own.</summary>
  private bool IsOpen(ISymbol place) {
    if (this._open.TryGetValue(place, out var known))
      return known;

    return this._open[place] = place switch {
      ILocalSymbol local => local.IsRef || local.DeclaringSyntaxReferences is not [var reference] || reference.GetSyntax() is not (VariableDeclaratorSyntax or SingleVariableDesignationSyntax { Parent: DeclarationPatternSyntax or RecursivePatternSyntax }), // that of a pattern holds what was tested
      IParameterSymbol parameter => this.IsOpen((parameter.ContainingSymbol as IMethodSymbol)?.AssociatedSymbol ?? parameter.ContainingSymbol),
      IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.DelegateInvoke } => true,
      IMethodSymbol method => this._handedOn.Contains(method) || IsReplaceable(method),
      IPropertySymbol property => IsReplaceable(property),
      _ => false
    };
  }

  /// <summary>Whether a call of a member may reach another, or a call of another may reach it: it is virtual, an override, or of an interface.</summary>
  private static bool IsReplaceable(ISymbol member)
    => member.IsVirtual || member.IsAbstract || member.IsOverride || member.ContainingType.TypeKind == TypeKind.Interface
      || member.ContainingType.AllInterfaces.SelectMany(type => type.GetMembers()).Any(declared => SymbolEqualityComparer.Default.Equals(member.ContainingType.FindImplementationForInterfaceMember(declared)?.OriginalDefinition, member));

  /// <summary>Whether the value of an operation may be <c>null</c>.</summary>
  private bool MayBeNull(IOperation value) => value switch {
    { ConstantValue: { HasValue: true, Value: var constant } } => constant is null,
    IConversionOperation { OperatorMethod: { } method } => this.Gives(method),
    IConversionOperation conversion => this.MayBeNull(conversion.Operand),
    IConditionalOperation { WhenFalse: { } other } choice => this.MayBeNull(choice.WhenTrue) || this.MayBeNull(other),
    ISwitchExpressionOperation choice => choice.Arms.Any(arm => this.MayBeNull(arm.Value)),
    ICoalesceOperation coalesce => this.MayBeNull(coalesce.WhenNull),
    IConditionalAccessOperation or IDefaultValueOperation => true,
    ISimpleAssignmentOperation assignment => this.MayBeNull(assignment.Value),
    ICoalesceAssignmentOperation assignment => this.MayBeNull(assignment.Value),
    ILocalReferenceOperation local => this.MayHold(local.Local),
    IParameterReferenceOperation parameter => this.MayHold(parameter.Parameter.OriginalDefinition),
    IFieldReferenceOperation field => this.Gives(field.Field),
    IPropertyReferenceOperation property => this.Gives(property.Property),
    IInvocationOperation call => this.Gives(call.TargetMethod),
    IBinaryOperation { OperatorMethod: { } method } => this.Gives(method),
    IUnaryOperation { OperatorMethod: { } method } => this.Gives(method),
    IArrayCreationOperation or ICollectionExpressionOperation => false,
    _ => this._anyKept
  };

  /// <summary>
  /// Whether a member may give <c>null</c>: one of the sources of the followed type. No string of .NET that is imported is
  /// one, nor is one of a type parameter given one; an array of .NET or of a type parameter may be one that was kept.
  /// </summary>
  private bool Gives(ISymbol member) => member switch {
    IMethodSymbol { MethodKind: MethodKind.DelegateInvoke } => this._anyOpen || this._anyKept,
    _ when !IsOfSource(member) => this._anyKept,
    _ => this.MayHold(member.OriginalDefinition) || this._anyKept && !this.IsFollowed(TypeOf(member.OriginalDefinition))
  };

  private static ITypeSymbol? TypeOf(ISymbol member) => member switch {
    IMethodSymbol method => method.ReturnType,
    IPropertySymbol property => property.Type,
    _ => ((IFieldSymbol)member).Type
  };

}
