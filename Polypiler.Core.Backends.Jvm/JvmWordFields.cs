using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// The fields of BigInt that are written as a <c>long</c> (#3577): those of a class that no code outside of the module is
/// meant to name, into which every store of the module puts a <c>u64</c> made whole, as <see cref="JvmWords"/> writes the
/// words it proves. The IR keeps the field a <c>bigint</c>. Fields of one name are one, whatever class has them.
/// </summary>
internal sealed class JvmWordFields {

  private readonly IReadOnlySet<string> _names;

  /// <summary>Finds the fields of a module by its stores.</summary>
  /// <param name="module">The module, as it is emitted.</param>
  public JvmWordFields(IrModule module) {
    var names = Internal(module);
    if (names.Count > 0)
      names.ExceptWith(module.Functions.SelectMany(function => JvmWordWalk.Statements(function.Body)).OfType<IrFieldStore>().Where(store => !IsWhole(store.Value)).Select(store => store.Field.Name));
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
  public static HashSet<string> Internal(IrModule module) => module.Types.SelectMany(type => type.Fields)
    .Where(field => field.Type.IsBigInt)
    .GroupBy(field => field.Name, IsInternal, StringComparer.Ordinal)
    .Where(group => group.All(isInternal => isInternal))
    .Select(group => group.Key)
    .ToHashSet(StringComparer.Ordinal);

  private static bool IsInternal(IrField field) => field.Visibility is IrVisibility.Private or IrVisibility.Internal || field.Name.StartsWith('_');

  /// <summary>The numbers a function makes for the fields it writes, which they do not need.</summary>
  public int Unmade(IrFunction function) => JvmWordWalk.Statements(function.Body).OfType<IrFieldStore>().Count(store => this.IsHeld(store.Field));

  private static bool IsWhole(IrExpr value) => value is IrConvert { Operand.Type: var type } && type == IrType.U64;

}
