using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The names the functions of a class or an interface have in the IR (#3070): <c>Class.Member</c>, and for
/// each further overload the first number from 2 on behind it that makes neither the name of a declared
/// member nor one given before. A static field is a global of such a name, so its name is never given.
/// </summary>
internal sealed class MemberNames(string owner, INamedTypeSymbol type) {

  private readonly HashSet<string> _declared = [.. type.GetMembers().Select(Of)];

  private readonly HashSet<string> _given = [.. type.GetMembers().OfType<IFieldSymbol>().Where(field => field.IsStatic).Select(field => field.Name)];

  /// <summary>The name of a member in the IR: an explicit implementation is named as the member of the interface it implements.</summary>
  public static string Of(ISymbol symbol) => Implemented(symbol)?.Name ?? symbol.Name;

  /// <summary>The member of an interface a method or a property implements explicitly, or <see langword="null"/>.</summary>
  public static ISymbol? Implemented(ISymbol symbol) => symbol switch {
    IMethodSymbol { ExplicitInterfaceImplementations: [var method, ..] } => method,
    IPropertySymbol { ExplicitInterfaceImplementations: [var property, ..] } => property,
    _ => null
  };

  /// <summary>The name of the next function of a member.</summary>
  public string Next(string name) {
    var unused = name;
    for (var number = 2; unused != name && this._declared.Contains(unused) || !this._given.Add(unused); ++number)
      unused = $"{name}{number}";

    return $"{owner}.{unused}";
  }

}
