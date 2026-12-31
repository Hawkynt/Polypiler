using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Parameters passed by reference that walk an array (#4295), <c>CopyMatch(ref byte destination, …)</c> with
/// <c>Unsafe.Add(ref destination, i)</c> in it: the function takes the array and behind it the index of the element, and
/// every call hands on both. The index is left out where every call of the module gives the start of an array.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>An argument passed by reference to a method of the source.</summary>
  private readonly record struct Handing(BoundModel Model, ExpressionSyntax Reference, IParameterSymbol Taker);

  /// <summary>The parameters that walk an array, as they are declared, and whether each is always the start of one.</summary>
  private readonly Dictionary<IParameterSymbol, bool> _walked = new(SymbolEqualityComparer.Default);

  /// <summary>Whether a parameter is an array and an index in the module.</summary>
  private bool IsWalked(IParameterSymbol parameter) => this._walked.ContainsKey(parameter.OriginalDefinition);

  /// <summary>Finds the parameters <c>Unsafe</c> moves on from, those handed on to one of them, and which of them are always a start.</summary>
  private void FindWalkedParameters(IEnumerable<(string Path, BoundModel Model, CompilationUnitSyntax Root)> parts) {
    var handings = new List<Handing>();
    foreach (var (_, semantics, root) in parts)
      foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>()) {
        if (semantics.GetSymbolInfo(call).Symbol is not IMethodSymbol { OriginalDefinition: var method } || method.Parameters.All(parameter => parameter.RefKind == RefKind.None))
          continue;

        var arguments = call.ArgumentList.Arguments;
        if (method.ContainingType.ToDisplayString() == UnsafeClass) {
          if (method.Name is "Add" or "Subtract" or "ReadUnaligned" or "WriteUnaligned" or "InitBlock" or "InitBlockUnaligned" or "CopyBlock" or "CopyBlockUnaligned")
            foreach (var argument in arguments.Where((_, index) => method.Parameters[index].RefKind != RefKind.None))
              if (ParameterNamed(semantics, argument.Expression) is { } walked && this.MayWalk(walked))
                this._walked[walked] = true;
        } else {
          // The arguments behind the parameters are the elements of a params array.
          handings.AddRange(arguments.Take(method.Parameters.Length).Select(argument => new Handing(semantics, argument.Expression, ParameterOf(semantics, argument)!)).Where(handing => this.MayWalk(handing.Taker)));
        }
      }

    while (handings.Any(handing => this.IsWalked(handing.Taker) && ParameterNamed(handing.Model, handing.Reference) is { } from && this.MayWalk(from) && this._walked.TryAdd(from, true))) { }

    while (handings.FirstOrDefault(handing => this._walked.GetValueOrDefault(handing.Taker) && !this.IsStart(handing.Model, handing.Reference)) is { Taker: { } moved })
      this._walked[moved] = false;
  }

  /// <summary>Whether a parameter is passed by reference to a function no other module calls, and by every call.</summary>
  private bool MayWalk(IParameterSymbol parameter)
    => parameter is { RefKind: RefKind.Ref or RefKind.In or RefKind.RefReadOnlyParameter, IsOptional: false, ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.LocalFunction, IsExtensionMethod: false } method }
      && (this.IsLoose(method) || this._cursors.ContainsKey(method.ContainingType) || !this.IsPublic(method));

  /// <summary>The parameter an expression names, as it is declared, or <see langword="null"/>.</summary>
  private static IParameterSymbol? ParameterNamed(BoundModel semantics, ExpressionSyntax expression)
    => Bare(expression) is IdentifierNameSyntax name ? (semantics.GetSymbolInfo(name).Symbol as IParameterSymbol)?.OriginalDefinition : null;

  /// <summary>Whether a reference is the first element of an array, however it got there.</summary>
  private bool IsStart(BoundModel semantics, ExpressionSyntax reference) => semantics.GetSymbolInfo(Bare(reference)).Symbol switch {
    IMethodSymbol { Name: "GetArrayDataReference" } => true,
    IParameterSymbol parameter => this._walked.GetValueOrDefault(parameter.OriginalDefinition),
    ILocalSymbol { IsRef: true, DeclaringSyntaxReferences: [var declared] } => declared.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: RefExpressionSyntax { Expression: var origin } } && this.IsStart(semantics, origin),
    _ => false
  };

  /// <summary>The array and, where a call gives another element than the first, the index a parameter that walks is in its function.</summary>
  private IEnumerable<IrLocal> WalkedParameter(IParameterSymbol parameter, SyntaxNode node) {
    var type = this.Map(parameter.Type, node);
    if (!IsScalar(type))
      throw new UnsupportedException(node, $"Unsafe.Add of the type {parameter.Type.ToDisplayString()}");

    var array = new IrLocal(parameter.Name, IrType.Array(type));
    if (this._walked[parameter.OriginalDefinition]) {
      this._elements[parameter] = new(new IrLocalRef(array), new IrConst(IrType.I32, 0));
      return [array];
    }

    var taken = node.DescendantTokens().Where(token => token.IsKind(SyntaxKind.IdentifierToken)).Select(token => token.ValueText).Concat(this._ownFields.Select(field => field.Name)).ToHashSet();
    var index = new IrLocal(Free($"{parameter.Name}_index", taken), IrType.I32);
    this._elements[parameter] = new(new IrLocalRef(array), new IrLocalRef(index));
    return [array, index];
  }

  /// <summary>What a call passes for a parameter that walks: the array its argument names an element of and, where the function takes it, the index.</summary>
  private List<IrExpr> WalkedArguments(ExpressionSyntax reference, IParameterSymbol parameter) {
    var element = this.ElementOfArray(reference, $"a reference other than one into an array, handed to {parameter.ContainingSymbol.Name}, which walks it");
    return this._walked[parameter.OriginalDefinition] ? [element.Array] : [element.Array, element.Index];
  }

}
