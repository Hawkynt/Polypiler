using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The uses of types no file declares in a project that references packages (#4570). A package is not
/// restored, so its types are not known: a name the compiler does not find is taken for one of a package
/// where the file uses a namespace, or the name has one, that neither the files nor .NET have.
/// </summary>
/// <param name="packages">The packages of the project.</param>
/// <param name="dropped">The namespaces of usings left out before, by path; those of all files under "".</param>
internal sealed class PackageTypes(IReadOnlyList<string> packages, ILookup<string, string> dropped) {

  /// <summary>What the compiler says where it does not find a name.</summary>
  private static readonly string[] _unknown = ["CS0103", "CS0234", "CS0246", "CS0400", "CS1069"];

  /// <summary>The name of a namespace or type without <c>global::</c>.</summary>
  public static string NameOf(TypeSyntax name) => name.ToString().Replace("global::", "", StringComparison.Ordinal);

  /// <summary>The message for an error that is the use of a package, or <see langword="null"/> for any other error.</summary>
  /// <param name="error">The error of the compiler.</param>
  public string? Message(Microsoft.CodeAnalysis.Diagnostic error) {
    if (packages.Count == 0 || !_unknown.Contains(error.Id) || error.Location.SourceTree is not { } tree)
      return null;

    var node = tree.GetRoot().FindNode(error.Location.SourceSpan, getInnermostNodeForTie: true);
    var used = node.FirstAncestorOrSelf<UsingDirectiveSyntax>()?.NamespaceOrType;
    var qualified = node.AncestorsAndSelf().TakeWhile(part => part is NameSyntax or MemberAccessExpressionSyntax).LastOrDefault()?.ToString().Replace("global::", "", StringComparison.Ordinal);
    string[] spaces = used is not null ? [NameOf(used)] : [.. qualified?.Contains('.') == true ? [qualified] : Array.Empty<string>(), .. dropped[tree.FilePath], .. dropped[""]];
    if (spaces.Select(Package).FirstOrDefault(package => package is not null) is { } package)
      return $"'{used ?? node}' is of the package '{package}', and packages are not read";

    return Array.Exists(spaces, space => !IsWithin(space, "System"))
      ? $"'{used ?? node}' is in no C# file of the project, and its packages are not read: {string.Join(", ", packages)}"
      : null;
  }

  /// <summary>The package a namespace is of by its name: the longest that begins it, else one it begins.</summary>
  private string? Package(string space) => packages.Where(package => IsWithin(space, package)).MaxBy(package => package.Length) ?? (IsWithin(space, "System") ? null : packages.FirstOrDefault(package => IsWithin(package, space)));

  private static bool IsWithin(string name, string outer) => name.StartsWith(outer, StringComparison.OrdinalIgnoreCase) && (name.Length == outer.Length || name[outer.Length] == '.');

}
