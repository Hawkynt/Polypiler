using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The arguments of a call of something the source declares (#2893): a call of the IR passes one per
/// parameter, in parameter order, so a named argument goes to the parameter of its name and one left out
/// is the constant its declaration gives it. A <c>params</c> array (#4113) is a parameter like any other, and the
/// arguments a call lists for it are a new array.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>
  /// The arguments of a call in parameter order. The parameters are those of the method the compiler
  /// bound: the default is the one of the receiver's static type, not of the override that runs. The
  /// arguments run in the order written, so names that move an effect past another are refused.
  /// </summary>
  private List<IrExpr> Arguments(IMethodSymbol method, IReadOnlyList<ArgumentSyntax> arguments, SyntaxNode node) {
    var values = new IrExpr?[method.Parameters.Length];
    var handed = new List<(IParameterSymbol Parameter, Cursor Cursor, ExpressionSyntax Named)>();
    var written = new List<(int Position, IrExpr Value)>();
    var walked = new Dictionary<int, List<IrExpr>>();
    var single = this.IsExpanded(method, arguments) ? method.Parameters.Length - 1 : arguments.Count;
    for (var index = 0; index < arguments.Count; ++index) {
      if (index >= single) {
        written.Add((single, values[single] = this.ListedArguments(method.Parameters[single], arguments.Skip(single), node)));
        break;
      }

      var position = arguments[index].NameColon is { Name.Identifier.ValueText: var name } ? method.Parameters.First(parameter => parameter.Name == name).Ordinal : index;
      if (this.HandedCursor(method.Parameters[position]) is { } cursor) {
        handed.Add((method.Parameters[position], cursor, arguments[index].Expression));
        continue;
      }

      if (this.IsWalked(method.Parameters[position])) {
        written.AddRange((walked[position] = this.WalkedArguments(arguments[index].Expression, method.Parameters[position])).Select(value => (position, value)));
        continue;
      }

      written.Add((position, values[position] = this.Argument(arguments[index], method.Parameters[position])));
    }

    // A constant is the same wherever it is evaluated; variables are as long as nothing else runs between them.
    var moving = written.Where(argument => argument.Value is not (IrConst or IrStrConst or IrNull or IrNone)).ToList();
    if (moving.Zip(moving.Skip(1)).Any(pair => pair.First.Position > pair.Second.Position) && !moving.All(argument => Simple(argument.Value)))
      throw new UnsupportedException(node, "named arguments with effects in an order other than that of the parameters");

    // C# passes where a cursor is, so its fields are read behind the other arguments.
    this.RefuseSecondNames(handed, arguments);
    return [
      .. values.Select((value, index) => (Value: value, Parameter: method.Parameters[index])).Where(entry => this.HandedCursor(entry.Parameter) is null)
        .SelectMany(entry => walked.GetValueOrDefault(entry.Parameter.Ordinal) ?? [entry.Value ?? this.LeftOut(entry.Parameter, node)]),
      .. handed.OrderBy(entry => entry.Parameter.Ordinal).SelectMany(entry => this.HandedArguments(entry.Cursor, entry.Parameter, entry.Named))
    ];
  }

  /// <summary>The arguments of a call that passes by value only, such as one through a delegate or of a method of an object.</summary>
  private List<IrExpr> ByValue(IMethodSymbol method, IReadOnlyList<ArgumentSyntax> arguments, SyntaxNode node)
    => arguments.Any(argument => argument.RefKindKeyword.RawKind != 0)
      ? throw new UnsupportedException(node, "a ref argument")
      : this.Arguments(method, arguments, node);

  /// <summary>The value of a parameter the call has no argument for.</summary>
  private IrExpr LeftOut(IParameterSymbol parameter, SyntaxNode node)
    => parameter.IsParams ? this.ListedArguments(parameter, [], node) : this.DefaultOf(parameter, node);

  /// <summary>Whether a parameter is a <c>params</c> array, which is passed as any other array.</summary>
  private static bool IsListed(IParameterSymbol parameter) => parameter is { IsParams: true, Type: IArrayTypeSymbol };

  /// <summary>Whether a call lists the elements of a <c>params</c> parameter one by one, and does not pass the array.</summary>
  private bool IsExpanded(IMethodSymbol method, IReadOnlyList<ArgumentSyntax> arguments)
    => method.Parameters is [.., { IsParams: true } listed] && arguments.Count >= method.Parameters.Length && arguments[method.Parameters.Length - 1] is { NameColon: null } first
      && (arguments.Count > method.Parameters.Length || !SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(first.Expression).ConvertedType, listed.Type));

  /// <summary>The array of the arguments a call lists for a <c>params</c> parameter.</summary>
  private IrIntrinsic ListedArguments(IParameterSymbol parameter, IEnumerable<ArgumentSyntax> arguments, SyntaxNode node) {
    if (!IsListed(parameter) || this.Map(parameter.Type, node) is not { IsArray: true } type)
      throw new UnsupportedException(node, $"a params parameter of the type {parameter.Type.ToDisplayString()}");

    return new(IrIntrinsicOp.ArrayOf, type, [.. arguments.Select(argument => InArray(this.Converted(this.Value(argument.Expression), type.Element!), type.Element!))]);
  }

  /// <summary>
  /// The constant a declaration gives a parameter, as one of the parameter's type, or the empty view of a
  /// span or a memory, whose one default is <c>default</c>. An attribute is
  /// refused: with <c>[CallerLineNumber]</c> and its like the compiler passes something else, and
  /// <c>[Optional]</c> has no form in the languages written.
  /// </summary>
  private IrExpr DefaultOf(IParameterSymbol parameter, SyntaxNode node) {
    if (!parameter.HasExplicitDefaultValue || !parameter.GetAttributes().IsEmpty)
      throw new UnsupportedException(node, "an attribute on a parameter with a default value");

    var type = this.Map(parameter.Type, node);
    this.RefuseDefault(type, node);
    return parameter.ExplicitDefaultValue switch {
      string text when type.IsString => new IrStrConst(text),
      null when type.IsOptional => new IrNone(type),
      null when type.IsObject || type.IsArray || type.IsString || type.Kind == IrTypeKind.Function => new IrNull(type),
      null when type.IsView || type.IsMemory => EmptyView(type),
      not (null or string) and var value when !type.IsOptional => new IrConst(type, Carried(value)),
      _ => throw new UnsupportedException(node, $"a default parameter value of the type {parameter.Type.ToDisplayString()}")
    };
  }

  /// <summary>
  /// Adds the default of the next parameter to those the function declares. An empty view is no constant of
  /// the IR, so its parameter, and with it every one before it, is one a caller in another file has to give.
  /// </summary>
  private static void Declare(List<IrExpr> defaults, IrExpr value) {
    if (value is IrIntrinsic)
      defaults.Clear();
    else
      defaults.Add(value);
  }

}
