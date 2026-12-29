using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>Array.Sort</c> and <c>List&lt;T&gt;.Sort</c> (#3937): a call of the sort of .NET, whose C# source
/// (<see cref="SortingSource"/>) is part of the module, lowered once per element type as any generic method is.
/// Integers are sorted in their own order, anything by a <c>Comparison&lt;T&gt;</c>.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Whether the module sorts by a comparison, which <see cref="CSharpFrontend.Sort"/> records.</summary>
  private bool _sortsByComparison;

  /// <summary>Lowers a sort as a statement; <see langword="false"/> for any other call.</summary>
  private bool Sort(InvocationExpressionSyntax invocation, List<IrStmt> into) {
    if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol { Name: "Sort" } method)
      return false;

    var isList = CollectionName(method.ContainingType) == "List`1";
    var isArray = method.ContainingType.SpecialType == SpecialType.System_Array && method.TypeArguments.Length == 1;
    var arguments = invocation.ArgumentList.Arguments;
    if (!isList && !isArray)
      return false;

    var name = isList ? "List.Sort" : "Array.Sort";
    if (arguments.Any(argument => argument.NameColon is not null))
      throw new UnsupportedException(invocation, $"{name} with named arguments");

    if (IsStepOfFor(invocation))
      throw new UnsupportedException(invocation, $"{name} as the step of a for");

    var element = isList ? method.ContainingType.TypeArguments[0] : method.TypeArguments[0];
    var operands = arguments.Select(argument => argument.Expression).ToList();
    ExpressionSyntax? sorted = null;
    if (isList && invocation.Expression is MemberAccessExpressionSyntax { Expression: var list })
      this.RefuseUsesOfSorted(invocation, sorted = list);

    // The comparison comes last; what stands in front of it is the array and its part.
    var comparison = method.Parameters is [.., { Type.SpecialType: not SpecialType.System_Int32 } last] && (isList || method.Parameters.Length > 1)
      ? ComparisonOf(operands[^1], last, name)
      : null;
    var parts = operands.Take(operands.Count - (comparison is null ? 0 : 1)).ToList();
    if (sorted is null && isList || parts.Count != (isList ? 0 : method.Parameters.Any(parameter => parameter.Type.SpecialType == SpecialType.System_Int32) ? 3 : 1))
      return false;

    if (comparison is null && element.SpecialType is < SpecialType.System_SByte or > SpecialType.System_UInt64)
      throw new UnsupportedException(invocation, $"{name} of {element.ToDisplayString()}");

    // A list is sorted in an array of its elements, which the module may not have; that is said here, not inside the library.
    if (isList)
      this.Map(model.Compilation.CreateArrayTypeSymbol(element), invocation);
    else if (!(model.GetTypeInfo(parts[0]).Type is IArrayTypeSymbol { ElementType: var held } && SymbolEqualityComparer.Default.Equals(held, element)))
      throw new UnsupportedException(parts[0], $"{name} of an array as one of {element.ToDisplayString()}");

    List<IrExpr> values = [isList ? this.Read(sorted!) : this.Written(parts[0]), .. parts.Skip(1).Select(part => this.Value(part))];
    if (comparison is not null) {
      this._sortsByComparison = true;
      values.Add(this.Value(comparison));
    }

    var sort = $"{(isList ? "List" : parts.Count == 3 ? "Part" : "Array")}{(comparison is null ? "" : "By")}";
    var called = model.Compilation.GetTypeByMetadataName(SortingSource.ClassName)!.GetMembers(sort).OfType<IMethodSymbol>().Single().Construct(element);
    into.Add(new IrExprStmt(new IrCall(this.Instance(called, invocation), IrType.Void, values)));
    return true;
  }

  /// <summary>The comparison a sort is given: itself, or what <c>Comparer&lt;T&gt;.Create</c> makes a comparer of where that stands in the call.</summary>
  private ExpressionSyntax ComparisonOf(ExpressionSyntax argument, IParameterSymbol parameter, string name) {
    var comparison = Bare(argument);
    if (parameter.Type.Name != "Comparison")
      comparison = comparison is InvocationExpressionSyntax { ArgumentList.Arguments: [{ Expression: var compared }] } made
          && model.GetSymbolInfo(made).Symbol is IMethodSymbol { Name: "Create", ContainingType: { Name: "Comparer", ContainingNamespace.Name: "Generic" } }
        ? Bare(compared)
        : throw new UnsupportedException(argument, $"{name} with a comparer that is not made of a comparison where it stands");

    if (comparison.DescendantNodesAndSelf().FirstOrDefault(node => node is ThrowStatementSyntax or ThrowExpressionSyntax) is { } thrown)
      throw new UnsupportedException(thrown, $"a comparison of {name} that throws, which .NET wraps in another exception");

    return comparison;
  }

  /// <summary>Refuses a sort of a list that its own comparison names, as the list is written once it is sorted, and of one a <c>foreach</c> around the call walks, whose enumeration .NET ends.</summary>
  private void RefuseUsesOfSorted(InvocationExpressionSyntax invocation, ExpressionSyntax list) {
    if (model.GetSymbolInfo(list).Symbol is not { } named)
      return;

    if (invocation.ArgumentList.DescendantNodes().OfType<SimpleNameSyntax>().Any(IsList))
      throw new UnsupportedException(invocation, "List.Sort by a comparison that names the list");

    if (invocation.Ancestors().OfType<CommonForEachStatementSyntax>().Any(loop => IsList(loop.Expression)))
      throw new UnsupportedException(invocation, "List.Sort of the list a foreach walks");

    bool IsList(ExpressionSyntax expression) => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(expression).Symbol, named);
  }

}
