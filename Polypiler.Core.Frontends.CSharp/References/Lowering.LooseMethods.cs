using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Methods of a class that take a parameter by reference and that no other module can call (#3702). A method of the
/// IR takes none (#2150), a function of the module does: such a method is the function <c>Cpu_Step</c>, which takes
/// the object first. What it uses of its class is internal, as the function stands outside of it.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The methods of classes that are functions of the module, by the names they have there.</summary>
  private readonly Dictionary<IMethodSymbol, string> _loose = new(SymbolEqualityComparer.Default);

  /// <summary>Whether a method takes a parameter by reference and is seen by its own module alone, which calls that very method.</summary>
  private static bool IsLoose(IMethodSymbol method) => method is {
    MethodKind: MethodKind.Ordinary, IsVirtual: false, IsAbstract: false, IsOverride: false, IsGenericMethod: false,
    ContainingType: { TypeKind: TypeKind.Class, IsStatic: false, IsGenericType: false }
  } && method.Parameters.Any(parameter => parameter.RefKind != RefKind.None) && (IsOfModule(method) || method.ContainingType.AllInterfaces.IsEmpty && Enclosing(method).Any(IsOfModule));

  /// <summary>Whether nothing outside of the module sees a symbol for how it is declared itself.</summary>
  private static bool IsOfModule(ISymbol symbol) => symbol.DeclaredAccessibility is Accessibility.Private or Accessibility.Internal;

  /// <summary>Names the function a method of a class becomes and notes its body.</summary>
  private void Loose(MethodDeclarationSyntax member, IMethodSymbol method, IrClassType owner) {
    this._loose[method] = this.Unused($"{owner.Name}_{method.Name}");
    var receiver = method.IsStatic ? null : new IrLocal(FreeName(member, char.ToLowerInvariant(owner.Name[0]) + owner.Name[1..]), IrType.Object(owner));
    this.Body(owner, () => this.Function(this._loose[method], false, method, member, member.ParameterList.Parameters, receiver, null, member.Body, member.ExpressionBody?.Expression));
  }

  /// <summary>
  /// A call of such a method, or <see langword="null"/> for any other. C# finds a missing object at the call and the
  /// function only where it uses it, so the object has to be the one the calling method runs on.
  /// </summary>
  private IrCall? LooseCall(InvocationExpressionSyntax invocation, IMethodSymbol method, IrType type) {
    if (!this._loose.TryGetValue(method, out var name))
      return null;

    var arguments = this.Arguments(method, invocation.ArgumentList.Arguments, invocation);
    if (method.IsStatic)
      return new IrCall(name, type, arguments);

    return invocation.Expression is IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax or BaseExpressionSyntax } && this._receiver is { } receiver
      ? new IrCall(name, type, [new IrLocalRef(receiver), .. arguments])
      : throw new UnsupportedException(invocation, $"a call on another object than this of {method.Name}, which takes a parameter by reference");
  }

  /// <summary>
  /// Whether <c>base.M(…)</c> stands in such a method, whose function has no base class: it calls a method that is
  /// not virtual directly, and one that is could only reach the override, so it is refused.
  /// </summary>
  private bool IsDirectInLoose(ExpressionSyntax access, IrMethod method) => this._loose.ContainsValue(this._function)
    && (!method.IsVirtual ? true : throw new UnsupportedException(access, $"a call of the virtual base.{method.Name} in a method that takes a parameter by reference"));

  /// <summary>Notes what the functions made of the methods of a class use of it, down to the types nothing but a <c>var</c> names.</summary>
  private void ShareWithLoose(BoundModel semantics, MethodDeclarationSyntax member) {
    if (semantics.GetDeclaredSymbol(member) is not { } method || !IsLoose(method))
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
