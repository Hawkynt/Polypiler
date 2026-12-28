using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Classes the source declares in several <c>partial</c> parts, in one file or more (#3684). One part stands for the
/// class wherever a class has one declaration; what a class lists - members, bases, modifiers - is that of all parts,
/// in the order the compiler runs their initializers in.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The declarations of a class or an interface, the only one or its parts.</summary>
  private static IReadOnlyList<TypeDeclarationSyntax> PartsOf(INamedTypeSymbol type) => [.. type.DeclaringSyntaxReferences.Select(reference => (TypeDeclarationSyntax)reference.GetSyntax())];

  /// <summary>The members of every part of a class.</summary>
  private static IReadOnlyList<MemberDeclarationSyntax> MembersOfParts(INamedTypeSymbol type) => [.. PartsOf(type).SelectMany(part => part.Members)];

  /// <summary>The types every part of a class lists as its bases.</summary>
  private static IEnumerable<BaseTypeSyntax> BasesOf(INamedTypeSymbol type) => PartsOf(type).SelectMany(part => part.BaseList?.Types ?? []);

  /// <summary>Whether a declaration is the part that stands for its class: the one with the parameters of a primary constructor, or the first.</summary>
  private static bool StandsForItsClass((string Path, BoundModel Model, TypeDeclarationSyntax Type) declaration) {
    var parts = PartsOf(declaration.Model.GetDeclaredSymbol(declaration.Type)!);
    return declaration.Type == (parts.FirstOrDefault(part => part.ParameterList is not null) ?? parts[0]);
  }

  /// <summary>Goes on in the file a part of a class stands in.</summary>
  private void Enter(SyntaxNode node) => (path, model) = (node.SyntaxTree.FilePath, model.Of(node.SyntaxTree));

}
