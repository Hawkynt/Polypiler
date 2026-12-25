using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>System.ArgumentNullException</c> (#2957) where the source throws it: <c>ThrowIfNull</c> and
/// <c>throw new ArgumentNullException(…)</c>. The module declares the class, derived from
/// <c>ArgumentException</c>, and each throw hands it the message .NET words. Methods of .NET throw the
/// class where the IR traps with a null reference, which a handler of the declared class would miss:
/// the source may therefore not name it anywhere else.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The constructor of the declared class, which takes the message; <see langword="null"/> before the first throw.</summary>
  private (IrClassType Type, IrConstructor Creator)? _nullArgument;

  /// <summary>Whether a type is the <c>ArgumentNullException</c> of .NET.</summary>
  private static bool IsNullArgument(ITypeSymbol? type)
    => type is { Name: "ArgumentNullException", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } };

  /// <summary>A new exception for an argument that is <c>null</c>, with the message of .NET.</summary>
  private IrNew NullArgument(INamedTypeSymbol type, string? parameter)
    => this.NullArgumentSaying(type, new IrStrConst(string.IsNullOrEmpty(parameter) ? "Value cannot be null." : $"Value cannot be null. (Parameter '{parameter}')"));

  /// <summary>A new object of the declared class with a message.</summary>
  private IrNew NullArgumentSaying(INamedTypeSymbol type, IrExpr text) {
    if (this._nullArgument is not { } known) {
      var declared = this.Declare(type, IrExceptionClass.ArgumentException);
      var message = new IrLocal("message", IrType.String);
      var creator = this.ExceptionConstructor(declared, $"{type.Name}.ctor", IrExceptionClass.ArgumentException, [message], [new IrLocalRef(message)]);
      this.DefineConstructors(declared, [creator]);
      this._nullArgument = known = (declared, creator);
    }

    return new IrNew(IrType.Object(known.Type), known.Creator, [text]);
  }

  /// <summary>What a throw throws: a new <c>ArgumentNullException</c>, or the value of any other expression.</summary>
  private IrExpr Thrown(ExpressionSyntax expression) {
    if (expression is not ObjectCreationExpressionSyntax creation || model.GetSymbolInfo(creation).Symbol is not IMethodSymbol constructor || !IsNullArgument(constructor.ContainingType))
      return this.Value(expression);

    if (creation.Initializer is not null)
      throw new UnsupportedException(creation, "an object initializer of an exception");

    return constructor.Parameters switch {
      [] => this.NullArgument(constructor.ContainingType, null),
      [{ Name: "paramName" }, ..] => this.NullArgumentSaying(constructor.ContainingType, this.NamedParameter(constructor, creation.ArgumentList!.Arguments)[0]),
      _ => throw new UnsupportedException(creation, $"the constructor {constructor.ContainingType.Name}({string.Join(", ", constructor.Parameters.Select(parameter => parameter.Name))})")
    };
  }

  /// <summary>The name of a parameter an exception is given, which has to be a constant.</summary>
  private string? ParameterName(ArgumentSyntax argument)
    => model.GetConstantValue(argument.Expression) is { HasValue: true, Value: var name } ? (string?)name : throw new UnsupportedException(argument, "a parameter name that is no constant");

  /// <summary>Lowers <c>ArgumentNullException.ThrowIfNull</c>; <see langword="false"/> for any other call.</summary>
  private bool NullGuard(InvocationExpressionSyntax invocation, List<IrStmt> into) {
    if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol { Name: "ThrowIfNull" } method || !IsNullArgument(method.ContainingType))
      return false;

    RefuseGuardForms(invocation, method);
    var arguments = invocation.ArgumentList.Arguments;
    var guarded = arguments[0].Expression;
    while (guarded is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression })
      guarded = guarded is ParenthesizedExpressionSyntax parenthesized ? parenthesized.Expression : ((PostfixUnaryExpressionSyntax)guarded).Operand;

    // Without a name the compiler passes the text of the argument, without parentheses around it and without a '!' behind it.
    var name = arguments.Count > 1 ? this.ParameterName(arguments[1]) : guarded.ToString();
    var type = model.GetTypeInfo(guarded).Type;
    if (type is null or IPointerTypeSymbol || model.GetConstantValue(guarded) is { HasValue: true, Value: null })
      throw new UnsupportedException(invocation, $"ArgumentNullException.ThrowIfNull on {type?.ToDisplayString() ?? "an expression without a type"}");

    if (IsDelegate(type)) {
      into.Add(this.NullCheck(this.NullComparison(guarded), method, name));
      return true;
    }

    var value = this.Read(guarded);
    if (value.Type.IsObject)
      into.Add(this.NullCheck(new IrReferenceEquals(value, new IrNull(value.Type)), method, name));
    else if (value is IrConstRef)
      return true; // a table of the module is never null
    else if (value.Type.IsNullable || value.Type.IsOptional)
      into.Add(this.NullCheck(Absent(value), method, name));
    else if (!type.IsValueType)
      throw new UnsupportedException(invocation, $"ArgumentNullException.ThrowIfNull on {value.Type}");
    else if (!IrPurity.IsPure(value))
      // A number or a struct is never null: what is left of the guard is what evaluating the value does.
      into.Add(new IrExprStmt(value));

    return true;
  }

  private IrIf NullCheck(IrExpr absent, IMethodSymbol guard, string? name)
    => new(absent, new IrBlock([new IrThrow(this.NullArgument(guard.ContainingType, name))]), null);

}
