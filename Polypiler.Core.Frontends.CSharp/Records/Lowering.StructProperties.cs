using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Automatic properties of structs, which are fields, and the constructors that take their values from
/// elsewhere (#3218): one that only calls another gives the fields what that gives them.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Whether a member of a struct belongs to the struct itself, not to its values.</summary>
  private static bool IsShared(MemberDeclarationSyntax member) => member.Modifiers.Any(modifier => modifier.Kind() is SyntaxKind.StaticKeyword or SyntaxKind.ConstKeyword);

  /// <summary>Whether a property has accessors without bodies alone, and so a field behind it.</summary>
  private static bool IsAutomatic(PropertyDeclarationSyntax property)
    => property.AccessorList is { } list && list.Accessors.All(accessor => accessor.Body is null && accessor.ExpressionBody is null);

  /// <summary>Makes an automatic property a field, which nothing writes after it is made where it has no <c>set</c> or <c>init</c>.</summary>
  private void AutomaticProperty(PropertyDeclarationSyntax property, List<IrField> fields, bool readOnly) {
    RefuseExtras(property);
    var symbol = model.GetDeclaredSymbol(property)!;
    this.AddField(fields, symbol, symbol.Type, property.Type, readOnly || property.AccessorList!.Accessors.Count == 1, property.Initializer);
  }

  /// <summary>Refuses a modifier or an attribute of an automatic property that would mean something more than a field.</summary>
  private static void RefuseExtras(PropertyDeclarationSyntax property) {
    foreach (var modifier in property.Modifiers)
      if (modifier.Kind() is not (SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ReadOnlyKeyword or SyntaxKind.RequiredKeyword))
        throw new UnsupportedException(property, $"the modifier {modifier.Text} on a property");

    if (property.AttributeLists.SelectMany(list => list.Attributes).FirstOrDefault() is { } attribute)
      throw new UnsupportedException(attribute, $"the attribute [{attribute.Name}] on a property");
  }

  /// <summary>
  /// The constructors of a struct that call another, <c>: this(red, green, blue, 255)</c>. One that does nothing else
  /// gives the fields what the other gives them, with its own parameters and constants in place of the other's
  /// parameters; those that do more, or call one that does, are returned.
  /// </summary>
  private List<(IMethodSymbol Constructor, SyntaxNode Declaration)> ChainedConstructors(IEnumerable<ConstructorDeclarationSyntax> constructors) {
    var chained = constructors.ToDictionary<ConstructorDeclarationSyntax, ISymbol>(constructor => model.GetDeclaredSymbol(constructor)!, SymbolEqualityComparer.Default);
    var others = new List<(IMethodSymbol Constructor, SyntaxNode Declaration)>();
    var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
    foreach (var constructor in chained.Keys)
      Give((IMethodSymbol)constructor);

    return others;

    void Give(IMethodSymbol constructor) {
      if (!chained.TryGetValue(constructor, out var declaration) || !seen.Add(constructor))
        return;

      var target = (IMethodSymbol)model.GetSymbolInfo(declaration.Initializer!).Symbol!;
      Give(target);
      if (declaration.Body is { Statements.Count: 0 } && this.SourcesThrough(constructor, target, declaration.Initializer!) is { } sources)
        this._constructors[constructor] = sources;
      else
        others.Add((constructor, declaration));
    }
  }

  /// <summary>What a constructor gives the fields by calling another, or <see langword="null"/> where that is not each time a parameter of its own or a constant.</summary>
  private List<FieldSource>? SourcesThrough(IMethodSymbol constructor, IMethodSymbol target, ConstructorInitializerSyntax initializer) {
    if (!this._constructors.TryGetValue(target, out var sources))
      return null;

    var arguments = initializer.ArgumentList.Arguments;
    var given = target.Parameters.Select(parameter => {
      var argument = arguments.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.ValueText == parameter.Name) ?? arguments.Where(argument => argument.NameColon is null).ElementAtOrDefault(parameter.Ordinal);
      var passed = this.Map(parameter.Type, initializer);
      return (Type: passed, Source: argument is null ? new(-1, this.DefaultOf(parameter, initializer)) : this.SourceOf(argument.Expression, passed, constructor.ContainingType));
    }).ToList();
    var through = this._structs[constructor.ContainingType].Fields.Zip(sources, (field, source) => source.Parameter < 0 ? source : Through(given[source.Parameter], field.Type)).ToList();
    return given.Any(entry => entry.Source is null) || through.Contains(null) ? null : [.. through.Select(source => source!)];

    // A number that passes through a type with fewer digits, an int as a float into a double, would have to be converted twice.
    FieldSource? Through((IrType Type, FieldSource? Source) passed, IrType field) {
      if (passed.Source is not { } source)
        return null;

      if (source.Constant is { } constant)
        return new(-1, Convert(constant, field));

      var from = this.Map(constructor.Parameters[source.Parameter].Type, initializer);
      return from == passed.Type || passed.Type == field || (from.IsInteger && passed.Type.IsInteger) ? source : null;
    }
  }

  /// <summary>What a constructor may give a field or pass on as a type: one of its parameters or a constant; <see langword="null"/> for any other.</summary>
  private FieldSource? SourceOf(ExpressionSyntax expression, IrType type, INamedTypeSymbol owner) {
    var value = Bare(expression);
    if (model.GetSymbolInfo(value).Symbol is IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Constructor } constructor } parameter && SymbolEqualityComparer.Default.Equals(constructor.ContainingType, owner)) {
      var from = this.Map(parameter.Type, value);
      return from == type || (from.IsNumeric && type.IsNumeric) ? new(parameter.Ordinal, null) : null;
    }

    return model.GetConstantValue(value).HasValue ? new(-1, this.Value(value)) : null;
  }

}
