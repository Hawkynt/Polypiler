using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Types that serve as type arguments for what they do, <c>BitReader&lt;MsbOrder&gt;</c> (#3479): a struct that
/// implements an interface of the file, and the static abstract members of an interface. A generic definition is
/// lowered once per type argument, so a member it reaches through its type parameter is the one of the argument
/// (<see cref="BoundModel.GetSymbolInfo"/>) and is called directly. Nothing else can be done with such an
/// interface: a struct converted to one, which boxes it, is refused.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Whether a type is an interface with static abstract members and no others, inherited ones included: no value has it, and the module does without it.</summary>
  private static bool IsStrategy(INamedTypeSymbol? type)
    => type is { TypeKind: TypeKind.Interface, IsGenericType: false } && MembersOf(type).ToList() is { Count: > 0 } members && members.All(IsStaticAbstract);

  /// <summary>Whether a member of an interface is static and abstract, one the type argument brings.</summary>
  private static bool IsStaticAbstract(ISymbol member) => member is { IsStatic: true, IsAbstract: true };

  /// <summary>The members of an interface and of those it extends.</summary>
  private static IEnumerable<ISymbol> MembersOf(INamedTypeSymbol type) => type.AllInterfaces.Append(type).SelectMany(contract => contract.GetMembers());

  /// <summary>
  /// Whether an interface an interface or a class lists needs no place in the module; an interface the module
  /// has none of for another reason is refused where it is listed.
  /// </summary>
  private static bool IsLeftOut(INamedTypeSymbol? listed) => IsStrategy(listed) && listed!.AllInterfaces.Append(listed).All(IsOfFile);

  /// <summary>Whether a type is declared in the source.</summary>
  private static bool IsOfFile(ITypeSymbol type) => !type.DeclaringSyntaxReferences.IsEmpty;

  /// <summary>Takes the interfaces the module does without from the declarations, once their members are checked.</summary>
  private List<(string Path, BoundModel Model, TypeDeclarationSyntax Type)> WithoutStrategies(IReadOnlyList<(string Path, BoundModel Model, TypeDeclarationSyntax Type)> declarations) {
    var others = new List<(string Path, BoundModel Model, TypeDeclarationSyntax Type)>();
    foreach (var declaration in declarations) {
      if (declaration.Type is not InterfaceDeclarationSyntax || !IsLeftOut(declaration.Model.GetDeclaredSymbol(declaration.Type))) {
        others.Add(declaration);
        continue;
      }

      (path, model) = (declaration.Path, declaration.Model);
      try {
        foreach (var member in declaration.Type.Members)
          RefuseStaticMember(member);
      } catch (UnsupportedException unsupported) {
        this.Report(unsupported);
      }
    }

    return others;
  }

  /// <summary>
  /// Whether a member of an interface is a static abstract method or property, which has no place in the module;
  /// a static member with a body and a generic one are refused.
  /// </summary>
  private static bool RefuseStaticMember(MemberDeclarationSyntax member) {
    if (!member.Modifiers.Any(SyntaxKind.StaticKeyword))
      return false;

    if (!member.Modifiers.Any(SyntaxKind.AbstractKeyword))
      throw new UnsupportedException(member, "a static interface member with a body");

    return member is MethodDeclarationSyntax { TypeParameterList: { } generic } ? throw new UnsupportedException(generic, "a generic method") : true;
  }

  /// <summary>Refuses an interface a struct lists that is not one of the file: .NET calls its members without the source naming them.</summary>
  private void StructInterfaces(TypeDeclarationSyntax type) {
    foreach (var listed in type.BaseList?.Types ?? []) {
      var named = (INamedTypeSymbol)model.GetTypeInfo(listed.Type).Type!;
      if (named.IsGenericType || !IsOfFile(named))
        throw new UnsupportedException(listed, named.IsGenericType ? "a generic interface" : $"the interface {named.Name}, which the file does not declare");
    }
  }

  /// <summary>
  /// Whether a generic definition calls what only its type arguments have, so that no text in terms of its
  /// parameters stands for all of its instantiations: static abstract members, and those of a struct, which has
  /// no interface in the IR.
  /// </summary>
  private static bool DependsOnArguments(IReadOnlyList<ITypeParameterSymbol> parameters, IEnumerable<ImmutableArray<ITypeSymbol>> instantiations)
    => parameters.Any(parameter => HasMath(parameter) || Contracts(parameter).Any(contract => MembersOf(contract).Any(IsStaticAbstract)))
      || instantiations.Any(arguments => parameters.Zip(arguments).Any(pair => pair.Second.IsValueType && Contracts(pair.First).Any()));

  /// <summary>The interfaces of the file that constrain a type parameter.</summary>
  private static IEnumerable<INamedTypeSymbol> Contracts(ITypeParameterSymbol parameter)
    => parameter.ConstraintTypes.OfType<INamedTypeSymbol>().Where(type => type.TypeKind == TypeKind.Interface && IsOfFile(type));

  /// <summary>Refuses a struct where the compiler converts it to an interface, which puts it in an object.</summary>
  private void RefuseBoxed(ExpressionSyntax expression) {
    var info = model.GetTypeInfo(expression);
    if (info is { Type.IsValueType: true, ConvertedType: { TypeKind: TypeKind.Interface } contract } && IsOfFile(contract))
      throw new UnsupportedException(expression, $"a struct converted to the interface {contract.Name}");
  }

}
