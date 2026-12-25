using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Local functions that take or return a span or take a parameter by reference (#3101). A function type has
/// neither, so no variable can hold their closure: each is a private function of the module, named after the
/// method around it, which C# output writes as a local function again. It uses nothing of the function
/// around it; a local function it calls that is declared outside it is such a function too.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The local functions that are functions of the module, by the names they have there.</summary>
  private readonly Dictionary<IMethodSymbol, string> _lifted = new(SymbolEqualityComparer.Default);

  /// <summary>The functions of the module made of local functions, with the function each stands in.</summary>
  private readonly List<IrScopeFunction> _scopeFunctions = [];

  /// <summary>The local functions named and not lowered yet: the function being lowered has to end first.</summary>
  private readonly Queue<(string Path, BoundModel Model, LocalFunctionStatementSyntax Syntax, IMethodSymbol Symbol)> _toLift = [];

  /// <summary>The name in the IR of the function being lowered.</summary>
  private string _function = "";

  /// <summary>Whether a signature has something no function type has: a view, or a parameter passed by reference.</summary>
  private bool HasNoFunctionType(LocalFunctionStatementSyntax function, IMethodSymbol symbol)
    => symbol.Parameters.Any(parameter => parameter.RefKind != RefKind.None || this.Map(parameter.Type, function).IsView) || this.Map(symbol.ReturnType, function).IsView;

  /// <summary>
  /// Whether a local function is a function of the module, which is then named and noted: its signature asks
  /// for it, or one that is such a function names it. One that uses a variable of the function around it, or
  /// stands in something generic, is refused.
  /// </summary>
  private bool IsLifted(LocalFunctionStatementSyntax function, IMethodSymbol symbol) {
    if (this._lifted.ContainsKey(symbol))
      return true;
    if (!this.IsLifted(function, symbol, []))
      return false;

    if (Enclosing(symbol).Any(around => around is IMethodSymbol { IsGenericMethod: true } or INamedTypeSymbol { IsGenericType: true }))
      throw new UnsupportedException(function, "a local function with a span or a ref parameter in something generic");

    var used = function.DescendantNodes().OfType<ExpressionSyntax>().Select(node => (Node: node, Name: this.OuterName(node, function))).FirstOrDefault(use => use.Name is not null);
    if (used.Name is not null)
      throw new UnsupportedException(used.Node, $"a local function with a span or a ref parameter that uses {used.Name} of the function around it");

    // A member of a class is named Class.Member in the IR.
    this._lifted[symbol] = this.Unused($"{this._function.Replace('.', '_')}_{symbol.Name}");
    this._scopeFunctions.Add(new(this._function, this._lifted[symbol], IrCaptureClass.Static, true));
    this._toLift.Enqueue((path, model, function, symbol));
    return true;
  }

  /// <summary>The members around a symbol, from the inside out.</summary>
  private static IEnumerable<ISymbol> Enclosing(ISymbol symbol) {
    for (var around = symbol.ContainingSymbol; around is not (null or INamespaceSymbol); around = around.ContainingSymbol)
      yield return around;
  }

  /// <summary>Whether the signature of a local function, or of one that names it from outside its own body, has no function type.</summary>
  private bool IsLifted(LocalFunctionStatementSyntax function, IMethodSymbol symbol, HashSet<SyntaxNode> open) {
    if (this.HasNoFunctionType(function, symbol))
      return true;
    if (!open.Add(function))
      return false;

    // A local function is in scope in the block it is declared in.
    return function.Parent!.DescendantNodes().OfType<IdentifierNameSyntax>()
      .Where(name => name.Identifier.ValueText == symbol.Name && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, symbol))
      .SelectMany(name => name.Ancestors().TakeWhile(node => node != function.Parent).OfType<LocalFunctionStatementSyntax>())
      .Where(caller => caller != function)
      .Any(caller => this.IsLifted(caller, model.GetDeclaredSymbol(caller)!, open));
  }

  /// <summary>
  /// What an expression in a local function names that belongs to the function around it - a variable, or the
  /// object of a method - or <see langword="null"/>. A constant is folded, and so is <c>nameof</c>.
  /// </summary>
  private string? OuterName(ExpressionSyntax expression, LocalFunctionStatementSyntax function) {
    if (expression is ThisExpressionSyntax or BaseExpressionSyntax)
      return "'this'";
    // The name of a named argument is one of the method called.
    if (expression is not IdentifierNameSyntax { Parent: not NameColonSyntax } || model.GetSymbolInfo(expression).Symbol is not { } symbol || expression.Ancestors().OfType<InvocationExpressionSyntax>().Any(call => model.GetConstantValue(call).HasValue))
      return null;

    return symbol switch {
      ILocalSymbol { IsConst: false } or IParameterSymbol when !symbol.DeclaringSyntaxReferences.Any(declared => function.Span.Contains(declared.Span)) => $"'{symbol.Name}'",
      IFieldSymbol or IPropertySymbol or IMethodSymbol { MethodKind: not MethodKind.LocalFunction } when !symbol.IsStatic && IsOfThis(expression) => "'this'",
      _ => null
    };

    // A member named without an object, other than one an initializer sets.
    static bool IsOfThis(ExpressionSyntax name) => name.Parent switch {
      MemberAccessExpressionSyntax access => access.Expression == name,
      AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } assignment => assignment.Left != name,
      _ => true
    };
  }

  /// <summary>Lowers the local functions noted since the last time, and those within them, each reported where it is refused.</summary>
  private List<IrFunction> LiftedFunctions() {
    var (file, semantics) = (path, model);
    var functions = new List<IrFunction>();
    while (this._toLift.TryDequeue(out var next)) {
      (path, model) = (next.Path, next.Model);
      try {
        var function = this.Function(this._lifted[next.Symbol], false, next.Symbol, next.Syntax, next.Syntax.ParameterList.Parameters, null, null, next.Syntax.Body, next.Syntax.ExpressionBody?.Expression);
        RefuseDangling(function, next.Syntax);
        functions.Add(function);
      } catch (UnsupportedException unsupported) {
        this.Report(unsupported);
      }
    }

    (path, model) = (file, semantics);
    return functions;
  }

  /// <summary>The functions of the module that stand in another, those left out that something uses as a value.</summary>
  private List<IrScopeFunction> ScopeFunctions(IEnumerable<IrFunction> functions) {
    var values = functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrFunctionRef>().Select(value => value.Function).ToHashSet();
    return [.. this._scopeFunctions.Where(function => !values.Contains(function.Name))];
  }

}
