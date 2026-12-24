using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// An array handed to a constructor that keeps it in a field, <c>const g = new Grammar(symbol); ... symbol[i] = v;</c>:
/// after the construction the variable and the field name the one array, so the uses of the variable that follow read
/// and write the field instead, <c>g.symbol[i] = v</c> (compression/repair.js). Rust copies the array into the field's
/// vector; with every later use going through the field there is one vector left, and the variable is given away at the
/// construction. Only where the constructor stores the parameter into the field as one of its own statements, nothing
/// else in the module stores the field, the variable is declared in the block of the construction and neither it nor the
/// object's variable is assigned again or captured by a closure.
/// </summary>
internal static class KeptArrayForwarding {

  /// <summary>The module with the uses of kept arrays after their construction read through the field that keeps them.</summary>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var kept = Kept(module);
    if (kept.Count == 0)
      return module;

    var functions = module.Functions.Select(function => function with { Body = Block(function.Body, function, kept) }).ToList();
    return functions.Zip(module.Functions).All(pair => ReferenceEquals(pair.First.Body, pair.Second.Body)) ? module : module with { Functions = functions };
  }

  /// <summary>Per constructor function, the positions of its arguments it keeps and the field each goes to.</summary>
  private static Dictionary<string, List<(int Position, IrField Field)>> Kept(IrModule module) {
    var stores = module.Functions.SelectMany(function => IrClosures.Within(function.Body))
      .OfType<IrFieldStore>().GroupBy(store => store.Field).ToDictionary(group => group.Key, group => group.Count());
    var constructors = module.Types.OfType<IrClassType>().SelectMany(type => type.Constructors).Select(constructor => constructor.Function).ToHashSet(StringComparer.Ordinal);
    var kept = new Dictionary<string, List<(int, IrField)>>(StringComparer.Ordinal);
    foreach (var function in module.Functions.Where(function => constructors.Contains(function.Name) && function.Parameters.Count > 1)) {
      var self = function.Parameters[0];
      var assigned = IrClosures.Within(function.Body).OfType<IrAssign>().Select(assign => assign.Local).ToHashSet();
      foreach (var statement in function.Body.Statements)
        if (statement is IrFieldStore { Target: IrLocalRef { Local: var target }, Field: { Type.IsArray: true } field, Value: IrLocalRef { Local: var parameter } }
            && ReferenceEquals(target, self) && field.Type == parameter.Type && !assigned.Contains(parameter) && !ReferenceEquals(parameter, self)
            && function.Parameters.Contains(parameter) && stores[field] == 1) {
          if (!kept.TryGetValue(function.Name, out var positions))
            kept[function.Name] = positions = [];
          positions.Add((function.Parameters.ToList().IndexOf(parameter) - 1, field));
        }
    }

    return kept;
  }

  private static IrBlock Block(IrBlock block, IrFunction function, Dictionary<string, List<(int Position, IrField Field)>> kept) {
    var statements = block.Statements.Select(statement => {
      var blocks = IrTree.Blocks(statement);
      return blocks.Count == 0 ? statement
        : statement is IrBlock inner ? Block(inner, function, kept)
        : IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(nested => Block(nested, function, kept))]);
    }).ToList();

    for (var index = 0; index < statements.Count; ++index) {
      if (statements[index] is not IrDeclare { Local: var owner, Initializer: IrNew { Constructor.Function: var constructor, Arguments: var arguments } }
          || !kept.TryGetValue(constructor, out var positions))
        continue;

      foreach (var (position, field) in positions) {
        if (position >= arguments.Count || arguments[position] is not IrLocalRef { Local: var array } || array.Type != field.Type
            || !statements.Take(index).Any(statement => statement is IrDeclare { Local: var declared } && ReferenceEquals(declared, array))
            || !Steady(function, array) || !Steady(function, owner))
          continue;

        var through = new IrFieldLoad(new IrLocalRef(owner), field);
        for (var next = index + 1; next < statements.Count; ++next)
          statements[next] = AliasSpecialization.Rewrite(new IrBlock([statements[next]]),
            node => node is IrLocalRef { Local: var named } && ReferenceEquals(named, array) ? through : node).Statements[0];
      }
    }

    return statements.SequenceEqual(block.Statements, ReferenceEqualityComparer.Instance) ? block : new IrBlock(statements);
  }

  /// <summary>Whether a function never assigns a variable again and no closure of it captures the variable.</summary>
  private static bool Steady(IrFunction function, IrLocal local)
    => !IrClosures.Within(function.Body).Any(statement => statement is IrAssign { Local: var assigned } && ReferenceEquals(assigned, local)
      || IrTree.Expressions(statement).SelectMany(IrTree.Nodes).Any(node => node is IrLambda lambda && lambda.Captures.Contains(local)));

}
