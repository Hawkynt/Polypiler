using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Several static classes in one module (#2971). One of them is the host, whose name the module and whose
/// members keep theirs: the one the import is asked for, else the first public one of the files, or the first where none is public. The fields
/// and methods of any other are lowered as the host's are, under the name of their class and their own,
/// <c>Tables_Crc</c>, and code outside the module sees such a member only where its class is public too.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The full name of the class the import is asked for, which is the host where it is a static one; empty where it is asked for all.</summary>
  public string Host { get; init; } = "";

  /// <summary>Every static class of the files, the host among them.</summary>
  private readonly HashSet<INamedTypeSymbol> _staticClasses = new(SymbolEqualityComparer.Default);

  /// <summary>The names in the IR of the fields, properties and methods of the static classes beside the host; the overloads of a method share one.</summary>
  private readonly Dictionary<ISymbol, string> _qualified = new(SymbolEqualityComparer.Default);

  /// <summary>The names made for members of the module, none of which is given twice.</summary>
  private readonly HashSet<string> _taken = [];

  /// <summary>Whether a member declares a static class, and says so itself.</summary>
  private static bool IsStaticClass(MemberDeclarationSyntax member) => member is ClassDeclarationSyntax type && type.Modifiers.Any(SyntaxKind.StaticKeyword);

  /// <summary>Whether a part of a class leaves the word <c>static</c> to another one.</summary>
  private bool IsPartOfStaticClass(MemberDeclarationSyntax member) => member is ClassDeclarationSyntax type && model.GetDeclaredSymbol(type)!.IsStatic;

  /// <summary>Whether a method is a function of the module: one of a static class of the files, or a static one of a struct.</summary>
  private bool IsOwn(IMethodSymbol method) => this._staticClasses.Contains(method.ContainingType) || (method.IsStatic && (this._structs.ContainsKey(method.ContainingType) || this._cursors.ContainsKey(method.ContainingType)));

  /// <summary>The name a member of a static class has in the IR, overloads and type arguments aside.</summary>
  private string BaseName(ISymbol member) => this._qualified.GetValueOrDefault(member.OriginalDefinition) ?? member.Name;

  /// <summary>Whether code outside the module sees a method of a static class: a public one of the host, or of a class that is public itself.</summary>
  private bool IsPublic(IMethodSymbol method)
    => method.DeclaredAccessibility == Accessibility.Public && (!this._qualified.ContainsKey(method.OriginalDefinition) || this.IsShown(method.ContainingType));

  /// <summary>
  /// The static classes a file declares, at its top and nested in one another, with the other types beside
  /// and inside them added to the lists that hold them. A file may declare types alone.
  /// </summary>
  private List<ClassDeclarationSyntax> StaticClasses(CompilationUnitSyntax root, List<TypeDeclarationSyntax> types, List<EnumDeclarationSyntax> enums) {
    var members = root.Members;
    if (members.Count == 1 && members[0] is BaseNamespaceDeclarationSyntax scope)
      members = scope.Members;

    if (members.FirstOrDefault(member => member is not (BaseTypeDeclarationSyntax or DelegateDeclarationSyntax)) is { } other)
      throw new UnsupportedException(other, "a file that is not one namespace of types");

    this._delegates.AddRange(members.OfType<DelegateDeclarationSyntax>().Select(declared => (path, model, declared)));
    var classes = new List<ClassDeclarationSyntax>();
    this.Collect(members, classes, types, enums);
    return classes;
  }

  private void Collect(IEnumerable<MemberDeclarationSyntax> members, List<ClassDeclarationSyntax> classes, List<TypeDeclarationSyntax> types, List<EnumDeclarationSyntax> enums) {
    foreach (var member in members)
      if (member is EnumDeclarationSyntax named) {
        enums.Add(named);
      } else if (IsStruct(member) || IsClass(member) && !this.IsPartOfStaticClass(member)) {
        var type = (TypeDeclarationSyntax)member;
        types.Add(type);
        // The types of a struct, of an interface and of a generic class are refused with it.
        if (!IsStruct(type) && type is not InterfaceDeclarationSyntax && type.TypeParameterList is null) {
          this._delegates.AddRange(type.Members.OfType<DelegateDeclarationSyntax>().Select(declared => (path, model, declared)));
          this.Collect(type.Members, classes, types, enums);
        }
      } else if (member is ClassDeclarationSyntax) {
        var type = (ClassDeclarationSyntax)member;
        if (type.TypeParameterList is not null)
          throw new UnsupportedException(type.TypeParameterList, "a generic class");

        classes.Add(type);
        this.Collect(type.Members, classes, types, enums);
      }
  }

  /// <summary>
  /// Chooses the host among the static classes and names the members of the others, before anything that
  /// uses one is lowered. The host's parts come last, so that its initializers may read what the others hold.
  /// </summary>
  private List<(string Path, BoundModel Model, ClassDeclarationSyntax Type)> HostLast(IReadOnlyList<(string Path, BoundModel Model, ClassDeclarationSyntax Type)> classes) {
    var symbols = classes.Select(part => part.Model.GetDeclaredSymbol(part.Type)!).ToList();
    this._staticClasses.UnionWith(symbols);
    // One inside a class that holds objects is a part of that class, and the sorts are nobody's host.
    var hosts = symbols.Where(symbol => !IsInObject(symbol) && symbol.ToDisplayString() != SortingSource.ClassName).ToList();
    this._class = hosts.Find(symbol => symbol.ToDisplayString() == this.Host) ?? hosts.Find(IsVisible) ?? hosts.FirstOrDefault();
    foreach (var symbol in this._staticClasses.Where(symbol => !this.IsHost(symbol)))
      foreach (var group in symbol.GetMembers().Where(member => member is IFieldSymbol or IPropertySymbol or IMethodSymbol { MethodKind: MethodKind.Ordinary }).GroupBy(member => member.Name)) {
        var name = this.Unused($"{symbol.Name}_{group.Key}");
        foreach (var member in group)
          this._qualified[member] = name;
      }

    return [.. classes.Zip(symbols).OrderBy(part => this.IsHost(part.Second)).Select(part => part.First)];
  }

  private bool IsHost(INamedTypeSymbol type) => SymbolEqualityComparer.Default.Equals(type, this._class);

}
