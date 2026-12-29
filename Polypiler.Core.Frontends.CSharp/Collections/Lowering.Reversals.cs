using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Reversals in place (#3932), <c>Array.Reverse(array)</c> and <c>(array, index, length)</c>, <c>List&lt;T&gt;.Reverse()</c>
/// and <c>MemoryExtensions.Reverse(span)</c>: two positions walk towards each other and swap what stands there.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Lowers a reversal as a statement; <see langword="false"/> for any other call.</summary>
  private bool Reversal(InvocationExpressionSyntax invocation, List<IrStmt> into) {
    if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol { Name: "Reverse", ReturnsVoid: true } method)
      return false;

    var arguments = invocation.ArgumentList.Arguments.Select(argument => argument.Expression).ToList();
    var isList = CollectionName(method.ContainingType) == "List`1";
    if (isList || method.ReducedFrom is not null)
      arguments.Insert(0, ((MemberAccessExpressionSyntax)invocation.Expression).Expression);

    var isArray = method.ContainingType.SpecialType == SpecialType.System_Array;
    if (!(isArray || isList && arguments.Count == 1 || method.ContainingType.ToDisplayString() == "System.MemoryExtensions")
        || invocation.ArgumentList.Arguments.Any(argument => argument.NameColon is not null))
      return false;

    if (IsStepOfFor(invocation))
      throw new UnsupportedException(invocation, $"{method.ContainingType.Name}.Reverse as the step of a for");

    IrExpr reversed;
    if (isList) {
      // .NET ends the enumeration of a list that was reversed, also of one element, which no store tells here.
      if (model.GetSymbolInfo(arguments[0]).Symbol is { } named && invocation.Ancestors().OfType<CommonForEachStatementSyntax>().Any(loop => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(loop.Expression).Symbol, named)))
        throw new UnsupportedException(invocation, "List.Reverse of the list a foreach walks");

      reversed = this.Read(arguments[0]);
    } else if (isArray) {
      if (IsGrid(model.GetTypeInfo(arguments[0]).Type))
        throw new UnsupportedException(arguments[0], "Array.Reverse of an array of several dimensions");

      this.RefuseWholeRows(method, arguments);
      reversed = this.Written(arguments[0]);
      if (arguments.Count == 3)
        reversed = this.PartOf(reversed, arguments[0], arguments[1], arguments[2], "Array.Reverse");
    } else
      reversed = this.AsView(arguments[0]);

    if (reversed.Type.IsView && reversed is not IrLocalRef && IsSuspended(invocation))
      throw new UnsupportedException(invocation, "a reversal of a part in an async method or an iterator");

    this.Reversed(this.Once(reversed, into), into);
    return true;
  }

  /// <summary>The loop that reverses an array, a list or a view, which is a variable or an array of the module.</summary>
  private void Reversed(IrExpr all, List<IrStmt> into) {
    IrExpr At(IrExpr index) => all.Type.IsList ? CollectionOp(IrCollectionOp.ListGet, all.Type, all, index) : new IrArrayLoad(all, index);
    IrStmt Put(IrExpr index, IrExpr value) => all.Type.IsList ? new IrExprStmt(CollectionOp(IrCollectionOp.ListSet, all.Type, all, index, value)) : new IrStore(all, index, value);

    var one = new IrConst(IrType.I32, 1);
    var first = this.Local($"$t{this._localBase + this._locals.Count}", IrType.I32);
    var last = this.Local($"$t{this._localBase + this._locals.Count}", IrType.I32);
    var held = this.Local($"$t{this._localBase + this._locals.Count}", all.Type.Element!);
    var (low, high) = (new IrLocalRef(first), new IrLocalRef(last));
    into.Add(new IrDeclare(first, Zero(IrType.I32)));
    into.Add(new IrDeclare(last, new IrBinary(IrBinaryOp.Subtract, LengthOf(all), one)));
    into.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, low, high), new([
      new IrDeclare(held, At(low)),
      Put(low, At(high)),
      Put(high, new IrLocalRef(held)),
      new IrAssign(first, new IrBinary(IrBinaryOp.Add, low, one)),
      new IrAssign(last, new IrBinary(IrBinaryOp.Subtract, high, one))
    ])));
  }

}
