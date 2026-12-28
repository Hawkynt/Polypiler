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
/// seen by the method. No object is made, and the view it reads is never stored.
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

  /// <summary>A <c>ref struct</c> of the file, with the fields in the order they are given their values.</summary>
  private sealed record Cursor(INamedTypeSymbol Type, string Path, BoundModel Model, IReadOnlyList<CursorField> Fields) {

    /// <summary>What the members looked at so far use and write.</summary>
    public Dictionary<SyntaxNode, (HashSet<ISymbol> Used, HashSet<ISymbol> Written)> Uses { get; } = [];

  }

  private readonly Dictionary<INamedTypeSymbol, Cursor> _cursors = new(SymbolEqualityComparer.Default);

  /// <summary>The variables of the fields of every cursor that is in a variable of the function being lowered.</summary>
  private readonly Dictionary<ISymbol, Dictionary<ISymbol, IrLocal>> _cursorVariables = new(SymbolEqualityComparer.Default);

  /// <summary>Whether a struct is one that never leaves the stack.</summary>
  private static bool IsRefStruct(TypeDeclarationSyntax type) => type.Modifiers.Any(SyntaxKind.RefKeyword);

  private bool IsCursorField(ISymbol member) => member.ContainingType is { } owner && this._cursors.GetValueOrDefault(owner)?.Fields.Any(field => SymbolEqualityComparer.Default.Equals(field.Symbol, member)) == true;

  /// <summary>Whether an expression names a field of a cursor. No reference but its own reaches one, as a member never gets one of its fields by reference.</summary>
  private bool IsFieldOfCursor(ExpressionSyntax expression) => model.GetSymbolInfo(expression).Symbol is { } symbol && this.IsCursorField(symbol);

  /// <summary>Declares the cursors of every file, once the types their fields may have are declared.</summary>
  private void DeclareCursors(IEnumerable<(string Path, BoundModel Model, TypeDeclarationSyntax Type)> structs) {
    foreach (var (file, semantics, type) in structs.Where(part => IsRefStruct(part.Type))) {
      (path, model) = (file, semantics);
      var symbol = semantics.GetDeclaredSymbol(type)!;
      try {
        this._cursors[symbol] = new(symbol, file, semantics, this.CursorFields(type, symbol));
        this._structParts.Add((file, semantics, type));
      } catch (UnsupportedException unsupported) {
        this.Report(unsupported);
        // One that is refused is a struct without fields, so that its uses do not report it again.
        this._structs[symbol] = new(symbol.Name);
        this._structs[symbol].Define([]);
      }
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
          }

          break;
        case PropertyDeclarationSyntax property when IsAutomatic(property):
          RefuseExtras(property);
          var automatic = model.GetDeclaredSymbol(property)!;
          fields.Add(new(automatic, this.Map(automatic.Type, property.Type), property.Initializer?.Value));
          break;
        case ConstructorDeclarationSyntax constructor:
          if (constructor.Modifiers.Any(SyntaxKind.StaticKeyword))
            throw new UnsupportedException(constructor, "a static constructor");
          if (constructor.Initializer is { } chained)
            throw new UnsupportedException(chained, "a constructor of a ref struct that calls another");

          RefusePassing(constructor.ParameterList);
          break;
        default:
          RefuseStructMember(member);
          break;
      }

    return fields;

    static void RefusePassing(ParameterListSyntax parameters) {
      if (parameters.Parameters.FirstOrDefault(parameter => parameter.Modifiers.Count > 0) is { } passed)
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
  /// The fields of a cursor that code of its own needs, itself or in the members it calls on the same cursor, and
  /// those it writes or hands out by reference.
  /// </summary>
  private static (HashSet<ISymbol> Used, HashSet<ISymbol> Written) UsesOf(Cursor cursor, SyntaxNode code) {
    if (cursor.Uses.TryGetValue(code, out var known))
      return known;

    var fields = cursor.Fields.Select(field => field.Symbol).ToHashSet(SymbolEqualityComparer.Default);
    var used = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
    var written = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
    var seen = new HashSet<SyntaxNode> { code };
    var open = new Stack<SyntaxNode>(seen);
    while (open.TryPop(out var next))
      foreach (var node in next.DescendantNodesAndSelf().OfType<ExpressionSyntax>()) {
        if (Member(node) is { } member) {
          if (fields.Contains(member))
            used.Add(member);
          else if (member is IMethodSymbol or IPropertySymbol && member.DeclaringSyntaxReferences[0].GetSyntax() is var body && seen.Add(body))
            open.Push(body);
        }

        if (WrittenBy(node) is { } target)
          written.UnionWith(Targets(target).Where(fields.Contains));
      }

    return cursor.Uses[code] = (used, written);

    // An instance member of the cursor the code belongs to, not of another one of the same type.
    ISymbol? Member(ExpressionSyntax node)
      => node is IdentifierNameSyntax && !(node.Parent is MemberAccessExpressionSyntax access && access.Name == node && access.Expression is not ThisExpressionSyntax)
        && cursor.Model.GetSymbolInfo(node).Symbol is { IsStatic: false } symbol && (fields.Contains(symbol) || SymbolEqualityComparer.Default.Equals(symbol.ContainingType, cursor.Type) && symbol is IMethodSymbol { MethodKind: MethodKind.Ordinary } or IPropertySymbol)
          ? symbol
          : null;

    // A field, or the field a part of a struct is in.
    IEnumerable<ISymbol> Targets(ExpressionSyntax place) => Bare(place) switch {
      TupleExpressionSyntax targets => targets.Arguments.SelectMany(target => Targets(target.Expression)),
      IdentifierNameSyntax name => Member(name) is { } member ? [member] : [],
      MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } access => Targets(access.Name),
      MemberAccessExpressionSyntax access when cursor.Model.GetTypeInfo(access.Expression).Type is { IsValueType: true } => Targets(access.Expression),
      _ => []
    };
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
    var fields = new List<IrLocal>();
    foreach (var field in cursor.Fields.Where(field => used.Contains(field.Symbol))) {
      var isWritten = written.Contains(field.Symbol);
      if (isWritten && (field.Type.IsStruct || field.Type.IsView || field.Type.IsMemory))
        throw new UnsupportedException(node, $"{Describe(node)}, which writes the field {field.Symbol.Name} of the type {field.Type}");

      fields.Add(new(Free(field.Name, taken), field.Type) { Mode = isWritten ? IrLocalMode.Ref : IrLocalMode.Value });
    }

    var function = this.Function(name, false, method, node, parameters, null, () => {
      foreach (var (field, variable) in cursor.Fields.Where(field => used.Contains(field.Symbol)).Zip(fields))
        this._variables[field.Symbol] = variable;

      return [];
    }, block, expression);
    this.RefuseHiding(node, fields);
    return function with { Parameters = [.. function.Parameters, .. fields], Defaults = [] };
  }

  /// <summary>A name, or the name with the first number from 2 on that is not taken; it is taken then.</summary>
  private static string Free(string name, HashSet<string> taken) {
    var free = name;
    for (var number = 2; !taken.Add(free); ++number)
      free = $"{name}{number}";

    return free;
  }

  /// <summary>
  /// The variable of a field of a cursor, <c>this.position</c> in a member and <c>bits.Position</c> where the
  /// cursor is in a variable, or <see langword="null"/> for any other member access.
  /// </summary>
  private IrLocal? CursorVariable(MemberAccessExpressionSyntax access)
    => this._cursors.Count > 0 && model.GetSymbolInfo(access).Symbol is { } field ? this.CursorVariables(access.Expression)?.GetValueOrDefault(field) : null;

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
    if (this._cursors.Count == 0 || expression is not (IdentifierNameSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax))
      return null;

    if (expression is MemberAccessExpressionSyntax access && this.CursorVariable(access) is { } variable)
      return Held(variable);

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

  private static UnsupportedException InNoVariable(Cursor cursor, SyntaxNode node) => new(node, $"a member of the ref struct {cursor.Type.Name} that is in no variable");

  /// <summary>The fields a member of a cursor needs, as the arguments that follow its own.</summary>
  private List<IrExpr> CursorArguments(Cursor cursor, ISymbol member, ExpressionSyntax access, IReadOnlyList<ArgumentSyntax> arguments) {
    var variables = access is MemberAccessExpressionSyntax { Expression: var named } ? this.CursorVariables(named) : this._variables;
    if (variables is null)
      throw InNoVariable(cursor, access);

    // The member would write one field under two names.
    if (arguments.FirstOrDefault(argument => argument.RefKindKeyword.Kind() is SyntaxKind.RefKeyword or SyntaxKind.OutKeyword && this.VariableOf(argument.Expression) is { } passed && cursor.Fields.Any(field => variables.GetValueOrDefault(field.Symbol) == passed)) is { } twice)
      throw new UnsupportedException(twice, $"a field of the ref struct {cursor.Type.Name} passed by reference to a member of it");

    var (used, written) = UsesOf(cursor, member.DeclaringSyntaxReferences[0].GetSyntax());
    return [.. cursor.Fields.Where(field => used.Contains(field.Symbol)).Select(field => {
      var held = Held(variables[field.Symbol]);
      return written.Contains(field.Symbol) ? new IrRef(held) : held;
    })];
  }

  /// <summary>
  /// Declares a variable of a cursor, <c>var bits = new BitReader(data)</c>: a variable per field, given what the
  /// initializers and the constructor give it, or zero. The arguments run first, as C# evaluates them.
  /// </summary>
  private void CursorDeclaration(Cursor cursor, VariableDeclaratorSyntax declarator, List<IrStmt> into, List<IrStmt>? scope) {
    if (declarator.Initializer?.Value is not BaseObjectCreationExpressionSyntax { Initializer: null } creation)
      throw new UnsupportedException(declarator, $"a variable of the ref struct {cursor.Type.Name} that is not made by a constructor");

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

        if (UsesOf(cursor, value).Used.Any(read => !this._variables.ContainsKey(read)))
          throw new UnsupportedException(value, "a constructor of a ref struct that reads a field before it gives it a value");

        this.StepsInFront(value, into);
        var variable = Variable(field);
        var (initial, after) = this.Initialized(value, into, variable);
        Give(variable, initial);
        into.AddRange(after);
        this._variables[field.Symbol] = variable;
      }

      foreach (var field in cursor.Fields.Where(field => !variables.ContainsKey(field.Symbol)))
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
  private IrExpr Nothing(IrType type, SyntaxNode node)
    => type.IsView || type.IsMemory ? EmptyView(type)
      : type.IsArray || type.IsObject || type.IsFunction ? new IrNull(type)
      : type.IsOptional ? new IrNone(type)
      : type.IsNumeric || type.IsEnum || type == IrType.Bool || type.IsStruct ? this.Zero(type, node)
      : throw new UnsupportedException(node, $"a field of the type {type} of a ref struct without a value");

}
