using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>ref</c>, <c>out</c> and <c>in</c> parameters of the methods of the static class (#1997 step 2, ADR 0013):
/// a parameter passed by reference is an <see cref="IrLocal"/> of that <see cref="IrLocal.Mode"/>, read with
/// <see cref="IrRefLoad"/> and written with <see cref="IrRefStore"/>, and its argument is the
/// <see cref="IrRef"/> of the place the caller names - a variable, an element of an array or a list, a
/// field, a static field or a parameter passed by reference, which is passed on as itself. The private and
/// internal methods of a class that take one are functions of the module (#3702); those of its other methods
/// and of constructors are #2150, those of native calls #2151.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The mode of a variable for how C# passes a parameter; <c>ref readonly</c> is <c>in</c>.</summary>
  private static IrLocalMode ModeOf(RefKind kind) => kind switch {
    RefKind.Ref => IrLocalMode.Ref,
    RefKind.Out => IrLocalMode.Out,
    RefKind.In or RefKind.RefReadOnlyParameter => IrLocalMode.In,
    _ => IrLocalMode.Value
  };

  /// <summary>
  /// Whether the modifiers of a parameter only say how it is passed - <c>ref</c>, <c>out</c>, <c>in</c>,
  /// <c>ref readonly</c> - on a method of a static class, a local function or a method that is a function of the module, which take such
  /// parameters. A struct
  /// passed by reference is still refused: a write of its field through the reference has no form yet.
  /// </summary>
  private bool TakesByReference(IMethodSymbol method, IrLocal? receiver, ParameterSyntax parameter, IParameterSymbol symbol)
    => (this._loose.ContainsKey(method) || receiver is null && (method.MethodKind == MethodKind.Ordinary && (this.IsOwn(method) || this._cursors.ContainsKey(method.ContainingType)) || this._lifted.ContainsKey(method)))
      && symbol.Type is not { TypeKind: TypeKind.Struct, SpecialType: SpecialType.None }
      && parameter.Modifiers.All(modifier => modifier.Kind() is SyntaxKind.RefKeyword or SyntaxKind.OutKeyword or SyntaxKind.InKeyword or SyntaxKind.ReadOnlyKeyword);

  /// <summary>
  /// The argument of a call of a method of the static class: the value for a parameter passed by value,
  /// and for one passed by reference the reference to the place the argument names. An <c>out var</c>
  /// declares its variable at the start of the function; <c>out _</c> passes a variable of its own. A
  /// value that is no place may only be passed <c>in</c>, where the call reads a variable of its own.
  /// </summary>
  private IrExpr Argument(ArgumentSyntax argument, IParameterSymbol parameter) {
    var mode = ModeOf(parameter.RefKind);
    if (mode == IrLocalMode.Value)
      return this.Value(argument.Expression);

    if (argument.Expression is DeclarationExpressionSyntax || model.GetSymbolInfo(argument.Expression).Symbol is IDiscardSymbol)
      return new IrRef(new IrLocalRef(this.Declared(argument.Expression, parameter)));

    var place = this.Value(argument.Expression);
    if (IrReferences.IsPlace(place))
      return new IrRef(place);

    return mode == IrLocalMode.In ? place : throw new UnsupportedException(argument, $"a {parameter.RefKind.ToString().ToLowerInvariant()} argument that names no variable, element or field");
  }

  /// <summary>The variable an <c>out var x</c>, an <c>out T x</c> or a discard declares, declared at the start of the function.</summary>
  private IrLocal Declared(ExpressionSyntax expression, IParameterSymbol parameter) {
    var declared = expression is DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax designation }
      ? model.GetDeclaredSymbol(designation) as ILocalSymbol
      : null;
    var local = this.Local(declared?.Name ?? $"$t{this._localBase + this._locals.Count}", this.Map(parameter.Type, expression));
    this._bound.Add(local);
    if (declared is not null)
      this._variables[declared] = local;

    return local;
  }

}
