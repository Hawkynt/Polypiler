using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// Whether the memory fields of a module's objects always hold a memory somebody gave them (#4920). One nothing was stored into is
/// an empty memory, but an array field nothing was stored into holds none, so an array may stand for the memory only where every
/// constructor stores the field before anything can read it.
/// </summary>
internal sealed class StoredMemories {

  private readonly Dictionary<string, IrFunction> _constructors;

  private StoredMemories(IrModule module) {
    var names = module.Types.OfType<IrClassType>().SelectMany(type => type.Constructors).Select(constructor => constructor.Function).ToHashSet();
    this._constructors = module.Functions.Where(function => names.Contains(function.Name)).ToDictionary(function => function.Name);
  }

  /// <summary>Whether every constructor of every class with a memory in a field stores it first.</summary>
  public static bool All(IrModule module) {
    var stored = new StoredMemories(module);
    return module.Types.OfType<IrClassType>().All(type => type.Fields.Where(field => field.Type.IsMemory)
      .All(field => type.Constructors.All(constructor => stored.Stores(constructor.Function, field, []) == true)));
  }

  /// <summary>
  /// Whether a constructor stores a field before anything reads it: <see langword="true"/> where it does, <see langword="false"/>
  /// where something may read it or the constructor may end before, <see langword="null"/> where it ends with the field neither read nor stored.
  /// </summary>
  private bool? Stores(string name, IrField field, HashSet<string> entered) {
    if (!entered.Add(name) || !this._constructors.TryGetValue(name, out var constructor))
      return false;

    var created = constructor.Parameters[0];
    foreach (var statement in constructor.Body.Statements) {
      // Another constructor of the same object, the base's or the one this one chains to.
      if (statement is IrExprStmt { Expression: IrCall { Arguments: [IrLocalRef { Local: var given }, ..] } call } && ReferenceEquals(given, created)
          && call.Arguments.Skip(1).All(argument => !IrTree.Nodes(argument).Any(node => Names(node, created)))) {
        if (this.Stores(call.Function, field, entered) is { } known)
          return known;
        continue;
      }

      if (Reads(statement, created, field) || IrClosures.Within(statement).Any(inner => inner is IrReturn))
        return false;
      if (statement is IrFieldStore store && ReferenceEquals(store.Field, field) && Names(store.Target, created))
        return true;
    }

    return null;
  }

  /// <summary>Whether a statement reads a field of the new object, or gives the object to something that may.</summary>
  private static bool Reads(IrStmt statement, IrLocal created, IrField field) {
    var nodes = IrTree.Nodes(statement).ToList();
    var inPlace = nodes.OfType<IrFieldLoad>().Where(load => !ReferenceEquals(load.Field, field)).Select(load => load.Target)
      .Concat(IrClosures.Within(statement).OfType<IrFieldStore>().Select(store => store.Target)).ToHashSet(ReferenceEqualityComparer.Instance);
    return nodes.Any(node => Names(node, created) && !inPlace.Contains(node));
  }

  private static bool Names(IrExpr node, IrLocal local) => node is IrLocalRef { Local: var named } && ReferenceEquals(named, local);

}
