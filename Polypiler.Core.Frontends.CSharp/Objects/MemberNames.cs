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

  private readonly HashSet<string> _declared = [.. type.GetMembers().Select(member => member is IMethodSymbol method ? Of(method) : member.Name)];

  private readonly HashSet<string> _given = [.. type.GetMembers().OfType<IFieldSymbol>().Where(field => field.IsStatic).Select(field => field.Name)];

  /// <summary>The name of a method in the IR: an explicit implementation is named as the method of the interface it implements.</summary>
  public static string Of(IMethodSymbol symbol) => symbol.ExplicitInterfaceImplementations is [var implemented, ..] ? implemented.Name : symbol.Name;

  /// <summary>The name of the next function of a member.</summary>
  public string Next(string name) {
    var unused = name;
    for (var number = 2; unused != name && this._declared.Contains(unused) || !this._given.Add(unused); ++number)
      unused = $"{name}{number}";

    return $"{owner}.{unused}";
  }

}
