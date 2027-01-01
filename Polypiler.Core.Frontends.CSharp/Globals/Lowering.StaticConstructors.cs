using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Static constructors (#3737): each is a private function of the module, which the initializer of the module
/// runs. .NET runs one before the first use of its class, the module when it is loaded; nothing tells the two
/// apart where the constructor touches the static fields of its own class alone and no initializer of another
/// class reads those. The statement that gives an array or a string field without an initializer its first
/// value is that field's initializer, since no such global of the IR is ever <c>null</c>.
/// </summary>
internal sealed partial class Lowering {

  private readonly List<(string Path, BoundModel Model, ConstructorDeclarationSyntax Syntax, IMethodSymbol Symbol)> _staticConstructors = [];

  /// <summary>The static fields and properties that a static constructor assigns, or passes by reference: none is a constant.</summary>
  private readonly HashSet<ISymbol> _givenByConstructors = new(SymbolEqualityComparer.Default);

  /// <summary>The first values static constructors give the array and string fields without an initializer.</summary>
  private readonly Dictionary<ISymbol, (string Path, BoundModel Model, AssignmentExpressionSyntax Assignment)> _firstValues = new(SymbolEqualityComparer.Default);

  private static bool IsStaticConstructor(MemberDeclarationSyntax member)
    => member is ConstructorDeclarationSyntax constructor && constructor.Modifiers.Any(SyntaxKind.StaticKeyword);

  /// <summary>Finds the static constructors of the classes and what they give the static fields, before any field is lowered.</summary>
  private void FindStaticConstructors(IEnumerable<(string Path, BoundModel Model, CompilationUnitSyntax Root)> parts) {
    foreach (var (file, semantics, root) in parts)
      foreach (var constructor in root.DescendantNodes().OfType<ConstructorDeclarationSyntax>().Where(member => IsStaticConstructor(member) && member.Parent is not StructDeclarationSyntax)) {
        var symbol = semantics.GetDeclaredSymbol(constructor)!;
        if (symbol.ContainingType.IsGenericType)
          continue;

        this._staticConstructors.Add((file, semantics, constructor, symbol));
        this._givenByConstructors.UnionWith(constructor.DescendantNodes().OfType<IdentifierNameSyntax>().Where(IsGiven)
          .Select(name => semantics.GetSymbolInfo(name).Symbol).OfType<ISymbol>().Where(given => given is { IsStatic: true } and (IFieldSymbol or IPropertySymbol)));
        foreach (var assignment in FirstAssignments(constructor))
          if (semantics.GetSymbolInfo(assignment.Left).Symbol is IFieldSymbol { IsStatic: true } field && LacksInitializer(field)
              && SymbolEqualityComparer.Default.Equals(field.ContainingType, symbol.ContainingType) && StandsAlone(semantics, assignment.Right))
            this._firstValues.TryAdd(field, (file, semantics, assignment));
      }
  }

  /// <summary>The assignments that are statements of the constructor's own block, up to the first statement that may leave it.</summary>
  private static IEnumerable<AssignmentExpressionSyntax> FirstAssignments(ConstructorDeclarationSyntax constructor)
    => constructor.ExpressionBody is { } arrow
      ? new[] { arrow.Expression }.OfType<AssignmentExpressionSyntax>().Where(assignment => assignment.IsKind(SyntaxKind.SimpleAssignmentExpression))
      : constructor.Body!.Statements.TakeWhile(statement => !statement.DescendantNodesAndSelf().Any(node => node is ReturnStatementSyntax or GotoStatementSyntax))
        .OfType<ExpressionStatementSyntax>().Select(statement => statement.Expression)
        .OfType<AssignmentExpressionSyntax>().Where(assignment => assignment.IsKind(SyntaxKind.SimpleAssignmentExpression));

  /// <summary>Whether a field holds an array or a string and starts as <c>null</c>.</summary>
  private static bool LacksInitializer(IFieldSymbol field)
    => (field.Type is IArrayTypeSymbol { Rank: 1 } || field.Type.SpecialType == SpecialType.System_String)
      && field.DeclaringSyntaxReferences is [var reference] && reference.GetSyntax() is VariableDeclaratorSyntax { Initializer: null };

  /// <summary>Whether an expression means the same in front of the constructor: it names no variable of it and gives nothing a value.</summary>
  private static bool StandsAlone(BoundModel semantics, ExpressionSyntax value)
    => !value.DescendantNodesAndSelf().Any(node => node is AssignmentExpressionSyntax or DeclarationExpressionSyntax or AnonymousFunctionExpressionSyntax
      || node is IdentifierNameSyntax name && (IsGiven(name) || semantics.GetSymbolInfo(name).Symbol is ILocalSymbol));

  /// <summary>Whether a name stands where it is given a value: assigned, stepped, or passed or taken by reference.</summary>
  private static bool IsGiven(IdentifierNameSyntax name) {
    SyntaxNode target = name.Parent is MemberAccessExpressionSyntax member && member.Name == name ? member : name;
    while (target.Parent is ParenthesizedExpressionSyntax or TupleExpressionSyntax or ArgumentSyntax { Parent: TupleExpressionSyntax })
      target = target.Parent;

    return target.Parent switch {
      AssignmentExpressionSyntax assignment => assignment.Left == target,
      ArgumentSyntax argument => !argument.RefKindKeyword.IsKind(SyntaxKind.None),
      PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax => target.Parent.Kind() is SyntaxKind.PreIncrementExpression or SyntaxKind.PreDecrementExpression
        or SyntaxKind.PostIncrementExpression or SyntaxKind.PostDecrementExpression or SyntaxKind.AddressOfExpression,
      RefExpressionSyntax => true,
      _ => false
    };
  }

  /// <summary>
  /// The statement that gives a field its first value: the field's initializer holds the value already, so
  /// it becomes a mark, the field given to itself, which <see cref="CheckStaticConstructors"/> takes out.
  /// </summary>
  private bool IsFirstValue(ExpressionSyntax expression, List<IrStmt> into) {
    if (expression is not AssignmentExpressionSyntax assignment || this._firstValues.Count == 0
        || model.GetSymbolInfo(assignment.Left).Symbol is not { } field || !this._firstValues.TryGetValue(field, out var first) || first.Assignment != assignment)
      return false;

    if (this._globals.TryGetValue(field, out var global))
      into.Add(new IrGlobalAssign(global, new IrGlobalRef(global)));

    return true;
  }

  /// <summary>The functions of the static constructors, and the initializer that calls them where they are several.</summary>
  private List<IrFunction> StaticConstructors() {
    var functions = new List<IrFunction>();
    foreach (var (file, semantics, constructor, symbol) in this._staticConstructors) {
      (path, model) = (file, semantics);
      try {
        if (constructor.DescendantNodes().FirstOrDefault(node => node is ThrowStatementSyntax or ThrowExpressionSyntax) is { } thrown)
          throw new UnsupportedException(thrown, "a static constructor that throws");

        var name = this.Unused(this.IsHost(symbol.ContainingType) && this._staticConstructors.Count == 1 ? "initialize" : $"{symbol.ContainingType.Name}_initialize");
        this._startedBy[name] = (file, constructor, symbol.ContainingType);
        functions.Add(this.Function(name, false, symbol, constructor, [], null, null, constructor.Body, constructor.ExpressionBody?.Expression));
        functions.AddRange(this.LiftedFunctions());
      } catch (UnsupportedException unsupported) {
        this.Report(unsupported);
      }
    }

    this._initializer = this._startedBy.Keys.FirstOrDefault();
    if (this._startedBy.Count < 2)
      return functions;

    this._initializer = this.Unused("initialize");
    functions.Add(new IrFunction(this._initializer, false, IrType.Void, [], [], new IrBlock([.. this._startedBy.Keys.Select(name => new IrExprStmt(new IrCall(name, IrType.Void, [])))])));
    return functions;
  }

  /// <summary>The functions of the static constructors, by their names, in the order they run.</summary>
  private readonly Dictionary<string, (string Path, ConstructorDeclarationSyntax Syntax, INamedTypeSymbol Type)> _startedBy = [];

  /// <summary>The initializer of the module, or <see langword="null"/> where no class has a static constructor.</summary>
  private string? _initializer;

  /// <summary>
  /// Refuses a static constructor that touches a static field of another class, directly or through what it
  /// calls, or uses a field before it gives it its first value, and an initializer that reads what the
  /// constructor of another class may have changed; then takes out the marks of the first values.
  /// </summary>
  private List<IrFunction> CheckStaticConstructors(string name, List<IrFunction> functions) {
    if (this._startedBy.Count == 0)
      return functions;

    var owners = this._globals.ToDictionary(pair => pair.Value.Name, pair => pair.Key.ContainingType);
    var bodies = functions.DistinctBy(function => function.Name).ToDictionary(function => function.Name);
    foreach (var (started, (file, syntax, type)) in this._startedBy) {
      path = file;
      if (this.Touched(name, functions, bodies[started].Body).FirstOrDefault(global => !SymbolEqualityComparer.Default.Equals(owners[global], type)) is { } foreign)
        this.Report(new UnsupportedException(syntax, $"a static constructor that reads or writes the static field {foreign} of another class"));

      var statements = bodies[started].Body.Statements;
      for (var index = 0; index < statements.Count; ++index)
        if (IsMark(statements[index]) && statements[index] is IrGlobalAssign { Global: var global } && this.Touched(name, functions, new IrBlock([.. statements.Take(index)])).Contains(global.Name))
          this.Report(new UnsupportedException(syntax, $"the array or string field {global.Name}, used before the static constructor gives it a value"));
    }

    var constructed = this._startedBy.Values.Select(started => started.Type).ToHashSet<ISymbol>(SymbolEqualityComparer.Default);
    foreach (var (global, file, value) in this._initialized)
      if (global.Initializer is not null && IrTree.Nodes(global.Initializer).OfType<IrGlobalRef>().Select(read => read.Global.Name)
            .FirstOrDefault(read => constructed.Contains(owners[read]) && !SymbolEqualityComparer.Default.Equals(owners[read], owners[global.Name])) is { } read) {
        path = file;
        this.Report(new UnsupportedException(value!, $"an initializer that reads the static field {read} of a class with a static constructor"));
      }

    return [.. functions.Select(function => this._startedBy.ContainsKey(function.Name)
      ? function with { Body = new IrBlock([.. function.Body.Statements.Where(statement => !IsMark(statement))]) }
      : function)];
  }

  /// <summary>Whether a statement gives a global to itself, which marks where a field gets its first value and does nothing.</summary>
  private static bool IsMark(IrStmt statement) => statement is IrGlobalAssign { Value: IrGlobalRef value } assignment && value.Global == assignment.Global;

  /// <summary>The names of the globals a block reads or writes, directly or through any function it may run.</summary>
  private HashSet<string> Touched(string name, IReadOnlyList<IrFunction> functions, IrBlock block) {
    var reached = this.Reached(functions, block);
    var direct = IrVerifier.GlobalsReached(new IrModule(name, [.. functions, reached[0]]));
    return [.. reached.SelectMany(function => direct[function.Name])];
  }

  /// <summary>
  /// The functions a block may run, a function without a name around the block first: of a virtual or an
  /// interface call every method of the slot, of a function value the function wherever it is called,
  /// unless <paramref name="runsValues"/> says that none is.
  /// </summary>
  private List<IrFunction> Reached(IReadOnlyList<IrFunction> functions, IrBlock block, bool runsValues = true) {
    var bodies = functions.DistinctBy(function => function.Name).ToDictionary(function => function.Name);
    var methods = this._types.OfType<IrClassType>().SelectMany(type => type.Methods).ToList();
    var slots = new Dictionary<string, List<string>>();
    var seen = new HashSet<string>();
    var reached = new List<IrFunction> { new("", false, IrType.Void, [], [], block) };
    for (var index = 0; index < reached.Count; ++index)
      foreach (var called in IrTree.Nodes(reached[index].Body).SelectMany(node => node switch {
        IrCall call => [call.Function],
        IrNew creation => [creation.Constructor.Function],
        IrMethodCall call => Selected(call.Method, call.Kind),
        IrFunctionRef value when runsValues => [value.Function],
        IrBoundMethod bound when runsValues => Selected(bound.Method, bound.Kind),
        _ => []
      }).Concat(Disposed(reached[index].Body).SelectMany(dispose => Selected(dispose, IrMethodCallKind.Interface))))
        if (bodies.TryGetValue(called, out var function) && seen.Add(called))
          reached.Add(function);

    return reached;

    IEnumerable<string> Selected(IrMethod named, IrMethodCallKind kind) {
      if (kind is IrMethodCallKind.Direct or IrMethodCallKind.Base)
        return [named.Function];

      if (!slots.TryGetValue(named.Function, out var slot))
        slots[named.Function] = slot = [.. Slot(methods, named.Function, kind).Select(method => method.Function)];

      return slot;
    }
  }

  /// <summary>
  /// The methods a call that names a method may run: for a virtual call that one and its overrides, for a
  /// call of an interface its implementations and every method that shares a slot with one, since a class
  /// may override the method of a base class that a class between them implements the interface with.
  /// </summary>
  private static IEnumerable<IrMethod> Slot(List<IrMethod> methods, string named, IrMethodCallKind kind) {
    if (kind == IrMethodCallKind.Virtual)
      return methods.Where(method => Replaces(method, named));

    var roots = methods.Where(method => method.Implements.Any(member => member.Function == named)).Select(method => method.Root.Function).ToHashSet();
    return methods.Where(method => roots.Contains(method.Root.Function));
  }

  /// <summary>Whether a method is the one named or an override of it, at any depth.</summary>
  private static bool Replaces(IrMethod method, string named)
    => method.Function == named || method.Overrides is { } overridden && Replaces(overridden, named);

  /// <summary>The <c>Dispose</c> of every scope of a resource in a block: a statement runs it, no expression calls it.</summary>
  private static IEnumerable<IrMethod> Disposed(IrBlock block) => IrClosures.Within(block).OfType<IrUsing>().Select(scope => scope.Dispose);

}
