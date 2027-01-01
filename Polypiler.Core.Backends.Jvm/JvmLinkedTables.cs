using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// Finds the collections whose loops may change them (#3078). An iterator of <c>LinkedHashMap</c> does not go on after a
/// change, so a value of such a type is a table of linked entries. So is one of a .NET type a key is removed from and a loop
/// walks (#3076): the next key takes the slot of the removed one, where a <c>LinkedHashMap</c> puts it last. Every other one
/// stays a <c>LinkedHashMap</c> or <c>LinkedHashSet</c>. A list of references a checked loop may change counts its changes
/// (#3077); every other one stays an <c>ArrayList</c>.
/// </summary>
internal static class JvmLinkedTables {

  /// <summary>What a piece of code may change itself, and the functions it may run.</summary>
  /// <param name="Types">The types of the collections it changes.</param>
  /// <param name="RunsUnknown">Whether it runs code nothing is known of: a function value, a method of an interface, a lazy sequence.</param>
  /// <param name="Reached">The functions of the module it runs.</param>
  private sealed record Changes(HashSet<IrType> Types, bool RunsUnknown, HashSet<string> Reached);

  /// <summary>
  /// The types of the maps and sets a loop over which may change a collection of the same type, or finds slots used again, and
  /// those of the lists of references a checked loop over which may change one.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <returns>The types; empty for most modules.</returns>
  public static HashSet<IrType> Of(IrModule module) {
    var loops = module.Functions.SelectMany(function => Statements(function.Body)).OfType<IrForEachCollection>()
      .Where(loop => !loop.Collection.Type.IsList || loop.Mode == EnumerationMode.Checked && !JvmTypeMapper.IsJvmPrimitive(loop.Collection.Type.Element!)).ToList();
    if (loops.Count == 0)
      return [];

    var functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    var overrides = module.Types.OfType<IrClassType>().SelectMany(type => type.Methods).ToLookup(method => method.Root, ReferenceEqualityComparer.Instance);
    var known = new Dictionary<string, Changes>(StringComparer.Ordinal);

    // An abstract method and the constructor of an exception of the library have no body in the module, and change nothing.
    Changes OfFunction(string name) {
      if (!known.TryGetValue(name, out var changes))
        known[name] = changes = functions.TryGetValue(name, out var function) ? OfBlock(function.Body, overrides) : new([], false, []);

      return changes;
    }

    bool MayChange(IrForEachCollection loop) {
      var body = OfBlock(loop.Body, overrides);
      var seen = new HashSet<string>(body.Reached, StringComparer.Ordinal);
      var open = new Queue<string>(seen);
      while (!body.RunsUnknown && !body.Types.Contains(loop.Collection.Type)) {
        if (!open.TryDequeue(out var next))
          return false;

        body = OfFunction(next);
        foreach (var name in body.Reached.Where(seen.Add))
          open.Enqueue(name);
      }

      return true;
    }

    var reused = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrCollection>()
      .Where(operation => operation.Op is IrCollectionOp.MapRemove or IrCollectionOp.SetRemove).Select(operation => operation.Arguments[0].Type)
      .Where(type => type.Order == MapOrder.SlotReuse).ToHashSet();
    return [.. loops.Where(loop => reused.Contains(loop.Collection.Type) || MayChange(loop)).Select(loop => loop.Collection.Type)];
  }

  private static Changes OfBlock(IrBlock block, ILookup<object?, IrMethod> overrides) {
    var types = new HashSet<IrType>();
    var reached = new HashSet<string>(StringComparer.Ordinal);
    // Where an iterator function yields, its consumer runs (#4400).
    var runsUnknown = Statements(block).Any(statement => statement is IrForEachSequence or IrYield or IrYieldFrom or IrUsing);
    foreach (var node in IrTree.Nodes(block))
      switch (node) {
        case IrCollection operation when IrCollections.Mutates(operation.Op):
          types.Add(operation.Arguments[0].Type);
          break;
        case IrCall call:
          reached.Add(call.Function);
          break;
        case IrNew created:
          reached.Add(created.Constructor.Function);
          break;
        case IrMethodCall { Kind: IrMethodCallKind.Virtual } call:
          reached.UnionWith(overrides[call.Method.Root].Select(method => method.Function));
          break;
        case IrMethodCall { Kind: not IrMethodCallKind.Interface } call:
          reached.Add(call.Method.Function);
          break;
        case IrMethodCall or IrInvoke or IrSequence or IrAwait:
          runsUnknown = true;
          break;
      }

    return new(types, runsUnknown, reached);
  }

  /// <summary>Every statement of a block, those of its blocks and of the lambdas it makes included.</summary>
  internal static IEnumerable<IrStmt> Statements(IrBlock block)
    => block.Statements.SelectMany(statement => IrTree.Blocks(statement)
        .Concat(IrTree.Expressions(statement).SelectMany(IrTree.Nodes).OfType<IrLambda>().Select(lambda => lambda.Body))
        .SelectMany(Statements).Prepend(statement));

}
