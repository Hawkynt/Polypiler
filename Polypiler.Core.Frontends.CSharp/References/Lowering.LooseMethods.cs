using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Methods of a class that take a parameter by reference and that the source calls itself (#3702, #4471). A method of
/// the IR takes none (#2150), a function of the module does: such a method is the function <c>Cpu_Step</c>, which takes
/// the object first. What it uses of its class is internal, as the function stands outside of it. No other module
/// sees the function, so a public method that nothing in the source calls has no form.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The methods of classes that are functions of the module, by the names they have there.</summary>
  private readonly Dictionary<IMethodSymbol, string> _loose = new(SymbolEqualityComparer.Default);

  /// <summary>The methods with a parameter by reference that a member other than themselves calls.</summary>
  private readonly HashSet<IMethodSymbol> _called = new(SymbolEqualityComparer.Default);

  /// <summary>Those of them that are called on another object than <c>this</c>, which may be <see langword="null"/>.</summary>
  private readonly HashSet<IMethodSymbol> _calledOnObjects = new(SymbolEqualityComparer.Default);

  /// <summary>Whether a method another module could call is a function of this one, which <see cref="CSharpFrontend.MethodByReference"/> records.</summary>
  private bool _hidesMethod;

  /// <summary>Whether a method of a class takes a parameter by reference and a call reaches that very method.</summary>
  private static bool MayBeLoose(IMethodSymbol method) => method is {
    MethodKind: MethodKind.Ordinary, IsVirtual: false, IsAbstract: false, IsOverride: false, IsGenericMethod: false,
    ContainingType: { TypeKind: TypeKind.Class, IsStatic: false, IsGenericType: false }
  } && method.Parameters.Any(parameter => parameter.RefKind != RefKind.None);

  /// <summary>Whether such a method is a function of the module: nothing outside of the module sees it, or the source calls it and no interface does.</summary>
  private bool IsLoose(IMethodSymbol method)
    => MayBeLoose(method) && (IsOfModule(method) || !IsOfInterface(method) && (IsHidden(method) || this._called.Contains(method)));

  /// <summary>Whether a type around a method keeps other modules from seeing it.</summary>
  private static bool IsHidden(IMethodSymbol method) => Enclosing(method).Any(IsOfModule);

  /// <summary>Whether a method implements a member of an interface of its class, which calls it without naming it.</summary>
  private static bool IsOfInterface(IMethodSymbol method)
    => method.ContainingType.AllInterfaces.SelectMany(type => type.GetMembers()).Any(member => SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(member), method));

  /// <summary>Finds the calls of the methods with a parameter by reference.</summary>
  private void FindReferenceCalls(BoundModel semantics, SyntaxNode root) {
    foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>()) {
      if (semantics.GetSymbolInfo(call).Symbol is not IMethodSymbol { OriginalDefinition: var method } || !MayBeLoose(method))
        continue;

      if (!SymbolEqualityComparer.Default.Equals(call.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { } around ? semantics.GetDeclaredSymbol(around) : null, method))
        this._called.Add(method);

      if (!method.IsStatic && !IsOnThis(call))
        this._calledOnObjects.Add(method);
    }
  }

  /// <summary>Whether a call names no object but the one the calling method runs on.</summary>
  private static bool IsOnThis(InvocationExpressionSyntax call) => call.Expression is IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax or BaseExpressionSyntax };

  /// <summary>Whether nothing outside of the module sees a symbol for how it is declared itself.</summary>
  private static bool IsOfModule(ISymbol symbol) => symbol.DeclaredAccessibility is Accessibility.Private or Accessibility.Internal;

  /// <summary>Names the function a method of a class becomes and notes its body.</summary>
  private void Loose(MethodDeclarationSyntax member, IMethodSymbol method, IrClassType owner) {
    this._loose[method] = this.Unused($"{owner.Name}_{method.Name}");
    this._hidesMethod |= !IsOfModule(method) && !IsHidden(method);
    var receiver = method.IsStatic ? null : new IrLocal(FreeName(member, char.ToLowerInvariant(owner.Name[0]) + owner.Name[1..]), IrType.Object(owner));
    this.Body(owner, () => {
      var function = this.Function(this._loose[method], false, method, member, member.ParameterList.Parameters, receiver, null, member.Body, member.ExpressionBody?.Expression);
      return receiver is not null && this._calledOnObjects.Contains(method) ? TrappingForNull(function, receiver) : function;
    });
  }

  /// <summary>
  /// A call of such a method, or <see langword="null"/> for any other: the object is the first argument, evaluated in
  /// front of the others as C# does.
  /// </summary>
  private IrCall? LooseCall(InvocationExpressionSyntax invocation, IMethodSymbol method, IrType type) {
    if (!this._loose.TryGetValue(method, out var name))
      return null;

    IrExpr[] target = method.IsStatic ? [] : [this.Owner(IsOnThis(invocation) && invocation.Expression is MemberAccessExpressionSyntax own ? own.Name : invocation.Expression, invocation)];
    return new IrCall(name, type, [.. target, .. this.Arguments(method, invocation.ArgumentList.Arguments, invocation)]);
  }

  /// <summary>
  /// Whether <c>base.M(…)</c> stands in such a method, whose function has no base class: it calls a method that is
  /// not virtual directly, and one that is could only reach the override, so it is refused.
  /// </summary>
  private bool IsDirectInLoose(ExpressionSyntax access, IrMethod method) => this._loose.ContainsValue(this._function)
    && (!method.IsVirtual ? true : throw new UnsupportedException(access, $"a call of the virtual base.{method.Name} in a method that takes a parameter by reference"));

  /// <summary>Notes what the functions made of the methods of a class use of it, down to the types nothing but a <c>var</c> names.</summary>
  private void ShareWithLoose(BoundModel semantics, MethodDeclarationSyntax member) {
    if (semantics.GetDeclaredSymbol(member) is not { } method || !this.IsLoose(method))
      return;

    this.Share(method);
    foreach (var node in member.DescendantNodes().OfType<ExpressionSyntax>()) {
      if (semantics.GetSymbolInfo(node).Symbol is { Kind: SymbolKind.Field or SymbolKind.Property or SymbolKind.Method } used)
        this.Share(used);

      for (var type = semantics.GetTypeInfo(node).Type; type is not null; type = type.ContainingType)
        this.ShareType(type);
    }
  }

}
