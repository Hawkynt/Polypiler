using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The constructors of <c>ArgumentException</c>, <c>ArgumentOutOfRangeException</c> and
/// <c>ArgumentNullException</c> that name a parameter (#3039). The library classes of the IR know a
/// message alone, so the parameter, and the value it had, become part of it, as .NET words them.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The constructor of a library class a constructor of .NET is, and what it is given.</summary>
  private (IrConstructor Creator, List<IrExpr> Arguments) LibraryCreation(IrClassType library, IMethodSymbol constructor, IReadOnlyList<ArgumentSyntax> arguments, SyntaxNode node) {
    if (constructor.Parameters.All(parameter => parameter.Name != "paramName"))
      return (this.LibraryConstructor(library, constructor, node), this.ByValue(constructor, arguments, node));

    var given = this.NamedParameter(constructor, arguments);
    return (IrExceptionClass.Constructor(library, given.Count), given);
  }

  /// <summary>The message of an exception that names a parameter, and the inner exception where the constructor takes one.</summary>
  private List<IrExpr> NamedParameter(IMethodSymbol constructor, IReadOnlyList<ArgumentSyntax> arguments) {
    var written = arguments.Select((argument, index) => (Name: argument.NameColon?.Name.Identifier.ValueText ?? constructor.Parameters[index].Name, Argument: argument)).ToList();
    var name = this.ParameterName(Given("paramName")!);
    List<IrExpr> pieces = [this.MessageOf(constructor.ContainingType, Given("message"))];
    if (!string.IsNullOrEmpty(name))
      pieces.Add(new IrStrConst($" (Parameter '{name}')"));

    // .NET breaks the line as the platform does; a translation gives the same text everywhere.
    if (Given("actualValue") is { Expression: var actual } && model.GetConstantValue(actual) is not { HasValue: true, Value: null })
      pieces.AddRange([new IrStrConst("\nActual value was "), this.ActualValue(actual), new IrStrConst(".")]);

    List<IrExpr> given = [Concatenated(Joined(pieces))];
    if (Given("innerException") is { } inner)
      given.Add(this.Value(inner.Expression));

    // The message runs first here; an argument written before it runs after it, which nothing sees where none has an effect.
    var moved = Computed(written.TakeWhile(part => part.Name != "message"));
    if (moved.Count > 0 && Computed(written.Where(part => part.Name == "message")) is [var message] && moved.Append(message).Any(part => this.EffectsOf(part) is { Any: true } or { Variables.Count: > 0 }))
      throw new UnsupportedException(message, "a message of an exception that is computed after another argument");

    return given;

    ArgumentSyntax? Given(string parameter) => written.FirstOrDefault(part => part.Name == parameter).Argument;

    List<ExpressionSyntax> Computed(IEnumerable<(string Name, ArgumentSyntax Argument)> parts)
      => [.. parts.Select(part => part.Argument.Expression).Where(expression => !model.GetConstantValue(expression).HasValue)];
  }

  /// <summary>The message a constructor is given, or the text of its class in place of one that is left out or <c>null</c>.</summary>
  private IrExpr MessageOf(INamedTypeSymbol type, ArgumentSyntax? message) {
    if (message is null || model.GetConstantValue(message.Expression) is { HasValue: true, Value: null })
      return new IrStrConst(type.Name switch {
        "ArgumentException" => "Value does not fall within the expected range.",
        "ArgumentNullException" => "Value cannot be null.",
        _ => "Specified argument was out of the range of valid values."
      });

    return model.Inner.GetTypeInfo(message.Expression).Nullability.FlowState == NullableFlowState.MaybeNull
      ? throw new UnsupportedException(message, "a message of an exception that may be null")
      : this.Value(message.Expression);
  }

  /// <summary>The value an argument had, as text; a conversion to <c>object</c> that is written out changes nothing of it.</summary>
  private IrExpr ActualValue(ExpressionSyntax value) {
    while (value is ParenthesizedExpressionSyntax or CastExpressionSyntax && (value is ParenthesizedExpressionSyntax || model.GetTypeInfo(value).Type?.SpecialType == SpecialType.System_Object))
      value = value is ParenthesizedExpressionSyntax parenthesized ? parenthesized.Expression : ((CastExpressionSyntax)value).Expression;

    return this.Piece(value, model.GetTypeInfo(value).Type);
  }

  /// <summary>The parts of a text with each run of constants joined, so that a constant text stays one constant.</summary>
  private static List<IrExpr> Joined(List<IrExpr> pieces) {
    var joined = new List<IrExpr>();
    foreach (var piece in pieces.SelectMany(piece => piece is IrIntrinsic { Op: IrIntrinsicOp.StrConcat } inner ? inner.Arguments : [piece]))
      if (piece is IrStrConst next && joined is [.., IrStrConst last])
        joined[^1] = new IrStrConst(last.Value + next.Value);
      else
        joined.Add(piece);

    return joined;
  }

}
