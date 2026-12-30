using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The <c>static readonly</c> tables of constants that are used as a whole (#3080). One that is only
/// copied or read through a read-only view stays a constant of the module. One whose array itself is
/// handed on - passed, returned, assigned, made a row - is an array of the module, made once: every
/// name it gets is a name of that array, as in C#.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The <c>static</c> arrays that some expression hands on as an array.</summary>
  private readonly HashSet<ISymbol> _handedOnTables = new(SymbolEqualityComparer.Default);

  private void FindHandedOnTables(IEnumerable<(string Path, BoundModel Model, CompilationUnitSyntax Root)> parts) {
    foreach (var (_, semantics, root) in parts)
      foreach (var name in root.DescendantNodes().OfType<IdentifierNameSyntax>())
        if (semantics.GetSymbolInfo(name).Symbol is IFieldSymbol { IsStatic: true, Type: IArrayTypeSymbol } field && IsHandedOn(semantics, name))
          this._handedOnTables.Add(field);
  }

  /// <summary>Whether a name of an array stands for the array itself, not for its elements, its length, a copy or a read-only view of it.</summary>
  private static bool IsHandedOn(BoundModel semantics, IdentifierNameSyntax name) {
    ExpressionSyntax array = name.Parent is MemberAccessExpressionSyntax qualified && qualified.Name == name ? qualified : name;
    while (array.Parent is ParenthesizedExpressionSyntax parenthesized)
      array = parenthesized;

    return array.Parent switch {
      // Contains of a span is lowered as the search of LINQ, which takes the array.
      MemberAccessExpressionSyntax { Name.Identifier.Text: "Contains", Parent: InvocationExpressionSyntax } => true,
      _ when IsReadOnlyView(semantics.GetTypeInfo(array).ConvertedType) => false,
      CastExpressionSyntax cast when IsReadOnlyView(semantics.GetTypeInfo(cast).Type) => false,
      ElementAccessExpressionSyntax or ForEachStatementSyntax or SpreadElementSyntax => false,
      MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax call } => !ReadsOnly(semantics, call, null),
      MemberAccessExpressionSyntax => false,
      ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax call } list } argument => !ReadsOnly(semantics, call, list.Arguments.IndexOf(argument)),
      ArgumentSyntax { Parent: ArgumentListSyntax { Parent: BaseObjectCreationExpressionSyntax creation } } => !(CollectionName(semantics.GetTypeInfo(creation).Type) is "List`1" or "HashSet`1" && HasViews(((IArrayTypeSymbol)semantics.GetTypeInfo(array).Type!).ElementType)),
      _ => true
    };
  }

  /// <summary>Whether a call only reads the elements of an array that is its receiver (no position) or an argument of it.</summary>
  private static bool ReadsOnly(BoundModel semantics, InvocationExpressionSyntax call, int? position) {
    // nameof has no symbol, and evaluates nothing.
    if (semantics.GetSymbolInfo(call).Symbol is not IMethodSymbol method)
      return true;

    var isFirst = position is null or 0;
    return (method.ContainingType.ToDisplayString(), method.Name) switch {
      ("System.Array", "Copy") or ("System.Buffer", "BlockCopy") => isFirst,
      ("System.Array", "CopyTo" or "GetLength") => position is null,
      ("System.MemoryExtensions", "CopyTo") => isFirst,
      ("System.MemoryExtensions", "AsSpan" or "AsMemory") => IsReadOnlyView(semantics.GetTypeInfo(call).ConvertedType),
      (LinqClass, "ToArray") => HasViews(method.TypeArguments[0]),
      ("System.BitConverter", "TryWriteBytes") => false,
      ("System.BitConverter" or "System.ArgumentNullException" or "System.IO.MemoryStream", _) => true,
      _ => method is { Name: "AddRange", ContainingType.Name: "List" }
    };
  }

  /// <summary>Whether a type is a view nothing can be written through.</summary>
  private static bool IsReadOnlyView(ITypeSymbol? type)
    => type is INamedTypeSymbol named && ViewKind(named) is IrTypeKind.ReadOnlySpan or IrTypeKind.ReadOnlyMemory;

  /// <summary>Whether the IR has views of an element type: those of the numbers.</summary>
  private static bool HasViews(ITypeSymbol element)
    => element.SpecialType is >= SpecialType.System_SByte and <= SpecialType.System_UInt64 or SpecialType.System_Single or SpecialType.System_Double;

  /// <summary>The constant table of numbers an expression names, or <see langword="null"/> for any other expression.</summary>
  private IrConstRef? TableOf(ExpressionSyntax expression)
    => model.GetSymbolInfo(Bare(expression)).Symbol is IFieldSymbol { Type: IArrayTypeSymbol { ElementType: var element } } field && HasViews(element) && this._constants.ContainsKey(field)
      ? (IrConstRef)this.Read(expression)
      : null;

  /// <summary>A constant table as a read-only view of its elements, which is all of it that is a value.</summary>
  private static IrExpr Viewed(IrConstRef table) => ToView(table, IrType.ReadOnlySpan(table.Type.Element!));

  /// <summary>
  /// The global of a table of constants that another class declares further on, made when it is first
  /// named: .NET initialises that class before the field is read. A field of the same class declared
  /// later still holds <c>null</c>.
  /// </summary>
  private bool TableOfAnotherClass(ISymbol field, [NotNullWhen(true)] out IrGlobal? global) {
    global = null;
    if (!this._handedOnTables.Contains(field) || SymbolEqualityComparer.Default.Equals(field.ContainingType, this._initializing?.ContainingType))
      return false;

    var declared = this._state.First(state => SymbolEqualityComparer.Default.Equals(state.Symbol, field));
    if (declared.Variable.Initializer is not { Value: var written } || IsComputed(declared.Model, written))
      return false;

    var (reader, file, semantics) = (this._initializing, path, model);
    this.Global(declared);
    (this._initializing, path, model) = (reader, file, semantics);
    return this._globals.TryGetValue(field, out global);
  }

}
