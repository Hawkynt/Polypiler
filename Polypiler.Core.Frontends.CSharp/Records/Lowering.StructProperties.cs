using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Automatic properties of structs, which are fields, and the constructors that take their values from
/// elsewhere (#3218): the positional one of a record struct, whose properties may be written out with a value of
/// their own, and one that only calls another.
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
    if (property.Initializer is { } initializer && property.Parent is not RecordDeclarationSyntax { ParameterList: not null })
      throw new UnsupportedException(initializer, "a property initializer of a struct");

    var symbol = model.GetDeclaredSymbol(property)!;
    this.AddField(fields, symbol, symbol.Type, property.Type, readOnly || property.AccessorList!.Accessors.Count == 1);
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
  /// Where the positional constructor of a record struct takes each field from: the parameter of its name, what
  /// the initializer of a property written out names, or zero for a field without either.
  /// </summary>
  private List<FieldSource> PositionalSources(TypeDeclarationSyntax type, INamedTypeSymbol symbol, List<IrField> fields) {
    var parameters = type.ParameterList!.Parameters.Select(parameter => parameter.Identifier.ValueText).ToList();
    var written = type.Members.OfType<PropertyDeclarationSyntax>().ToDictionary(property => property.Identifier.ValueText);
    var sources = new List<FieldSource>();
    foreach (var field in fields)
      if (written.GetValueOrDefault(field.Name) is { Initializer.Value: var value })
        sources.Add(this.SourceOf(value, field.Type, symbol) ?? throw new UnsupportedException(value, "a property initializer of a struct that is neither a parameter nor a constant"));
      else if (!written.ContainsKey(field.Name) && parameters.IndexOf(field.Name) is var position and >= 0)
        sources.Add(new(position, null));
      else if (field.Type.IsNumeric || field.Type == IrType.Bool)
        sources.Add(new(-1, new IrConst(field.Type, 0)));
      else
        throw new UnsupportedException(type, $"a member of the type {field.Type} of a record struct without a value");

    return sources;
  }

  /// <summary>
  /// The constructors of a struct that only call another, <c>: this(red, green, blue, 255)</c>: each gives the
  /// fields what the other gives them, with its own parameters and constants in place of the other's parameters.
  /// </summary>
  private void ChainedConstructors(TypeDeclarationSyntax type) {
    var chained = type.Members.OfType<ConstructorDeclarationSyntax>().Where(constructor => constructor.Initializer is not null).ToDictionary<ConstructorDeclarationSyntax, ISymbol>(constructor => model.GetDeclaredSymbol(constructor)!, SymbolEqualityComparer.Default);
    foreach (var constructor in chained.Keys)
      Give((IMethodSymbol)constructor);

    void Give(IMethodSymbol constructor) {
      if (this._constructors.ContainsKey(constructor))
        return;

      var declaration = chained[constructor];
      var initializer = declaration.Initializer!;
      var target = (IMethodSymbol)model.GetSymbolInfo(initializer).Symbol!;
      if (target.IsImplicitlyDeclared || declaration.ExpressionBody is not null || declaration.Body!.Statements.Count > 0)
        throw new UnsupportedException(declaration, "a constructor that calls another and does more");

      Give(target);
      var arguments = initializer.ArgumentList.Arguments;
      var given = target.Parameters.Select(parameter => {
        var argument = arguments.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.ValueText == parameter.Name) ?? arguments.Where(argument => argument.NameColon is null).ElementAtOrDefault(parameter.Ordinal);
        var passed = this.Map(parameter.Type, initializer);
        return (Type: passed, Source: argument is null ? new(-1, this.DefaultOf(parameter, initializer))
          : this.SourceOf(argument.Expression, passed, constructor.ContainingType) ?? throw new UnsupportedException(argument, "a constructor with logic beyond giving each field a parameter or a constant"));
      }).ToList();
      var fields = this._structs[constructor.ContainingType].Fields;
      this._constructors[constructor] = [.. this._constructors[target].Select((source, index) => source.Parameter < 0 ? source : Through(given[source.Parameter], fields[index].Type, constructor, declaration))];
    }

    // A number that passes through a type with fewer digits, an int as a float into a double, would have to be converted twice.
    FieldSource Through((IrType Type, FieldSource Source) given, IrType field, IMethodSymbol constructor, SyntaxNode node) {
      if (given.Source.Constant is { } constant)
        return new(-1, Convert(constant, field));

      var from = this.Map(constructor.Parameters[given.Source.Parameter].Type, node);
      return from == given.Type || given.Type == field || (from.IsInteger && given.Type.IsInteger)
        ? given.Source
        : throw new UnsupportedException(node, $"a parameter that becomes {given.Type} and then {field}");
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
