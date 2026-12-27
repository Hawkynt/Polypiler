using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The views that name no array (#3128): the empty ones, <c>default</c> among them, and the bytes of a UTF-8
/// literal, which are a constant table of the module, as .NET keeps them in the data of the program.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The longest text that is part of the name of its table.</summary>
  private const int NamedText = 16;

  /// <summary>The tables of the UTF-8 literals that are viewed, by their bytes in hexadecimal digits.</summary>
  private readonly Dictionary<string, IrModuleConst> _literals = [];

  /// <summary>An empty view, or a view of the bytes of a UTF-8 literal; <see langword="null"/> for any other expression.</summary>
  private IrExpr? LiteralView(ExpressionSyntax expression, IrType type) {
    if (!type.IsView && !type.IsMemory)
      return null;

    if (Utf8(expression) is { Length: > 0 } bytes) {
      var table = this.LiteralTable(bytes);
      this._read.Add(table.Name);
      return ToView(new IrConstRef(table), type);
    }

    return IsEmptyView(expression) || Utf8(expression) is not null ? EmptyView(type) : null;
  }

  /// <summary>A view of no elements, which <c>default</c> is.</summary>
  private static IrExpr EmptyView(IrType type) => ToView(BytesOf(IrType.Array(type.Element!), []), type);

  /// <summary>Whether an expression of a view type is <c>default</c>, <c>null</c>, <c>new()</c> or the member <c>Empty</c> of the type.</summary>
  private bool IsEmptyView(ExpressionSyntax expression) => expression switch {
    DefaultExpressionSyntax or LiteralExpressionSyntax { RawKind: (int)SyntaxKind.DefaultLiteralExpression or (int)SyntaxKind.NullLiteralExpression } => true,
    BaseObjectCreationExpressionSyntax creation => creation.ArgumentList is null or { Arguments.Count: 0 },
    MemberAccessExpressionSyntax member => member.Name.Identifier.Text == "Empty" && model.GetSymbolInfo(member).Symbol?.ContainingType is { } declaring && ViewKind(declaring) is not null,
    _ => false
  };

  /// <summary>The bytes of a UTF-8 literal or of several joined with <c>+</c>; <see langword="null"/> for any other expression.</summary>
  private static byte[]? Utf8(ExpressionSyntax expression) => Bare(expression) switch {
    LiteralExpressionSyntax { RawKind: (int)SyntaxKind.Utf8StringLiteralExpression } literal => Encoding.UTF8.GetBytes(literal.Token.ValueText),
    BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } joined when Utf8(joined.Left) is { } left && Utf8(joined.Right) is { } right => [.. left, .. right],
    _ => null
  };

  /// <summary>The bytes of <c>"…"u8.ToArray()</c>; <see langword="null"/> for any other expression.</summary>
  private static byte[]? Utf8Copy(ExpressionSyntax expression)
    => Bare(expression) is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "ToArray" } copied } ? Utf8(copied.Expression) : null;

  /// <summary>A new array of constant bytes.</summary>
  private static IrIntrinsic BytesOf(IrType array, IEnumerable<byte> bytes)
    => new(IrIntrinsicOp.ArrayOf, array, [.. bytes.Select(unit => new IrConst(array.Element!, unit))]);

  /// <summary>
  /// The table of a literal, one for all literals of the same bytes. A short text of letters and digits
  /// names it, unless another's differs from it in case alone; any other gets a number.
  /// </summary>
  private IrModuleConst LiteralTable(byte[] bytes) {
    var key = System.Convert.ToHexString(bytes);
    if (this._literals.TryGetValue(key, out var known))
      return known;

    var name = $"Utf8_{Encoding.UTF8.GetString(bytes)}";
    if (bytes.Length > NamedText || !bytes.All(unit => char.IsAsciiLetterOrDigit((char)unit)) || this._literals.Values.Any(other => other.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
      name = $"Utf8_{this._literals.Count + 1}";

    var table = new IrModuleConst(this.Unused(name), IrType.Array(IrType.U8), [.. bytes.Select(unit => (long)unit)]);
    this._literals.Add(key, table);
    return table;
  }

}
