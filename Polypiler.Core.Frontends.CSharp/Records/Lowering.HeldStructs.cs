using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Read-only structs with a field no struct of the IR holds (#4417), <c>readonly record struct PngChunk(string Type, byte[] Data)</c>:
/// a text, a memory, an object, a collection. Nothing writes a field of one, so a copy and the original are never told
/// apart, and the struct is a class of the module. What would tell it from a value is refused by name, as it is of a
/// tuple (<c>Lowering.HeldTuples.cs</c>): its default value, and one that may be absent.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The structs that are classes of the module.</summary>
  private readonly HashSet<INamedTypeSymbol> _heldStructs = new(SymbolEqualityComparer.Default);

  /// <summary>Moves the structs that have to be classes from the structs of the files to their classes.</summary>
  private void HoldStructs(List<(string Path, BoundModel Model, TypeDeclarationSyntax Type)> structs, List<(string Path, BoundModel Model, TypeDeclarationSyntax Type)> objects) {
    var candidates = structs.Where(part => IsReadOnlyValue(part.Type)).ToDictionary(part => part, part => part.Model.GetDeclaredSymbol(part.Type)!);
    // A struct that holds one of them is one itself.
    for (var isNew = true; isNew;) {
      isNew = false;
      foreach (var (part, symbol) in candidates)
        if (FieldTypes(symbol).Any(this.NeedsClass) && this._heldStructs.Add(symbol)) {
          structs.Remove(part);
          objects.Add(part);
          isNew = true;
        }
    }
  }

  /// <summary>Whether a struct can be a class: read-only, in one part, without a base, a layout, type parameters, types, operators or indexers of its own.</summary>
  private static bool IsReadOnlyValue(TypeDeclarationSyntax type)
    => type is { TypeParameterList: null, AttributeLists.Count: 0 } and not StructDeclarationSyntax { ParameterList: not null } && type.Modifiers.Any(SyntaxKind.ReadOnlyKeyword)
      && !type.Modifiers.Any(modifier => modifier.Kind() is SyntaxKind.RefKeyword or SyntaxKind.PartialKeyword)
      && type.Members.All(member => member is FieldDeclarationSyntax or PropertyDeclarationSyntax or MethodDeclarationSyntax or ConstructorDeclarationSyntax);

  /// <summary>Whether a class holds a field of a type and no struct of the IR does.</summary>
  private bool NeedsClass(ITypeSymbol type) => IsHeldByClassesOnly(type) || type switch {
    IArrayTypeSymbol => false,
    { IsReferenceType: true } => true,
    INamedTypeSymbol named => this._heldStructs.Contains(named),
    _ => false
  };

  /// <summary>Whether a type is the class made for a struct.</summary>
  private bool IsHeldStruct(IrType type) => type.ClassType is { } owner && this._heldStructs.Any(held => this._classes.GetValueOrDefault(held) == owner);

  /// <summary>Whether a type is a class that stands for a value of C#, a tuple or a struct, which is never <c>null</c> there.</summary>
  private bool IsHeldValue(IrType type) => this.IsHeldTuple(type) || this.IsHeldStruct(type);

  /// <summary>What C# calls a type that is a class standing for a value.</summary>
  private string HeldKind(IrType type) => this.IsHeldTuple(type) ? "tuple" : "struct";

}
