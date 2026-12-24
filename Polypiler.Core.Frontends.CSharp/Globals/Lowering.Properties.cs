using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The static properties of the static classes that are constants (#3034): one whose getter gives a
/// constant, and a <c>ReadOnlySpan&lt;T&gt;</c> over a list of constants or a UTF-8 literal, which the C#
/// compiler keeps as data. Each is a constant of the module; a table whose value is used as a whole is an
/// array of the module instead, made once and never written, since a constant table has no value.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The span properties that are used other than by an element, the length or a <c>foreach</c>.</summary>
  private readonly HashSet<ISymbol> _wholeTables = new(SymbolEqualityComparer.Default);

  /// <summary>Finds the static span properties whose value is used as a whole: sliced, copied, compared, passed or kept.</summary>
  private void FindWholeTables(IEnumerable<(string Path, BoundModel Model, CompilationUnitSyntax Root)> parts) {
    foreach (var (_, semantics, root) in parts)
      foreach (var name in root.DescendantNodes().OfType<IdentifierNameSyntax>())
        if (semantics.GetSymbolInfo(name).Symbol is IPropertySymbol { IsStatic: true } property && !IsPartRead(name))
          this._wholeTables.Add(property);
  }

  /// <summary>Whether a name of a table reads an element or the length of it, or enumerates it.</summary>
  private static bool IsPartRead(IdentifierNameSyntax name) {
    ExpressionSyntax table = name.Parent is MemberAccessExpressionSyntax qualified && qualified.Name == name ? qualified : name;
    return table.Parent switch {
      ElementAccessExpressionSyntax element => element.ArgumentList.Arguments[0].Expression is not RangeExpressionSyntax,
      MemberAccessExpressionSyntax member => member.Name.Identifier.Text is "Length" or "IsEmpty",
      ForEachStatementSyntax => true,
      _ => false
    };
  }

  /// <summary>Takes note of a static property that is a constant; any other is refused.</summary>
  private void ConstantProperty(PropertyDeclarationSyntax property) {
    foreach (var modifier in property.Modifiers)
      if (modifier.Kind() is not (SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.StaticKeyword or SyntaxKind.UnsafeKeyword))
        throw new UnsupportedException(property, $"the modifier {modifier.Text} on a property");

    if (property.AttributeLists.SelectMany(list => list.Attributes).FirstOrDefault() is { } attribute)
      throw new UnsupportedException(attribute, $"the attribute [{attribute.Name}] on a property");

    var symbol = model.GetDeclaredSymbol(property)!;
    var value = GetterValue(property) ?? throw NotConstant(property);
    var name = this.BaseName(symbol);
    if (model.GetConstantValue(value).HasValue) {
      var type = this.Map(symbol.Type, property.Type);
      this._constants[symbol] = this.Value(value) switch {
        IrStrConst text => IrModuleConst.OfStrings(name, type, [text.Value]),
        IrConst number => new IrModuleConst(name, type, [number.Value]),
        _ => throw NotConstant(property)
      };
      return;
    }

    if (symbol.Type is not INamedTypeSymbol named || ViewKind(named) != IrTypeKind.ReadOnlySpan)
      throw NotConstant(property);

    var array = IrType.Array(this.ViewType(symbol.Type, property.Type)!.Element!);
    var elements = this.Table(array, value) ?? throw NotConstant(property);
    if (!this._wholeTables.Contains(symbol)) {
      this._constants[symbol] = new IrModuleConst(name, array, [.. elements.Select(element => element.Value)]);
      return;
    }

    var global = new IrGlobal(name, array, new IrIntrinsic(IrIntrinsicOp.ArrayOf, array, elements)) { Mutability = IrGlobalMutability.ReadOnly };
    this._stateFields.Add(symbol);
    this._globals[symbol] = global;
    this._initialized.Add((global, path, value));
  }

  private static UnsupportedException NotConstant(PropertyDeclarationSyntax property) => new(property, "a static property that is not a constant");

  /// <summary>The expression a property without a setter gives: its body, the one value its getter returns, or its initializer.</summary>
  private static ExpressionSyntax? GetterValue(PropertyDeclarationSyntax property) => property switch {
    { ExpressionBody: { } arrow } => arrow.Expression,
    { AccessorList.Accessors: [{ RawKind: (int)SyntaxKind.GetAccessorDeclaration } getter] } => getter switch {
      { ExpressionBody: { } arrow } => arrow.Expression,
      { Body.Statements: [ReturnStatementSyntax returned] } => returned.Expression,
      { Body: null } => property.Initializer?.Value,
      _ => null
    },
    _ => null
  };

  /// <summary>The elements of a table: the bytes of a UTF-8 literal, or a list of constants; <see langword="null"/> for anything else.</summary>
  private IrConst[]? Table(IrType array, ExpressionSyntax value) {
    if (value is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.Utf8StringLiteralExpression } literal)
      return [.. Encoding.UTF8.GetBytes(literal.Token.ValueText).Select(unit => new IrConst(array.Element!, unit))];

    if (value is not (CollectionExpressionSyntax or ArrayCreationExpressionSyntax { Initializer: not null } or ImplicitArrayCreationExpressionSyntax))
      return null;

    var elements = this.ArrayOf(array, value).Arguments;
    return elements.All(element => element is IrConst) ? [.. elements.Cast<IrConst>()] : null;
  }

}
