using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>s with { F = v }</c> (#4525): a struct made of the fields of <c>s</c> with <c>v</c> for <c>F</c>, or an object
/// of a class whose primary constructor takes all its fields. C# copies <c>s</c> first and then evaluates the entries in
/// the order of the source; where the fields stand in another order and that could be told, all of it is taken in
/// front of the statement.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>A <c>with</c> expression as a value.</summary>
  private IrExpr Copy(WithExpressionSyntax copy, IrType type) {
    if (this._stepped.TryGetValue(copy, out var made))
      return made;

    var effects = this.EffectsOf(copy);
    var isPlain = this.IsCopiedInPlace(copy, type, effects);
    var source = this.Value(copy.Expression);
    var written = this.Entries(copy.Initializer);
    // The first field, where it is kept, evaluates the record, and the entries follow in their order.
    if (!isPlain && (source is IrLocalRef || written.Exists(entry => entry.Field == FieldsOf(type)[0]) || !this.IsInOrder(copy, type, effects)))
      throw new UnsupportedException(copy, "a with expression whose record or entries have an effect, where they cannot be evaluated in front of the statement");

    var entries = written.ToDictionary(entry => entry.Field, entry => entry.Value);
    var (first, again) = isPlain ? (source, source) : this.Bound(source);
    return this.CopyOf(type, copy, field => {
      if (entries.TryGetValue(field, out var value))
        return Convert(this.Value(value), field.Type);

      var record = first;
      first = again;
      return new IrFieldLoad(record, field);
    });
  }

  /// <summary>Makes the copy a <c>with</c> expression is in front of the statement that begins with <paramref name="root"/>, where C# evaluates it first and it cannot stand as it is.</summary>
  private void CopyInFrontOf(WithExpressionSyntax copy, ExpressionSyntax root, List<IrStmt> into) {
    var type = this.Map(model.GetTypeInfo(copy).Type, copy);
    var effects = this.EffectsOf(copy);
    if (this.IsCopiedInPlace(copy, type, effects) || !this.RunsFirst(copy, root, effects))
      return;

    var entries = this.Entries(copy.Initializer);
    var outer = this._moving;
    this._moving = effects.Variables;
    var source = this.Once(this.Value(copy.Expression), into);
    var values = new Dictionary<IrField, IrExpr>();
    // The fields of an object may change before they are read, and there may be none.
    if (type.IsObject)
      foreach (var field in type.ClassType!.Fields.Where(field => entries.All(entry => entry.Field != field)))
        values[field] = this.Once(new IrFieldLoad(source, field), into);

    if (type.IsObject && values.Count == 0 && FieldsOf(type) is [var any, ..])
      into.Add(new IrExprStmt(new IrFieldLoad(source, any)));

    foreach (var (field, value) in entries)
      values[field] = this.Once(Convert(this.Value(value), field.Type), into);

    this._moving = outer;
    this._stepped[copy] = this.CopyOf(type, copy, field => values.TryGetValue(field, out var value) ? value : new IrFieldLoad(source, field));
  }

  /// <summary>Whether a copy may be made field by field where it stands: the record is a variable or a part of one the entries leave alone, and no order can be told.</summary>
  private bool IsCopiedInPlace(WithExpressionSyntax copy, IrType type, Effects effects) {
    // Where an object keeps none of its fields, nothing would ask whether there is one.
    if (!IsPart(copy.Expression) || type.IsObject && copy.Initializer.Expressions.Count == FieldsOf(type).Count)
      return false;

    var isQuiet = !effects.Any && effects.Variables.Count == 0;
    // An object that is not there traps before an entry does anything.
    return (isQuiet || !type.IsObject || !this.Entries(copy.Initializer).Exists(entry => entry.Field == FieldsOf(type)[0])) && this.IsInOrder(copy, type, effects);

    bool IsPart(ExpressionSyntax place) => Bare(place) switch {
      ThisExpressionSyntax => !effects.Any,
      IdentifierNameSyntax name when this.VariableOf(name) is { } variable => !variable.IsReference && !effects.Variables.Contains(variable),
      // A variable of a pattern further to the left, which is not lowered yet.
      IdentifierNameSyntax name => model.GetSymbolInfo(name).Symbol is ILocalSymbol,
      MemberAccessExpressionSyntax member when this.IsStructValue(member.Expression) && !this.IsComputed(member) && this.FieldOf(member) is not null => IsPart(member.Expression),
      _ => false
    };
  }

  /// <summary>Whether evaluating the entries of a copy in the order of the fields is as good as in that of the source.</summary>
  private bool IsInOrder(WithExpressionSyntax copy, IrType type, Effects effects) {
    var fields = FieldsOf(type).ToList();
    var positions = this.Entries(copy.Initializer).ConvertAll(entry => fields.IndexOf(entry.Field));
    return positions.SequenceEqual(positions.Order()) || copy.Initializer.Expressions.All(entry => this.IsStill(((AssignmentExpressionSyntax)entry).Right, effects));
  }

  private static IReadOnlyList<IrField> FieldsOf(IrType type) => type.IsStruct ? type.StructType!.Fields : type.ClassType!.Fields;

  /// <summary>The struct or the object made of a value for each field, in the order of the fields.</summary>
  private IrExpr CopyOf(IrType type, WithExpressionSyntax copy, System.Func<IrField, IrExpr> valueOf) {
    if (type.IsStruct)
      return new IrStructNew(type, [.. type.StructType!.Fields.Select(valueOf)]);

    var fields = this.TakenByConstructor(type, copy);
    return new IrNew(type, this.CreatorOf(fields.Constructor, copy), [.. fields.Taken.Select(valueOf)]);
  }

  /// <summary>The primary constructor of a record and the field each parameter gives its value; a record with more to it than those is refused.</summary>
  private (IMethodSymbol Constructor, List<IrField> Taken) TakenByConstructor(IrType type, WithExpressionSyntax copy) {
    var symbol = (INamedTypeSymbol)model.GetTypeInfo(copy).Type!;
    var primary = symbol.InstanceConstructors.FirstOrDefault(constructor => constructor.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() is RecordDeclarationSyntax));
    var isCopiedByHand = symbol.InstanceConstructors.Any(constructor => !constructor.IsImplicitlyDeclared && constructor.Parameters is [{ Type: var other }] && SymbolEqualityComparer.Default.Equals(other, symbol));
    var fields = (primary?.Parameters ?? []).Select(parameter => symbol.GetMembers(parameter.Name).FirstOrDefault(member => member.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() is ParameterSyntax)))
      .Select(member => member is null ? null : this._fields.GetValueOrDefault(member)).ToList();
    return primary is { Parameters.IsEmpty: false } && !isCopiedByHand && fields.Count == type.ClassType!.Fields.Count && !fields.Contains(null)
      ? (primary, [.. fields.OfType<IrField>()])
      : throw new UnsupportedException(copy, $"a with expression of {symbol.Name}, which is not made of the fields its primary constructor takes");
  }

}
