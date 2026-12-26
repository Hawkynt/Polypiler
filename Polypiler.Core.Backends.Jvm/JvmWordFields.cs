using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// The fields of BigInt that are written as a <c>long</c> (#3577): those of a class that no code outside of the module is
/// meant to name, into which every store of the module puts a <c>u64</c> made whole, as <see cref="JvmWords"/> writes the
/// words it proves and the low 64 bits where no read needs more (#3611). The IR keeps the field a <c>bigint</c>. Fields of
/// one name are one, whatever class has them.
/// </summary>
internal sealed class JvmWordFields {

  private readonly IReadOnlySet<string> _names;

  /// <summary>Finds the fields of a module by its stores.</summary>
  /// <param name="module">The module, as it is emitted.</param>
  public JvmWordFields(IrModule module) {
    var names = Internal(module);
    if (names.Count > 0)
      names.ExceptWith(module.Functions.SelectMany(function => JvmWordWalk.Statements(function.Body)).OfType<IrFieldStore>().Where(store => store.Field.Type.IsBigInt && !IsWhole(store.Value)).Select(store => store.Field.Name));
    this._names = names;
  }

  /// <summary>Whether a field is a <c>long</c>.</summary>
  public bool IsHeld(IrField field) => field.Type.IsBigInt && this._names.Contains(field.Name);

  /// <summary>Whether an expression reads such a field.</summary>
  public bool IsHeldLoad(IrExpr expression) => expression is IrFieldLoad load && this.IsHeld(load.Field);

  /// <summary>
  /// The names of the fields of BigInt that are no part of the interface of a class: each is private or internal in the
  /// source, or begins with an underscore, as JavaScript marks what others leave alone. Only a class that is no record has
  /// fields of BigInt.
  /// </summary>
  public static HashSet<string> Internal(IrModule module) => Names(module, type => type.IsBigInt, (_, field) => IsInternal(field));

  /// <summary>
  /// The names of the fields of arrays and lists of BigInt that are no part of the interface of a class, and whose type can
  /// change (#3588): not one of a struct or a record, whose value is made of its fields, not one behind a property, and
  /// none that the first value of a global names, which is not rebuilt.
  /// </summary>
  public static IReadOnlySet<string> InternalArrays(IrModule module) {
    var names = Changeable(module, JvmWordArrays.IsArray);
    return names.Count > 0 && JvmWords.Classes.CanChange(module, field => JvmWordArrays.IsArray(field.Type) && names.Contains(field.Name)) ? names : new HashSet<string>();
  }

  /// <summary>The names of the fields of BigInt that two others can stand for (#3630): as for an array, and the names of the two are free.</summary>
  public static IReadOnlySet<string> Splittable(IrModule module) {
    var names = Changeable(module, type => type.IsBigInt);
    var taken = module.Types.SelectMany(type => type.Fields).Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
    names.RemoveWhere(name => taken.Contains(name + Low) || taken.Contains(name + High) || !JvmWords.Classes.CanChange(module, field => field.Type.IsBigInt && field.Name == name));
    return names;
  }

  /// <summary>What the name of the low half of a number in two <c>long</c> ends with.</summary>
  public const string Low = "$low";

  /// <summary>What the name of the high half ends with.</summary>
  public const string High = "$high";

  /// <summary>The names of the internal fields of some types whose declaration can change.</summary>
  private static HashSet<string> Changeable(IrModule module, Func<IrType, bool> isMeant) {
    var names = Names(module, isMeant, (type, field) => type is IrClassType { IsRecord: false } owner && owner.PropertyOf(field) is null && IsInternal(field));
    names.ExceptWith(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes).OfType<IrFieldLoad>().Select(load => load.Field.Name));
    return names;
  }

  /// <summary>The names of the fields of some types of which every one is internal.</summary>
  private static HashSet<string> Names(IrModule module, Func<IrType, bool> isMeant, Func<IrTypeDeclaration, IrField, bool> isInternal) => module.Types
    .SelectMany(type => type.Fields.Where(field => isMeant(field.Type)).Select(field => (field.Name, IsInternal: isInternal(type, field))))
    .GroupBy(field => field.Name, field => field.IsInternal, StringComparer.Ordinal)
    .Where(group => group.All(isInternal => isInternal))
    .Select(group => group.Key)
    .ToHashSet(StringComparer.Ordinal);

  private static bool IsInternal(IrField field) => field.Visibility is IrVisibility.Private or IrVisibility.Internal || field.Name.StartsWith('_');

  /// <summary>The numbers a function makes for the fields it writes, which they do not need.</summary>
  public int Unmade(IrFunction function) => JvmWordWalk.Statements(function.Body).OfType<IrFieldStore>().Count(store => this.IsHeld(store.Field));

  private static bool IsWhole(IrExpr value) => value is IrConvert { Operand.Type: var type } && type == IrType.U64;

}
