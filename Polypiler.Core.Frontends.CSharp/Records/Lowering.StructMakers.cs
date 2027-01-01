using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Constructors of structs that do more than give each field a parameter or a constant (#3953). Each is a
/// function of the module, <c>Point_Create</c>, that has a variable per field and makes the struct from them where
/// the constructor returns. A field is declared where a statement at the top of the body first gives it a value;
/// any other begins with the zero of its type, as in C#.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The function a constructor of a struct is.</summary>
  /// <param name="Name">Its name.</param>
  /// <param name="Path">The file it is in.</param>
  /// <param name="Model">The model it is read with.</param>
  /// <param name="Declaration">The constructor, or the struct where it is the primary one.</param>
  private sealed record Maker(string Name, string Path, BoundModel Model, SyntaxNode Declaration);

  private readonly Dictionary<IMethodSymbol, Maker> _makers = new(SymbolEqualityComparer.Default);

  /// <summary>The field, the property or the parameter of a primary constructor each field of a struct is.</summary>
  private readonly Dictionary<IrField, ISymbol> _symbolOf = new(ReferenceEqualityComparer.Instance);

  /// <summary>The values the declarations of the fields of the structs give them.</summary>
  private readonly Dictionary<IrField, ExpressionSyntax> _initial = new(ReferenceEqualityComparer.Instance);

  /// <summary>The struct whose constructor is being lowered, with the variables of its fields; <see langword="null"/> in any other function.</summary>
  private (IrType Type, List<IrLocal> Fields)? _making;

  /// <summary>
  /// Decides for every constructor of a struct whether a call is the value it builds, or one of the function it is.
  /// </summary>
  private void StructConstructors(TypeDeclarationSyntax type, INamedTypeSymbol symbol, IrStructType declared) {
    var makers = new List<(IMethodSymbol Constructor, SyntaxNode Declaration)>();
    if (type.ParameterList is not null) {
      var primary = symbol.InstanceConstructors.First(constructor => constructor.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() == type));
      if (this.PrimarySources(type, symbol, primary, declared.Fields) is { } sources)
        this._constructors[primary] = sources;
      else
        makers.Add((primary, type));
    }

    var written = type.Members.OfType<ConstructorDeclarationSyntax>().ToList();
    foreach (var constructor in written) {
      if (constructor.Modifiers.Any(SyntaxKind.StaticKeyword))
        throw new UnsupportedException(constructor, "a static constructor");

      if (constructor.ParameterList.Parameters.FirstOrDefault(parameter => parameter.Modifiers.Count > 0) is { } passed)
        throw new UnsupportedException(passed, "a constructor parameter with a modifier");
    }

    var hasInitial = declared.Fields.Any(this._initial.ContainsKey);
    foreach (var constructor in written.Where(constructor => constructor.Initializer is null))
      if (!hasInitial && this.PlainSources(constructor, declared) is { } sources)
        this._constructors[model.GetDeclaredSymbol(constructor)!] = sources;
      else
        makers.Add((model.GetDeclaredSymbol(constructor)!, constructor));

    makers.AddRange(this.ChainedConstructors(written.Where(constructor => constructor.Initializer is not null)));
    // The fields of a struct laid out by hand may share their bytes, which variables do not.
    if (makers.Count > 0 && declared.Layout is not null)
      throw new UnsupportedException(makers[0].Declaration, "a constructor with logic beyond giving each field a parameter or a constant of a struct with a layout");

    foreach (var (constructor, declaration) in makers)
      this._makers[constructor] = new(this.Unused($"{this.TypeName(symbol)}_Create"), path, model, declaration);
  }

  /// <summary>The functions the constructors of the structs are.</summary>
  private IEnumerable<IrFunction> StructMakers() {
    foreach (var (constructor, maker) in this._makers) {
      (path, model) = (maker.Path, maker.Model);
      IrFunction? function = null;
      try {
        var isPublic = constructor.DeclaredAccessibility == Accessibility.Public && this.IsShown(constructor.ContainingType);
        var parameters = maker.Declaration is ConstructorDeclarationSyntax written ? written.ParameterList : ((TypeDeclarationSyntax)maker.Declaration).ParameterList!;
        this._making = (IrType.Struct(this._structs[constructor.ContainingType]), []);
        function = this.Function(maker.Name, isPublic, constructor, maker.Declaration, parameters.Parameters, null, () => this.MakerBody(constructor, maker.Declaration), null, null);
      } catch (UnsupportedException unsupported) {
        this.Report(unsupported);
      }

      this._making = null;
      if (function is not null)
        yield return function;

      foreach (var lifted in this.LiftedFunctions())
        yield return lifted;
    }
  }

  /// <summary>What a constructor does: the values its fields begin with, its body, and the struct made of them.</summary>
  private List<IrStmt> MakerBody(IMethodSymbol constructor, SyntaxNode declaration) {
    var into = new List<IrStmt>();
    var (type, variables) = this._making!.Value;
    var written = declaration as ConstructorDeclarationSyntax;
    var open = this.MakerVariables(constructor, declaration, variables);
    if (written?.Initializer is { } chained) {
      var target = (IMethodSymbol)model.GetSymbolInfo(chained).Symbol!;
      var made = target.IsImplicitlyDeclared ? this.Default(type, chained) : this.Made(type, target, chained.ArgumentList.Arguments, chained);
      if (written.Body is { Statements.Count: 0 }) {
        into.Add(new IrReturn(made));
        return into;
      }

      var whole = this.Once(made, into);
      foreach (var (field, variable) in type.StructType!.Fields.Zip(variables))
        into.Add(new IrDeclare(variable, new IrFieldLoad(whole, field)));

      open.Clear();
    } else {
      foreach (var (field, value) in type.StructType!.Fields.Where(this._initial.ContainsKey).Select(field => (Field: field, Value: this._initial[field])).OrderBy(entry => entry.Value.SpanStart))
        this.Give(this._symbolOf[field], value, open, into);
    }

    var isLeft = true;
    if (written?.ExpressionBody is { } arrow)
      this.MakerExpression(arrow.Expression, open, into);
    else if (written?.Body is { } body) {
      isLeft = model.Inner.AnalyzeControlFlow(body)!.EndPointIsReachable;
      this.MakerStatements(body.Statements, open, into);
    }

    if (!isLeft)
      return into;

    this.Begin(open.Keys, declaration, open, into);
    into.Add(new IrReturn(this.Made()));
    return into;
  }

  /// <summary>
  /// Makes the variables of the fields, named after them, and gives those that no parameter is: each has to be
  /// declared before it is used.
  /// </summary>
  private Dictionary<ISymbol, IrLocal> MakerVariables(IMethodSymbol constructor, SyntaxNode declaration, List<IrLocal> variables) {
    var open = new Dictionary<ISymbol, IrLocal>(SymbolEqualityComparer.Default);
    var isPrimary = declaration is TypeDeclarationSyntax;
    var fields = this._making!.Value.Type.StructType!.Fields;
    var taken = constructor.Parameters.Select(parameter => parameter.Name)
      .Concat(declaration.DescendantTokens().Where(token => token.IsKind(SyntaxKind.IdentifierToken) && !(token.Parent is IdentifierNameSyntax name && model.GetSymbolInfo(name).Symbol is IFieldSymbol or IPropertySymbol)).Select(token => token.ValueText))
      .ToHashSet();
    foreach (var field in fields) {
      var symbol = this._symbolOf[field];
      // No body of a primary constructor writes its parameters, so one that is a field is its variable.
      if (isPrimary && (symbol as IParameterSymbol ?? this.PositionalParameter(symbol, constructor)) is { } parameter) {
        variables.Add(this._variables[parameter]);
        continue;
      }

      var trimmed = field.Name.TrimStart('_');
      var name = trimmed.Length == 0 || char.IsDigit(trimmed[0]) ? field.Name : $"{char.ToLowerInvariant(trimmed[0])}{trimmed[1..]}";
      var variable = this.Local(Free(name, taken), field.Type);
      variables.Add(variable);
      open[symbol] = this._variables[symbol] = variable;
    }

    return open;
  }

  /// <summary>The parameter the compiler makes a property of a record struct from, or <see langword="null"/>.</summary>
  private IParameterSymbol? PositionalParameter(ISymbol member, IMethodSymbol primary)
    => member.DeclaringSyntaxReferences[0].GetSyntax() is ParameterSyntax ? primary.Parameters.First(parameter => parameter.Name == member.Name) : null;

  /// <summary>
  /// The statements of a constructor. Where a jump or a <c>using</c> needs the statements behind it, no field can be
  /// declared between them, and each begins with its zero.
  /// </summary>
  private void MakerStatements(SyntaxList<StatementSyntax> statements, Dictionary<ISymbol, IrLocal> open, List<IrStmt> into) {
    if (statements.FirstOrDefault(statement => statement is LocalFunctionStatementSyntax) is { } local)
      throw new UnsupportedException(local, "a local function in a constructor of a struct");

    if (statements.FirstOrDefault(statement => statement is LabeledStatementSyntax or LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 }) is { } listed) {
      this.Begin(open.Keys, listed, open, into);
      this.Statements(statements, into);
      return;
    }

    foreach (var statement in statements)
      if (statement is ExpressionStatementSyntax { Expression: var expression }) {
        this.MakerExpression(expression, open, into);
      } else {
        this.Begin(this.Named(statement, open), statement, open, into);
        this.Statement(statement, into);
      }
  }

  /// <summary>An expression that stands as a statement: the value of a field nothing named before, a list of them, or anything else.</summary>
  private void MakerExpression(ExpressionSyntax expression, Dictionary<ISymbol, IrLocal> open, List<IrStmt> into) {
    if (expression is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } assignment && !this.Named(assignment.Right, open).Any()) {
      if (this.OpenField(assignment.Left, open) is { } field) {
        this.Give(field, assignment.Right, open, into);
        return;
      }

      // (X, Y) = (x, y): no value reads a field, so one is given after the other.
      if (assignment is { Left: TupleExpressionSyntax targets, Right: TupleExpressionSyntax values } && targets.Arguments.Count == values.Arguments.Count) {
        var pairs = targets.Arguments.Zip(values.Arguments, (target, value) => (Field: this.OpenField(target.Expression, open), Value: value.Expression)).ToList();
        if (pairs.All(pair => pair.Field is not null && this.Map(model.GetTypeInfo(pair.Value).ConvertedType, pair.Value) == open[pair.Field].Type) && pairs.Select(pair => open[pair.Field!]).Distinct().Count() == pairs.Count) {
          foreach (var (target, value) in pairs)
            this.Give(target!, value, open, into);

          return;
        }
      }
    }

    this.Begin(this.Named(expression, open), expression, open, into);
    if (!this.IsFirstValue(expression, into))
      this.Effect(expression, into);
  }

  /// <summary>The field an expression is, where it has no variable declared yet.</summary>
  private ISymbol? OpenField(ExpressionSyntax target, Dictionary<ISymbol, IrLocal> open)
    => target is IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } && model.GetSymbolInfo(target).Symbol is { } symbol && open.ContainsKey(symbol) ? symbol : null;

  /// <summary>Declares the variable of a field with the value it is given.</summary>
  private void Give(ISymbol field, ExpressionSyntax value, Dictionary<ISymbol, IrLocal> open, List<IrStmt> into) {
    open.Remove(field, out var variable);
    if (value is InitializerExpressionSyntax list) {
      into.Add(new IrDeclare(variable!, this.ArrayOf(variable!.Type, list)));
      return;
    }

    this.StepsInFront(value, into);
    var (initial, after) = this.Initialized(value, into, variable);
    into.Add(new IrDeclare(variable!, initial));
    into.AddRange(after);
  }

  /// <summary>Declares the variables of fields with the zero of their types.</summary>
  private void Begin(IEnumerable<ISymbol> fields, SyntaxNode node, Dictionary<ISymbol, IrLocal> open, List<IrStmt> into) {
    foreach (var field in fields.ToList()) {
      open.Remove(field, out var variable);
      if (variable!.Type.IsArray)
        throw new UnsupportedException(node, $"a constructor of a struct that may leave the array field {field.Name} without a value");

      into.Add(new IrDeclare(variable, this.Nothing(variable.Type, node)));
    }
  }

  /// <summary>
  /// The fields without a variable that code names: all of them where it returns, uses the struct as a whole, or calls a
  /// member of it.
  /// </summary>
  private IEnumerable<ISymbol> Named(SyntaxNode code, Dictionary<ISymbol, IrLocal> open) {
    if (open.Count == 0)
      return [];

    var named = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
    foreach (var node in code.DescendantNodesAndSelf())
      switch (node) {
        case ReturnStatementSyntax:
        case ThisExpressionSyntax when node.Parent is not MemberAccessExpressionSyntax:
          return open.Keys;
        case IdentifierNameSyntax { Parent: MemberAccessExpressionSyntax { Expression: not ThisExpressionSyntax } access } when access.Name == node:
        case IdentifierNameSyntax { Parent: AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } entry } when entry.Left == node:
        case IdentifierNameSyntax { Parent: NameColonSyntax }:
          break;
        case IdentifierNameSyntax name when model.GetSymbolInfo(name).Symbol is { IsStatic: false } symbol:
          if (open.ContainsKey(symbol))
            named.Add(symbol);
          else if (symbol is IMethodSymbol { MethodKind: MethodKind.Ordinary } || symbol is IPropertySymbol && !this._fields.ContainsKey(symbol))
            return open.Keys;

          break;
      }

    return open.Keys.Where(named.Contains);
  }

  /// <summary>The struct being made, as its fields are now.</summary>
  private IrStructNew Made() {
    var (type, variables) = this._making!.Value;
    return new(type, [.. variables.Select(variable => new IrLocalRef(variable))]);
  }

  /// <summary>The struct a member is called on without a name in front of it: the receiver, or the one being made as it is now.</summary>
  private IrExpr OwnStruct(SyntaxNode node, IEnumerable<SyntaxNode> arguments) {
    if (this._receiver is { } receiver)
      return new IrLocalRef(receiver);

    return arguments.SelectMany(argument => argument.DescendantNodes()).OfType<ExpressionSyntax>().Any(expression => WrittenBy(expression) is not null)
      ? throw new UnsupportedException(node, "an argument with an assignment in a call on the struct being made")
      : this.Made();
  }

  /// <summary>
  /// Where a primary constructor takes each field from: the parameter it keeps or makes a property of, the parameter
  /// or the constant an initializer names, or zero for a field without either; <see langword="null"/> where an initializer computes.
  /// </summary>
  private List<FieldSource>? PrimarySources(TypeDeclarationSyntax type, INamedTypeSymbol symbol, IMethodSymbol primary, IReadOnlyList<IrField> fields) {
    var sources = new List<FieldSource>();
    foreach (var field in fields)
      if ((this._symbolOf[field] as IParameterSymbol ?? this.PositionalParameter(this._symbolOf[field], primary)) is { } parameter)
        sources.Add(new(parameter.Ordinal, null));
      else if (this._initial.TryGetValue(field, out var value))
        if (value is not InitializerExpressionSyntax && this.SourceOf(value, field.Type, symbol) is { } source)
          sources.Add(source);
        else
          return null;
      else if (field.Type.IsNumeric || field.Type == IrType.Bool)
        sources.Add(new(-1, new IrConst(field.Type, 0)));
      else if (field.Type.IsArray)
        throw new UnsupportedException(type, $"a member of the type {field.Type} of a {(type is RecordDeclarationSyntax ? "record struct" : "struct")} without a value");
      else
        return null;

    return sources;
  }

  /// <summary>Declares the parameters of the primary constructor of a struct that its members use, each of which is a field.</summary>
  private void KeptParameters(StructDeclarationSyntax type, INamedTypeSymbol symbol, List<IrField> fields) {
    var primary = symbol.InstanceConstructors.First(constructor => constructor.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() == type));
    var uses = this.ParameterUses(symbol, primary);
    foreach (var parameter in primary.Parameters) {
      var node = type.ParameterList!.Parameters[parameter.Ordinal];
      if (node.Modifiers.Count > 0)
        throw new UnsupportedException(node, "a constructor parameter with a modifier");

      if (uses[parameter].FirstOrDefault(use => IsInitializing(use) && this.IsWriteOfParameter(use)) is { } write)
        throw new UnsupportedException(write, "a parameter of a primary constructor written in an initializer");

      if (uses[parameter].All(IsInitializing))
        continue;

      var field = new IrField(this.KeptName(symbol, parameter.Name, fields.Select(other => other.Name)), this.FieldType(parameter.Type, node), true);
      this._fields[parameter] = field;
      this._symbolOf[field] = parameter;
      fields.Add(field);
    }
  }

}
