using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Blocks of bytes moved through references into arrays (#4318): <c>Unsafe.CopyBlock</c>, <c>Unsafe.InitBlock</c> and a
/// vector that is read only to be written, <c>Unsafe.WriteUnaligned(ref d, Unsafe.ReadUnaligned&lt;Vector128&lt;byte&gt;&gt;(ref s))</c>.
/// They are the copy and the fill of a part of an array, which trap before they write where the part leaves it.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Lowers such a call, which is always a statement; <see langword="false"/> for any other.</summary>
  private bool UnsafeBlock(InvocationExpressionSyntax invocation, List<IrStmt> into) {
    if (UnsafeMethod(invocation) is not { } method)
      return false;

    var arguments = invocation.ArgumentList.Arguments;
    switch (method.Name) {
      case "CopyBlock" or "CopyBlockUnaligned" when method.Parameters[0].RefKind != RefKind.None:
        into.Add(Copied(Block(arguments[1].Expression, method), Block(arguments[0].Expression, method), this.CountOfBytes(arguments[2].Expression)));
        return true;
      case "InitBlock" or "InitBlockUnaligned" when method.Parameters[0].RefKind != RefKind.None:
        var start = Block(arguments[0].Expression, method);
        var part = new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), [start.Array, start.Index, this.CountOfBytes(arguments[2].Expression)]);
        into.Add(new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewFill, IrType.Void, [part, this.Value(arguments[1].Expression)])));
        return true;
      case "WriteUnaligned" when Bare(arguments[1].Expression) is InvocationExpressionSyntax read && UnsafeMethod(read) is { Name: "ReadUnaligned", TypeArguments: [var vector] } reader && BytesOf(vector) is { } size:
        into.Add(Copied(Block(read.ArgumentList.Arguments[0].Expression, reader), Block(arguments[0].Expression, method), new IrConst(IrType.I32, size)));
        return true;
      default:
        return false;
    }

    IMethodSymbol? UnsafeMethod(InvocationExpressionSyntax call)
      => model.GetSymbolInfo(call).Symbol is IMethodSymbol { Parameters: [{ RefKind: not RefKind.None }, ..] } called && called.ContainingType.ToDisplayString() == UnsafeClass ? called : null;

    static IrExprStmt Copied(IrArrayLoad from, IrArrayLoad to, IrExpr count) => new(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [from.Array, from.Index, to.Array, to.Index, count]));

    IrArrayLoad Block(ExpressionSyntax reference, IMethodSymbol called) {
      // C# finds the places in another order than the copy of the IR evaluates them.
      var element = this.ElementOfArray(reference, NoElement(called));
      return IrTree.Nodes(element).All(node => node is IrArrayLoad or IrLocalRef or IrRefLoad or IrGlobalRef or IrFieldLoad or IrConst or IrConvert or IrUnary or IrBinary)
        ? element
        : throw new UnsupportedException(reference, $"Unsafe.{called.Name} of a place with an effect of its own");
    }
  }

  /// <summary>The number of bytes of a <c>uint</c>, that of an <c>int</c> converted to one as it stands: no array has more than an <c>int</c> counts.</summary>
  private IrExpr CountOfBytes(ExpressionSyntax count)
    => this.Value(Bare(count) is CastExpressionSyntax cast && model.GetTypeInfo(cast.Expression).Type?.SpecialType == SpecialType.System_Int32 ? cast.Expression : count) is var value && value.Type == IrType.I32
      ? value
      : Convert(value, IrType.I32);

  /// <summary>The size of a vector in bytes, or <see langword="null"/> for any other type.</summary>
  private static int? BytesOf(ITypeSymbol type) => type.ContainingNamespace?.ToDisplayString() != "System.Runtime.Intrinsics" ? null : type.Name switch {
    "Vector64" => 8,
    "Vector128" => 16,
    "Vector256" => 32,
    "Vector512" => 64,
    _ => null
  };

}
