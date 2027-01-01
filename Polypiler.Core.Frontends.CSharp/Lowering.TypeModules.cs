using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Files that declare types and no static class (#3640): the module holds the types and what their members
/// need, and nothing else. It cannot have the name of one of them - C# would then have two types of that
/// name - so it is called after the one the import is asked for, else the first public one, or the first where none is, <c>Rc4Module</c>.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>
  /// Whether the types of the module are public though the source has them all <c>internal</c>: nothing
  /// outside could name anything of the module otherwise. A host that is not public shows its members alike.
  /// </summary>
  private bool _showsInternals;

  /// <summary>The names of the types the files declare, where they declare no static class.</summary>
  private readonly HashSet<string> _alone = [];

  /// <summary>Whether code outside the module can name a type.</summary>
  private bool IsShown(INamedTypeSymbol type) => IsVisible(type)
    || this._showsInternals && type.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal && (type.ContainingType is not { } outer || this.IsShown(outer));

  /// <summary>The name of a module without a static class; files that declare no type make none and are refused.</summary>
  private string TypeModule(IReadOnlyList<(string Path, BoundModel Model, CompilationUnitSyntax Root)> parts) {
    var types = parts.SelectMany(part => part.Root.DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
      .OfType<BaseTypeDeclarationSyntax>().Select(type => part.Model.GetDeclaredSymbol(type)!)).ToList();
    if (types.Count == 0) {
      (path, model) = (parts[0].Path, parts[0].Model);
      this.Report(new(parts[0].Root, "a file that declares no class, struct, interface or enum"));
      return "";
    }

    var shown = types.Find(IsVisible);
    this._showsInternals = shown is null;
    this._alone.UnionWith(types.Select(type => type.Name));
    return this.Unused($"{(types.Find(type => type.ToDisplayString() == this.Host) ?? shown ?? types[0]).Name}Module");
  }

  /// <summary>
  /// Refuses files without a static class none of whose types is in the module: it would hold nothing of
  /// them, or no more than what their members need, such as an exception class of the library.
  /// </summary>
  private void RequireTypes(IReadOnlyList<(string Path, BoundModel Model, CompilationUnitSyntax Root)> parts) {
    if (this._class is not null || this._types.Exists(type => this._alone.Contains(type.Name)))
      return;

    (path, model) = (parts[0].Path, parts[0].Model);
    this.Report(new(parts[0].Root, "a file of types that take their form from a use, such as a generic class"));
  }

}
