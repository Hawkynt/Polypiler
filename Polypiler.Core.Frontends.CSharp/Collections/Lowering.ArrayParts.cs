using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The block operations of .NET on a part of an array (#3144): <c>Array.Copy(source, target, length)</c>, which
/// copies from the start, <c>Array.Clear(array, index, length)</c> and <c>Array.Fill(array, value, start, count)</c>,
/// which fill a view of the part, and <c>Buffer.BlockCopy</c>, whose offsets count bytes, of elements of one byte.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Lowers such a call; <see langword="null"/> for any other call, one with 64-bit lengths among them.</summary>
  private IrIntrinsic? ArrayPart(IMethodSymbol method, List<ExpressionSyntax> operands, IrType type) {
    if (method.Parameters[^1].Type.SpecialType != SpecialType.System_Int32)
      return null;

    switch (method.ContainingType.ToDisplayString(), method.Name, operands.Count) {
      case ("System.Array", "Copy", 3):
        this.RefuseRanks(operands[0], operands[1], "Array.Copy");
        var (from, to) = this.CopiedArrays(operands[0], operands[1], "Array.Copy");
        return new(IrIntrinsicOp.ArrayCopy, type, [from, Zero(IrType.I32), to, Zero(IrType.I32), this.Value(operands[2])]);
      case ("System.Array", "Copy", 5):
        this.RefuseRanks(operands[0], operands[2], "Array.Copy");
        var (source, target) = this.CopiedArrays(operands[0], operands[2], "Array.Copy");
        return new(IrIntrinsicOp.ArrayCopy, type, [source, this.Value(operands[1]), target, this.Value(operands[3]), this.Value(operands[4])]);
      case ("System.Buffer", "BlockCopy", 5):
        var (read, written) = this.CopiedArrays(operands[0], operands[2], "Buffer.BlockCopy");
        return read.Type.Element is { IsNumeric: true, Size: 1 }
          ? new(IrIntrinsicOp.ArrayCopy, type, [read, this.Value(operands[1]), written, this.Value(operands[3]), this.Value(operands[4])])
          : throw new UnsupportedException(operands[2], $"Buffer.BlockCopy from {read.Type} to {written.Type}");
      case ("System.Array", "Clear", 3):
        var cleared = this.PartOf(this.Written(operands[0]), operands[0], operands[1], operands[2], "Array.Clear");
        return new(IrIntrinsicOp.ViewFill, type, [cleared, Zero(cleared.Type.Element!)]);
      default:
        return null;
    }
  }

  private (IrExpr Source, IrExpr Target) CopiedArrays(ExpressionSyntax from, ExpressionSyntax to, string name) {
    var source = this.Read(from);
    var target = this.Written(to);
    return source.Type == target.Type ? (source, target) : throw new UnsupportedException(to, $"{name} from {source.Type} to {target.Type}");
  }

  /// <summary>The writable view of a part of an array.</summary>
  private IrIntrinsic PartOf(IrExpr whole, SyntaxNode array, ExpressionSyntax start, ExpressionSyntax length, string name) {
    return whole.Type.Element is { IsNumeric: true } element
      ? new(IrIntrinsicOp.ViewOf, IrType.Span(element), [whole, this.Value(start), this.Value(length)])
      : throw new UnsupportedException(array, $"{name} of a part of {whole.Type}");
  }

  /// <summary>
  /// Lowers <c>Array.Fill(array, value, start, count)</c> as a statement; <see langword="false"/> for any other call.
  /// The IR takes the view of the part, which may trap, before the value, and C# after it, so a value that is
  /// more than a variable or a constant is evaluated in front.
  /// </summary>
  private bool PartFill(InvocationExpressionSyntax invocation, List<IrStmt> into) {
    if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol { Name: "Fill", ContainingType.SpecialType: SpecialType.System_Array, Parameters.Length: 4 } method
        || invocation.ArgumentList.Arguments.Any(argument => argument.NameColon is not null))
      return false;

    var operands = invocation.ArgumentList.Arguments.Select(argument => argument.Expression).ToList();
    this.RefuseWholeRows(method, operands);
    RefuseTruthBlock(model, method, operands);
    var (start, count) = (this.EffectsOf(operands[2]), this.EffectsOf(operands[3]));
    var array = this.Written(operands[0]);
    IrExpr value;
    if (this.IsStill(operands[1], start) && this.IsStill(operands[1], count))
      value = this.Value(operands[1]);
    else {
      // What the value, the start or the count assigns is copied before.
      var outer = this._moving;
      this._moving = [.. this.EffectsOf(operands[1]).Variables, .. start.Variables, .. count.Variables];
      array = this.Once(array, into);
      value = this.Once(this.Value(operands[1]), into);
      this._moving = outer;
    }

    into.Add(new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewFill, IrType.Void, [this.PartOf(array, operands[0], operands[2], operands[3], "Array.Fill"), value])));
    return true;
  }

}
