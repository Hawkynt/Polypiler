using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>source.CopyTo(target, index)</c> of an array (#3046): the <c>Array.Copy</c> of the whole source it
/// is. The copy names the source twice, for its elements and its length, so one that is no variable is
/// evaluated in front of it.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Lowers <c>Array.CopyTo</c> with an <c>int</c> index as a statement; <see langword="false"/> for any other call.</summary>
  private bool WholeArrayCopy(InvocationExpressionSyntax invocation, List<IrStmt> into) {
    if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol { Name: "CopyTo", ContainingType.SpecialType: SpecialType.System_Array, Parameters: [_, { Type.SpecialType: SpecialType.System_Int32 }] } method
        || invocation is not { Expression: MemberAccessExpressionSyntax { Expression: var copied }, ArgumentList.Arguments: [{ NameColon: null } to, { NameColon: null } at] })
      return false;

    if (IsGrid(model.GetTypeInfo(copied).Type) || IsGrid(model.GetTypeInfo(to.Expression).Type))
      throw new UnsupportedException(invocation, "Array.CopyTo of an array of several dimensions");

    this.RefuseWholeRows(method, [copied]);
    RefuseTruthBlock(model, method, [copied]);
    // C# evaluates the source first, so a variable the arguments assign is copied as well.
    var outer = this._moving;
    this._moving = [.. this.EffectsOf(to.Expression).Variables, .. this.EffectsOf(at.Expression).Variables];
    var source = this.Once(this.Read(Bare(copied)), into);
    this._moving = outer;
    var target = this.Written(Bare(to.Expression));
    if (source.Type != target.Type)
      throw new UnsupportedException(to, $"Array.CopyTo from {source.Type} to {target.Type}");

    into.Add(new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [source, new IrConst(IrType.I32, 0), target, this.Value(at.Expression), new IrArrayLength(source)])));
    return true;
  }

}
