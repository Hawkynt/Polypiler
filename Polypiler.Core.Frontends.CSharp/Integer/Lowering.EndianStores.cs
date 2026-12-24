using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The stores of <c>BinaryPrimitives</c>. In <c>Write…(array.AsSpan(start, size), value)</c> .NET checks
/// the span, evaluates the value and checks the size then; the store of the IR evaluates the value first
/// and checks once. Where the value can trap or has an effect, which tells the two apart, the check of
/// the span stands in front of the store (#3075), left out where the array is known to be long enough.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Lowers an endian store, which is always a statement; <see langword="false"/> for any other call.</summary>
  private bool EndianStore(InvocationExpressionSyntax invocation, List<IrStmt> into) {
    if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method
        || CSharpIntegerApi.Find(method.ContainingType.ToDisplayString(), method.Name) is not { Ir: "StoreLittle" or "StoreBig" } member)
      return false;

    var (bytes, stored) = (invocation.ArgumentList.Arguments[0].Expression, invocation.ArgumentList.Arguments[1].Expression);
    var value = this.Value(stored);
    var (target, at) = this.Bytes(method, bytes, null, value.Type);
    // The span of a whole array has nothing to check, and a view checks itself where it is made.
    if (target.Type.IsArray && !Pure(value) && this.SpanOfArray(bytes) is [var whole, var from, ..] part) {
      var later = this.EffectsOf(stored).Variables;
      var outer = this._moving;
      this._moving = [.. later, .. this.EffectsOf(from).Variables];
      target = this.Once(target, into);
      this._moving = later;
      at = this.Once(at, into);
      this._moving = outer;
      var size = part.Count == 3 ? value.Type.Size : 0;
      if (!this.IsWithin(whole, from, size)) {
        if (IsStepOfFor(invocation))
          throw new UnsupportedException(invocation, $"{method.ContainingType.Name}.{method.Name} with a value that can trap or has an effect as the step of a for");

        into.Add(OutOfRangeWhere(this.IsOutside(from, at, new IrArrayLength(target), size)));
      }
    }

    into.Add(new IrExprStmt(new IrIntrinsic(Enum.Parse<IrIntrinsicOp>(member.Ir), IrType.Void, [target, at, value])));
    return true;
  }

  /// <summary>Whether a part of an array does not lie in it: its start is negative, or closer to the end than its size.</summary>
  private IrBinary IsOutside(ExpressionSyntax from, IrExpr start, IrExpr length, int size) {
    if (start is IrConst { Value: >= 0 and < int.MaxValue - sizeof(ulong) } constant)
      return new(IrBinaryOp.Less, length, new IrConst(IrType.I32, constant.Value + size));

    var last = size == 0 ? length : new IrBinary(IrBinaryOp.Subtract, length, new IrConst(IrType.I32, size));
    var isBehind = new IrBinary(IrBinaryOp.Greater, start, last);
    return this.IsNeverNegative(from) ? isBehind : new(IrBinaryOp.LogicalOr, new IrBinary(IrBinaryOp.Less, start, new IrConst(IrType.I32, 0)), isBehind);
  }

  /// <summary>Whether a part at a constant start lies in an array of a constant length that a local variable holds for good.</summary>
  private bool IsWithin(ExpressionSyntax whole, ExpressionSyntax from, int size)
    => model.GetConstantValue(from) is { HasValue: true, Value: int and >= 0 and var start }
      && model.GetSymbolInfo(whole).Symbol is ILocalSymbol { DeclaringSyntaxReferences: [var reference] } local
      && reference.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: ArrayCreationExpressionSyntax { Type.RankSpecifiers: [{ Sizes: [var length] }, ..] }, Parent.Parent: LocalDeclarationStatementSyntax { Parent: BlockSyntax block } declaration }
      && model.GetConstantValue(length) is { HasValue: true, Value: int made } && start <= made - size
      && !model.Inner.AnalyzeDataFlow(block.Statements[block.Statements.IndexOf(declaration) + 1], block.Statements[^1])!.WrittenInside.Contains(local, SymbolEqualityComparer.Default);

}
