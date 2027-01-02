using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Cursors: the <c>ref struct</c>s of a file, such as a reader of bits over a span (#3552). One never leaves the
/// stack, and here never the variable it is made in, so the variable is a variable per field, <c>bits_position</c>.
/// A method is a function of the module that takes the fields it and what it calls use, those they write by
/// reference, after its own parameters: C# hands the cursor over by reference, so what the arguments do to it is
/// seen by the method. A function that takes a cursor by reference takes the fields it uses the same way (#3914).
/// No object is made, and the view it reads is never stored. Any other struct that is only used the same way is one
/// too where it writes itself (<see cref="FindStackedStructs"/>).
/// </summary>
internal sealed partial class Lowering {

  /// <summary>A field of a cursor: a field, an automatic property, or a parameter of the primary constructor a member uses.</summary>
  /// <param name="Symbol">The field, the property or the parameter.</param>
  /// <param name="Type">Its type.</param>
  /// <param name="Initializer">The value its declaration gives it, if any.</param>
  private sealed record CursorField(ISymbol Symbol, IrType Type, ExpressionSyntax? Initializer) {

    /// <summary>The name of its variables, without the underscore a private field begins with.</summary>
    public string Name { get; } = Symbol.Name.TrimStart('_') is [var first, ..] trimmed && !char.IsDigit(first) ? trimmed : Symbol.Name;

  }

  /// <summary>A <c>ref struct</c> of the file, or a struct used as one, with the fields in the order they are given their values.</summary>
  private sealed record Cursor(INamedTypeSymbol Type, string Path, BoundModel Model, IReadOnlyList<CursorField> Fields) {

    /// <summary>What a message calls it.</summary>
    public string Described => $"the {(this.Type.IsRefLikeType ? "ref " : "")}struct {this.Type.Name}";

    /// <summary>What the members looked at so far use and write.</summary>
    public Dictionary<(SyntaxNode Code, int Parameter), (HashSet<ISymbol> Used, HashSet<ISymbol> Written)> Uses { get; } = [];

    /// <summary>The fields only the constructors name, which nothing reads (#4448): a constant or nothing at all in one makes no variable.</summary>
    public IReadOnlySet<ISymbol> Unread { get; init; } = new HashSet<ISymbol>(SymbolEqualityComparer.Default);

  }

  private readonly Dictionary<INamedTypeSymbol, Cursor> _cursors = new(SymbolEqualityComparer.Default);

  /// <summary>The variables of the fields of every cursor that is in a variable of the function being lowered.</summary>
  private readonly Dictionary<ISymbol, Dictionary<ISymbol, IrLocal>> _cursorVariables = new(SymbolEqualityComparer.Default);

  /// <summary>The parameters that are the fields of the cursor whose member is being lowered, whose names the fields it is handed leave alone.</summary>
  private IReadOnlyList<IrLocal> _ownFields = [];

  /// <summary>Whether a struct is one that never leaves the stack.</summary>
  private static bool IsRefStruct(TypeDeclarationSyntax type) => type.Modifiers.Any(SyntaxKind.RefKeyword);

  private bool IsCursorField(ISymbol member) => member.ContainingType is { } owner && this._cursors.GetValueOrDefault(owner)?.Fields.Any(field => SymbolEqualityComparer.Default.Equals(field.Symbol, member)) == true;

  /// <summary>Whether an expression names a field of a cursor. No reference but its own reaches one, as a member never gets one of its fields by reference.</summary>
  private bool IsFieldOfCursor(ExpressionSyntax expression) => model.GetSymbolInfo(expression).Symbol is { } symbol && this.IsCursorField(symbol);

  /// <summary>Declares the cursors of every file, once the types their fields may have are declared.</summary>
  private void DeclareCursors(IEnumerable<(string Path, BoundModel Model, TypeDeclarationSyntax Type)> structs, IReadOnlyList<(string Path, BoundModel Model, CompilationUnitSyntax Root)> parts) {
    foreach (var (file, semantics, type) in structs.Where(this.IsCursor)) {
      (path, model) = (file, semantics);
      var symbol = semantics.GetDeclaredSymbol(type)!;
      try {
        var fields = this.CursorFields(type, symbol);
        this._cursors[symbol] = new(symbol, file, semantics, fields) { Unread = UnreadFields(fields, parts) };
        this._structParts.Add((file, semantics, type));
      } catch (UnsupportedException unsupported) {
        this.Report(unsupported);
        // One that is refused is a struct without fields, so that its uses do not report it again.
        this._structs[symbol] = new(symbol.Name);
        this._structs[symbol].Define([]);
      }
    }
  }

  /// <summary>The fields nothing names but an assignment in a constructor of their cursor.</summary>
  private static HashSet<ISymbol> UnreadFields(IReadOnlyList<CursorField> fields, IReadOnlyList<(string Path, BoundModel Model, CompilationUnitSyntax Root)> parts) {
    var unread = fields.Select(field => field.Symbol).Where(symbol => symbol is not IParameterSymbol).ToHashSet(SymbolEqualityComparer.Default);
    var names = unread.Select(symbol => symbol.Name).ToHashSet();
    foreach (var part in parts)
      foreach (var name in part.Root.DescendantNodes().OfType<IdentifierNameSyntax>().Where(name => names.Contains(name.Identifier.ValueText)))
        if (!IsGivenByConstructor(name) && part.Model.GetSymbolInfo(name).Symbol is { } symbol)
          unread.Remove(symbol);

    return unread;

    // F = v or this.F = v as a statement of a constructor.
    static bool IsGivenByConstructor(IdentifierNameSyntax name) {
      var target = name.Parent is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } access && access.Name == name ? access : (ExpressionSyntax)name;
      return target.Parent is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression, Parent: ExpressionStatementSyntax { Parent.Parent: ConstructorDeclarationSyntax } or ArrowExpressionClauseSyntax { Parent: ConstructorDeclarationSyntax } } assignment
        && assignment.Left == target;
    }
  }

  private List<CursorField> CursorFields(TypeDeclarationSyntax type, INamedTypeSymbol symbol) {
    if (type.Modifiers.FirstOrDefault(modifier => modifier.Kind() is not (SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ReadOnlyKeyword or SyntaxKind.RefKeyword)) is { RawKind: not 0 } other)
      throw new UnsupportedException(type, $"a {other.Text} struct");

    if (type.AttributeLists.SelectMany(list => list.Attributes).FirstOrDefault() is { } attribute)
      throw new UnsupportedException(attribute, $"the attribute {attribute.Name}");

    if (type.TypeParameterList is { } generic)
      throw new UnsupportedException(generic, "a generic ref struct");

    if (type.BaseList is { } interfaces)
      throw new UnsupportedException(interfaces, "a ref struct that implements an interface");

    var fields = new List<CursorField>();
    if (type.ParameterList is { } list) {
      RefusePassing(list);
      fields.AddRange(this.KeptParameters(type, symbol));
    }

    foreach (var member in type.Members)
      switch (member) {
        case FieldDeclarationSyntax or PropertyDeclarationSyntax when IsShared(member):
          break;
        case FieldDeclarationSyntax field:
          foreach (var modifier in field.Modifiers)
            if (modifier.Kind() is not (SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ReadOnlyKeyword))
              throw new UnsupportedException(field, $"a {modifier.Text} field of a struct");

          foreach (var variable in field.Declaration.Variables) {
            var declared = (IFieldSymbol)model.GetDeclaredSymbol(variable)!;
            if (declared.RefKind != RefKind.None)
              throw new UnsupportedException(field, "a ref field");

            fields.Add(new(declared, this.Map(declared.Type, field.Declaration.Type), variable.Initializer?.Value));
            this.StartsAbsent(declared, fields[^1].Type, variable.Initializer);
          }

          break;
        case PropertyDeclarationSyntax property when IsAutomatic(property):
          RefuseExtras(property);
          var automatic = model.GetDeclaredSymbol(property)!;
          fields.Add(new(automatic, this.Map(automatic.Type, property.Type), property.Initializer?.Value));
          this.StartsAbsent(automatic, fields[^1].Type, property.Initializer);
          break;
        case ConstructorDeclarationSyntax constructor:
          if (constructor.Modifiers.Any(SyntaxKind.StaticKeyword))
            throw new UnsupportedException(constructor, "a static constructor");
          if (constructor.Initializer is { } chained)
            throw new UnsupportedException(chained, "a constructor of a ref struct that calls another");

          RefusePassing(constructor.ParameterList);
          break;
        case IndexerDeclarationSyntax:
          throw new UnsupportedException(member, "an indexer of a ref struct");
        default:
          RefuseStructMember(member);
          break;
      }

    return fields;

    static void RefusePassing(ParameterListSyntax parameters) {
      if (parameters.Parameters.FirstOrDefault(parameter => PassingOf(parameter).Count > 0) is { } passed)
        throw new UnsupportedException(passed, "a constructor parameter with a modifier");
    }
  }

  /// <summary>The parameters of the primary constructor a member uses, each of which is a field.</summary>
  private IEnumerable<CursorField> KeptParameters(TypeDeclarationSyntax type, INamedTypeSymbol symbol) {
    var primary = symbol.InstanceConstructors.First(constructor => constructor.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() == type));
    var uses = this.ParameterUses(symbol, primary);
    foreach (var parameter in primary.Parameters) {
      if (uses[parameter].FirstOrDefault(use => IsInitializing(use) && this.IsWriteOfParameter(use)) is { } write)
        throw new UnsupportedException(write, "a parameter of a primary constructor written in an initializer");

      if (uses[parameter].Any(use => !IsInitializing(use)))
        yield return new(parameter, this.Map(parameter.Type, type.ParameterList!.Parameters[parameter.Ordinal]), null);
    }
  }

  /// <summary>
  /// The fields of a cursor that code needs, itself or in what it calls on the same cursor or hands it to, and
  /// those it writes or hands out by reference.
  /// </summary>
  /// <param name="cursor">The cursor.</param>
  /// <param name="code">A member of the cursor, or a method that takes it.</param>
  /// <param name="handed">The parameter of the method the cursor is, or <see langword="null"/> where it is <c>this</c>.</param>
  private static (HashSet<ISymbol> Used, HashSet<ISymbol> Written) UsesOf(Cursor cursor, SyntaxNode code, IParameterSymbol? handed = null) {
    var key = (code, handed?.Ordinal ?? -1);
    if (cursor.Uses.TryGetValue(key, out var known))
      return known;

    var fields = cursor.Fields.Select(field => field.Symbol).ToHashSet(SymbolEqualityComparer.Default);
    var used = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
    var written = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
    var seen = new HashSet<(SyntaxNode, int)> { key };
    var open = new Stack<(SyntaxNode Code, IParameterSymbol? Handed)>([(code, handed)]);
    while (open.TryPop(out var next))
      foreach (var node in next.Code.DescendantNodesAndSelf().OfType<ExpressionSyntax>()) {
        if (Member(node, next.Handed) is { } member) {
          if (fields.Contains(member))
            used.Add(member);
          else
            Open(member, null);
        }

        if (WrittenBy(node) is { } target)
          written.UnionWith(Targets(target, next.Handed).Where(fields.Contains));

        if (node.Parent is ArgumentSyntax argument && IsCursor(node, next.Handed) && ParameterOf(cursor.Model, argument) is { ContainingSymbol: { } taker } parameter)
          Open(taker, parameter);
      }

    return cursor.Uses[key] = (used, written);

    void Open(ISymbol member, IParameterSymbol? parameter) {
      if (member.DeclaringSyntaxReferences[0].GetSyntax() is var body && seen.Add((body, parameter?.Ordinal ?? -1)))
        open.Push((body, parameter));
    }

    // Whether an expression is the cursor, and not another one of the same type.
    bool IsCursor(ExpressionSyntax node, IParameterSymbol? named) => Bare(node) switch {
      ThisExpressionSyntax => named is null,
      IdentifierNameSyntax name => named is not null && SymbolEqualityComparer.Default.Equals(cursor.Model.GetSymbolInfo(name).Symbol, named),
      _ => false
    };

    // An instance member of the cursor: a name alone means one of this.
    ISymbol? Member(ExpressionSyntax node, IParameterSymbol? named)
      => node is IdentifierNameSyntax && (node.Parent is MemberAccessExpressionSyntax access && access.Name == node ? IsCursor(access.Expression, named) : named is null)
        && cursor.Model.GetSymbolInfo(node).Symbol is { IsStatic: false } symbol && (fields.Contains(symbol) || SymbolEqualityComparer.Default.Equals(symbol.ContainingType, cursor.Type) && symbol is IMethodSymbol { MethodKind: MethodKind.Ordinary } or IPropertySymbol)
          ? symbol
          : null;

    // A field, or the field a part of a struct is in.
    IEnumerable<ISymbol> Targets(ExpressionSyntax place, IParameterSymbol? named) => Bare(place) switch {
      TupleExpressionSyntax targets => targets.Arguments.SelectMany(target => Targets(target.Expression, named)),
      IdentifierNameSyntax name => Member(name, named) is { } member ? [member] : [],
      MemberAccessExpressionSyntax access when IsCursor(access.Expression, named) => Targets(access.Name, named),
      MemberAccessExpressionSyntax access when cursor.Model.GetTypeInfo(access.Expression).Type is { IsValueType: true } => Targets(access.Expression, named),
      _ => []
    };
  }

  /// <summary>The parameter of a method of the source an argument of a call is for, as it is declared, or <see langword="null"/>.</summary>
  private static IParameterSymbol? ParameterOf(BoundModel semantics, ArgumentSyntax argument) {
    if (argument.Parent is not ArgumentListSyntax { Parent: InvocationExpressionSyntax invocation } list || semantics.GetSymbolInfo(invocation).Symbol is not IMethodSymbol { OriginalDefinition: { DeclaringSyntaxReferences.IsEmpty: false } method })
      return null;

    return argument.NameColon is { Name.Identifier.ValueText: var name } ? method.Parameters.First(parameter => parameter.Name == name) : method.Parameters[list.Arguments.IndexOf(argument)];
  }

  /// <summary>A method or a computed property of a cursor as a function, which takes the fields it needs after its own parameters.</summary>
  private IrFunction CursorFunction(Cursor cursor, string name, IMethodSymbol method, MemberDeclarationSyntax node, IEnumerable<ParameterSyntax> parameters, BlockSyntax? block, ExpressionSyntax? expression) {
    var (used, written) = UsesOf(cursor, node);
    if (method.IsReadOnly && written.Count > 0)
      throw new UnsupportedException(node, $"{Describe(node)}, which is readonly and calls one that writes the struct");

    // What the member names otherwise keeps its name.
    var taken = node.DescendantTokens()
      .Where(token => token.IsKind(SyntaxKind.IdentifierToken) && !(token.Parent is IdentifierNameSyntax named && model.GetSymbolInfo(named).Symbol is { } symbol && used.Contains(symbol)))
      .Select(token => token.ValueText)
      .ToHashSet();
    var fields = cursor.Fields.Where(field => used.Contains(field.Symbol)).Select(field => TakenField(field, field.Name, written.Contains(field.Symbol), taken, node, Describe(node))).ToList();
    this._ownFields = fields;
    var function = this.Function(name, false, method, node, parameters, null, () => {
      foreach (var (field, variable) in cursor.Fields.Where(field => used.Contains(field.Symbol)).Zip(fields))
        this._variables[field.Symbol] = variable;

      return [];
    }, block, expression);
    this._ownFields = [];
    this.RefuseHiding(node, fields);
    return function with { Parameters = [.. function.Parameters, .. fields], Defaults = [] };
  }

  /// <summary>The parameter a field of a cursor is, by reference where the function writes it.</summary>
  private static IrLocal TakenField(CursorField field, string name, bool isWritten, HashSet<string> taken, SyntaxNode node, string taker)
    => isWritten && (field.Type.IsStruct || field.Type.IsView || field.Type.IsMemory)
      ? throw new UnsupportedException(node, $"{taker}, which writes the field {field.Symbol.Name} of the type {field.Type}")
      : new(Free(name, taken), field.Type) { Mode = isWritten ? IrLocalMode.Ref : IrLocalMode.Value };

  /// <summary>The cursor a parameter takes by reference, or <see langword="null"/>: one passed by value is a copy.</summary>
  private Cursor? HandedCursor(IParameterSymbol parameter)
    => parameter.RefKind is RefKind.Ref or RefKind.In or RefKind.RefReadOnlyParameter && parameter.Type is INamedTypeSymbol type ? this._cursors.GetValueOrDefault(type) : null;

  private static string HandedName(IParameterSymbol parameter, CursorField field) => $"{parameter.Name}_{field.Name}";

  /// <summary>The parameters of a function for the fields it uses of a cursor it takes by reference, <c>bits_position</c>.</summary>
  private IEnumerable<IrLocal> HandedFields(Cursor cursor, IParameterSymbol parameter, SyntaxNode node, IEnumerable<IrLocal> others) {
    var (used, written) = UsesOf(cursor, node, parameter.OriginalDefinition);
    // C# calls a member that may write on a copy.
    if (parameter.RefKind != RefKind.Ref && written.Count > 0)
      throw new UnsupportedException(node, $"a member that writes {cursor.Described}, called on a parameter that is only read");

    var taken = node.DescendantTokens().Where(token => token.IsKind(SyntaxKind.IdentifierToken)).Select(token => token.ValueText).ToHashSet();
    taken.UnionWith(others.Concat(this._ownFields).Select(other => other.Name));
    var variables = new Dictionary<ISymbol, IrLocal>(SymbolEqualityComparer.Default);
    foreach (var field in cursor.Fields.Where(field => used.Contains(field.Symbol)))
      variables[field.Symbol] = TakenField(field, HandedName(parameter, field), written.Contains(field.Symbol), taken, node, $"the function {parameter.ContainingSymbol.Name}");

    this._cursorVariables[parameter] = variables;
    return variables.Values;
  }

  /// <summary>The fields a function needs of a cursor it is handed, as the arguments that follow the others.</summary>
  private List<IrExpr> HandedArguments(Cursor cursor, IParameterSymbol parameter, ExpressionSyntax named) {
    if (parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.Constructor })
      throw new UnsupportedException(named, $"{cursor.Described} passed to a constructor");

    var variables = this.CursorVariables(named) ?? throw InNoVariable(cursor, named);
    return FieldArguments(cursor, variables, UsesOf(cursor, parameter.ContainingSymbol.OriginalDefinition.DeclaringSyntaxReferences[0].GetSyntax(), parameter.OriginalDefinition));
  }

  /// <summary>Refuses a call that hands a function one cursor twice, or a cursor and a field of it: it would write one field under two names.</summary>
  private void RefuseSecondNames(IReadOnlyList<(IParameterSymbol Parameter, Cursor Cursor, ExpressionSyntax Named)> handed, IReadOnlyList<ArgumentSyntax> arguments) {
    var seen = new HashSet<Dictionary<ISymbol, IrLocal>>();
    foreach (var (_, cursor, named) in handed)
      if (this.CursorVariables(named) is { } variables && (!seen.Add(variables) || this.PassedField(variables, arguments) is not null))
        throw new UnsupportedException(named, $"{cursor.Described} passed by reference twice in one call");
  }

  /// <summary>The argument that passes one of the variables of a cursor by reference, or <see langword="null"/>.</summary>
  private ArgumentSyntax? PassedField(Dictionary<ISymbol, IrLocal> variables, IReadOnlyList<ArgumentSyntax> arguments)
    => arguments.FirstOrDefault(argument => argument.RefKindKeyword.Kind() is SyntaxKind.RefKeyword or SyntaxKind.OutKeyword && this.VariableOf(argument.Expression) is { } passed && variables.Any(field => this.IsCursorField(field.Key) && field.Value == passed));

  /// <summary>A name, or the name with the first number from 2 on that is not taken; it is taken then.</summary>
  private static string Free(string name, HashSet<string> taken) {
    var free = name;
    for (var number = 2; !taken.Add(free); ++number)
      free = $"{name}{number}";

    return free;
  }

  /// <summary>
  /// The variable of a field of a cursor, <c>this.position</c> in a member and <c>bits.Position</c> where the
  /// cursor is in a variable, or of a field of the struct being made, or <see langword="null"/> for any other member access.
  /// </summary>
  private IrLocal? CursorVariable(MemberAccessExpressionSyntax access)
    => (this._cursors.Count > 0 || this._making is not null) && model.GetSymbolInfo(access).Symbol is { } field ? this.CursorVariables(access.Expression)?.GetValueOrDefault(field) : null;

  /// <summary>The variables of the fields of the cursor an expression names; those of <c>this</c> stand among the variables of the function.</summary>
  private Dictionary<ISymbol, IrLocal>? CursorVariables(ExpressionSyntax cursor) => Bare(cursor) switch {
    ThisExpressionSyntax => this._variables,
    IdentifierNameSyntax name when model.GetSymbolInfo(name).Symbol is { } variable => this._cursorVariables.GetValueOrDefault(variable),
    _ => null
  };

  /// <summary>What a variable holds, read through the reference where it is one.</summary>
  private static IrExpr Held(IrLocal variable) => variable.IsReference ? new IrRefLoad(variable) : new IrLocalRef(variable);

  /// <summary>A field of a cursor, or a call of a member of one; <see langword="null"/> for any other expression.</summary>
  private IrExpr? CursorMember(ExpressionSyntax expression, IrType type) {
    if (expression is MemberAccessExpressionSyntax access && this.CursorVariable(access) is { } variable)
      return Held(variable);

    if (this._cursors.Count == 0 || expression is not (IdentifierNameSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax))
      return null;

    if (model.GetSymbolInfo(expression).Symbol is not { ContainingType: { } owner } member || !this._cursors.TryGetValue(owner, out var cursor))
      return null;

    return member switch {
      IPropertySymbol property when this.IsGetter(property) => new IrCall(this.BaseName(property), type, property.IsStatic ? [] : this.CursorArguments(cursor, property, expression, [])),
      IMethodSymbol { IsStatic: false } method when expression is InvocationExpressionSyntax { Expression: var called, ArgumentList.Arguments: var arguments }
        => new IrCall(this.NameOf(method), type, [.. this.Arguments(method, arguments, expression), .. this.CursorArguments(cursor, method, called, arguments)]),
      _ when expression is MemberAccessExpressionSyntax && this.IsCursorField(member) => throw InNoVariable(cursor, expression),
      _ => null
    };
  }

  private static UnsupportedException InNoVariable(Cursor cursor, SyntaxNode node) => new(node, $"a member of {cursor.Described} that is in no variable");

  /// <summary>The fields a member of a cursor needs, as the arguments that follow its own.</summary>
  private List<IrExpr> CursorArguments(Cursor cursor, ISymbol member, ExpressionSyntax access, IReadOnlyList<ArgumentSyntax> arguments) {
    var variables = access is MemberAccessExpressionSyntax { Expression: var named } ? this.CursorVariables(named) : this._variables;
    if (variables is null)
      throw InNoVariable(cursor, access);

    // The member would write one field under two names.
    if (this.PassedField(variables, arguments) is { } twice)
      throw new UnsupportedException(twice, $"a field of {cursor.Described} passed by reference to a member of it");

    if (arguments.FirstOrDefault(argument => this.CursorVariables(argument.Expression) == variables) is { } same)
      throw new UnsupportedException(same, $"{cursor.Described} passed by reference to a member of it");

    return FieldArguments(cursor, variables, UsesOf(cursor, member.DeclaringSyntaxReferences[0].GetSyntax()));
  }

  private static List<IrExpr> FieldArguments(Cursor cursor, Dictionary<ISymbol, IrLocal> variables, (HashSet<ISymbol> Used, HashSet<ISymbol> Written) uses)
    => [.. cursor.Fields.Where(field => uses.Used.Contains(field.Symbol)).Select(field => {
      var held = Held(variables[field.Symbol]);
      return uses.Written.Contains(field.Symbol) ? new IrRef(held) : held;
    })];

  /// <summary>
  /// Declares a variable of a cursor, <c>var bits = new BitReader(data)</c>: a variable per field, given what the
  /// initializers and the constructor give it, or zero. The arguments run first, as C# evaluates them.
  /// </summary>
  private void CursorDeclaration(Cursor cursor, VariableDeclaratorSyntax declarator, List<IrStmt> into, List<IrStmt>? scope) {
    if (declarator.Initializer?.Value is not BaseObjectCreationExpressionSyntax { Initializer: null } creation)
      throw new UnsupportedException(declarator, $"a variable of {cursor.Described} that is not made by a constructor");

    this.StepsInFront(creation, into);
    var constructor = (IMethodSymbol)model.GetSymbolInfo(creation).Symbol!;
    var values = this.Arguments(constructor, creation.ArgumentList?.Arguments ?? [], creation);
    var assignments = constructor.IsImplicitlyDeclared ? [] : CursorAssignments(cursor, constructor);

    var prefix = declarator.Identifier.ValueText;
    var taken = declarator.Ancestors().OfType<MemberDeclarationSyntax>().First().DescendantTokens().Where(token => token.IsKind(SyntaxKind.IdentifierToken)).Select(token => token.ValueText).ToHashSet();
    var variables = new Dictionary<ISymbol, IrLocal>(SymbolEqualityComparer.Default);
    var declared = new HashSet<IrLocal>();

    // The constructor may belong to the cursor whose member is being lowered: its names mean the new one until it is made.
    var symbols = cursor.Fields.Select(field => field.Symbol).Concat(constructor.Parameters).ToList();
    var outer = symbols.Where(this._variables.ContainsKey).ToDictionary(symbol => symbol, symbol => this._variables[symbol], SymbolEqualityComparer.Default);
    foreach (var symbol in symbols)
      this._variables.Remove(symbol);

    foreach (var (parameter, value) in constructor.Parameters.Zip(values)) {
      var field = cursor.Fields.FirstOrDefault(field => SymbolEqualityComparer.Default.Equals(field.Symbol, parameter)) ?? OnlyFieldOf(parameter, value.Type);
      if (field is null && Simple(value) && !assignments.Any(assignment => Names(assignment.Value, parameter)))
        continue;

      var variable = field is null ? this.Local(Free($"{prefix}_{parameter.Name}", taken), value.Type) : Variable(field);
      this._variables[parameter] = variable;
      Give(variable, value);
    }

    var (file, semantics) = (path, model);
    (path, model) = (cursor.Path, cursor.Model);
    try {
      foreach (var (field, value) in assignments) {
        // The parameter is the variable of the field.
        if (Bare(value) is IdentifierNameSyntax name && model.GetSymbolInfo(name).Symbol is IParameterSymbol passed && variables.TryGetValue(field.Symbol, out var given) && this._variables[passed] == given) {
          this._variables[field.Symbol] = given;
          continue;
        }

        if (cursor.Unread.Contains(field.Symbol) && model.GetConstantValue(value).HasValue)
          continue;

        if (UsesOf(cursor, value).Used.Any(read => !this._variables.ContainsKey(read)))
          throw new UnsupportedException(value, $"a constructor of a {(cursor.Type.IsRefLikeType ? "ref " : "")}struct that reads a field before it gives it a value");

        this.StepsInFront(value, into);
        var variable = Variable(field);
        var (initial, after) = this.Initialized(value, into, variable);
        Give(variable, initial);
        into.AddRange(after);
        this._variables[field.Symbol] = variable;
      }

      foreach (var field in cursor.Fields.Where(field => !variables.ContainsKey(field.Symbol) && !cursor.Unread.Contains(field.Symbol)))
        Give(Variable(field), this.Nothing(field.Type, declarator));
    } finally {
      (path, model) = (file, semantics);
      foreach (var symbol in symbols)
        this._variables.Remove(symbol);
      foreach (var (symbol, variable) in outer)
        this._variables[symbol] = variable;
    }

    this._cursorVariables[model.GetDeclaredSymbol(declarator)!] = variables;

    IrLocal Variable(CursorField field)
      => variables.TryGetValue(field.Symbol, out var known) ? known : variables[field.Symbol] = this.Local(Free($"{prefix}_{field.Name}", taken), field.Type);

    void Give(IrLocal variable, IrExpr value) {
      if (!declared.Add(variable) || scope is not null)
        into.Add(new IrAssign(variable, value));
      else
        into.Add(new IrDeclare(variable, value));

      if (scope is not null && !scope.OfType<IrDeclare>().Any(declaration => declaration.Local == variable))
        scope.Add(new IrDeclare(variable, this.BesideJumps((VariableDeclarationSyntax)declarator.Parent!, variable.Type)));
    }

    // The one field a parameter is for, given the parameter as it is and nothing else: one variable is enough.
    CursorField? OnlyFieldOf(IParameterSymbol parameter, IrType type) {
      var uses = assignments.Where(assignment => Names(assignment.Value, parameter)).ToList();
      return uses is [var (field, value)] && IsParameter(Bare(value), parameter) && field.Type == type && assignments.Count(assignment => assignment.Field == field) == 1 ? field : null;
    }

    bool Names(ExpressionSyntax value, IParameterSymbol parameter) => value.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(name => IsParameter(name, parameter));

    bool IsParameter(ExpressionSyntax name, IParameterSymbol parameter) => name is IdentifierNameSyntax && SymbolEqualityComparer.Default.Equals(cursor.Model.GetSymbolInfo(name).Symbol, parameter);
  }

  /// <summary>What a constructor gives the fields: the initializers in the order they are written, then the assignments of its body.</summary>
  private static List<(CursorField Field, ExpressionSyntax Value)> CursorAssignments(Cursor cursor, IMethodSymbol constructor) {
    var assignments = cursor.Fields.Where(field => field.Initializer is not null).Select(field => (Field: field, Value: field.Initializer!)).ToList();
    if (constructor.DeclaringSyntaxReferences[0].GetSyntax() is not ConstructorDeclarationSyntax declaration)
      return assignments;

    IEnumerable<SyntaxNode> statements = declaration.ExpressionBody is { } body ? [body.Expression] : declaration.Body!.Statements;
    foreach (var statement in statements) {
      var expression = statement is ExpressionStatementSyntax { Expression: var inner } ? inner : statement;
      if (expression is not AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression, Left: IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } } assignment
          || cursor.Fields.FirstOrDefault(field => SymbolEqualityComparer.Default.Equals(field.Symbol, cursor.Model.GetSymbolInfo(assignment.Left).Symbol)) is not { } target)
        throw new UnsupportedException(statement, "a constructor of a ref struct that does more than assign its fields");

      assignments.Add((target, assignment.Right));
    }

    return assignments;
  }

  /// <summary>What a field nothing gives a value holds: zero, an empty view or no object.</summary>
  private IrExpr Nothing(IrType type, SyntaxNode node) {
    this.RefuseDefault(type, node);
    return type.IsView || type.IsMemory ? EmptyView(type)
      : type.IsArray || type.IsObject || type.IsFunction ? new IrNull(type)
      : type.IsOptional ? new IrNone(type)
      : type.IsNumeric || type.IsEnum || type == IrType.Bool || type.IsStruct ? this.Zero(type, node)
      : throw new UnsupportedException(node, $"a field of the type {type} of a ref struct without a value");
  }

}
