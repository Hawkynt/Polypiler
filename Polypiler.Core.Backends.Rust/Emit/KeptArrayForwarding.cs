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
/// object's variable is assigned again or captured by a closure. An array the block gives to another place as well, another
/// field or a list, and writes from there on stays the variable's: each place has a vector of its own, so a write through the
/// one field would not reach the other, and the writer refuses it by name (#3747).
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
            || !Steady(function, array) || !Steady(function, owner) || GivenElsewhereAndWritten(statements.Skip(index + 1), array, field))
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

  /// <summary>
  /// Whether statements give an array to a second place that keeps it - a field, a row, a variable of the module or a
  /// collection, itself or through a variable that names it - and write it there or later, as <c>p.k3 = a; a[1] = v;</c> after
  /// <c>const p = new Parts(a, b, c)</c> does (#3747). A use that is no plain read may write.
  /// </summary>
  private static bool GivenElsewhereAndWritten(IEnumerable<IrStmt> later, IrLocal array, IrField field) {
    var names = new HashSet<IrLocal>(ReferenceEqualityComparer.Instance) { array };
    bool Names(IrExpr? value) => value is IrLocalRef { Local: var local } && names.Contains(local) || value is IrFieldLoad load && load.Field == field
      || value is IrConditional choice && (Names(choice.WhenTrue) || Names(choice.WhenFalse)) || value is IrBlockValue { Value: var inner } && Names(inner);

    var given = false;
    foreach (var statement in later) {
      var inside = IrClosures.Within(statement).ToList();
      foreach (var naming in inside)
        if (naming is IrDeclare { Local: var declared, Initializer: var initial } && Names(initial))
          names.Add(declared);
        else if (naming is IrAssign { Local: var assigned, Value: var value } && Names(value))
          names.Add(assigned);

      given |= inside.Exists(one => one is IrFieldStore { Value: var kept } && Names(kept) || one is IrStore { Value: var row } && Names(row)
        || one is IrGlobalAssign { Value: var global } && Names(global)
        || IrTree.Expressions(one).SelectMany(IrTree.Nodes).Any(node => node is IrCollection collection && collection.Arguments.Any(Names)
          || node is IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } row && row.Arguments.Any(Names)));
      if (given && inside.Exists(one => MayWrite(one, Names)))
        return true;
    }

    return false;
  }

  /// <summary>Whether a statement uses an array a test names other than to read it, to give it to a place or to name it.</summary>
  private static bool MayWrite(IrStmt statement, Func<IrExpr?, bool> names) {
    var nodes = IrTree.Expressions(statement).SelectMany(IrTree.Nodes).ToList();
    return statement is IrStore { Array: var stored } && names(stored)
      || nodes.Exists(node => node switch {
        IrStep { Target: IrArrayLoad load } => names(load.Array),
        IrIntrinsic { Op: not (IrIntrinsicOp.ArrayOf or IrIntrinsicOp.ViewOf) } intrinsic => intrinsic.Arguments.Any(names),
        IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Type.IsWritableSequence: true } view => names(view.Arguments[0]),
        IrCall call => call.Arguments.Any(names),
        IrMethodCall method => method.Arguments.Any(names),
        IrNew creation => creation.Arguments.Any(names),
        _ => false
      });
  }

}
