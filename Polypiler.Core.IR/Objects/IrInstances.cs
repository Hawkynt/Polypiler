using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// When the one instance of a class (<see cref="IrClassType.Instance"/>) is made (#3967): on the first
/// read of its global, as a Kotlin <c>object</c> is, and never where nothing reads it. The statements the
/// module's initializer begins with say how each instance is made; they are no effect of loading the
/// module. <see cref="IrInterpreter"/> follows the rule, and so does a target whose classes make their
/// static members on first use. For any other target <see cref="ByFunctions"/> writes the rule out.
/// </summary>
public static class IrInstances {

  /// <summary>The statements at the start of the module's initializer that say how the instances of its classes are made.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The statements; none for a module without such classes, or whose functions make the instances.</returns>
  public static IReadOnlyList<IrGlobalAssign> Creations(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    if (module.InstancesByFunctions || module.Initializer is null)
      return [];

    var instances = module.Types.OfType<IrClassType>().Select(type => type.Instance).OfType<IrGlobal>().ToHashSet();
    if (instances.Count == 0 || module.Functions.FirstOrDefault(function => function.Name == module.Initializer) is not { } initializer)
      return [];

    return [.. initializer.Body.Statements.TakeWhile(statement => statement is IrGlobalAssign { Value: IrNew { Arguments.Count: 0 } } assignment && instances.Contains(assignment.Global)).Cast<IrGlobalAssign>()];
  }

  /// <summary>The module without the first statements of its initializer; an initializer left empty is dropped.</summary>
  /// <param name="module">The module, which has an initializer.</param>
  /// <param name="count">How many statements go.</param>
  public static IrModule WithoutLeading(IrModule module, int count) {
    ArgumentNullException.ThrowIfNull(module);
    if (count == 0)
      return module;

    var initializer = module.Functions.First(function => function.Name == module.Initializer);
    var rest = initializer.Body.Statements.Skip(count).ToList();
    return rest.Count == 0
      ? module with { Functions = [.. module.Functions.Where(function => function != initializer)], Initializer = null }
      : module with { Functions = [.. module.Functions.Select(function => function == initializer ? function with { Body = new IrBlock(rest) } : function)] };
  }

  /// <summary>
  /// The module with every instance whose making can be observed made by a function of its own,
  /// <c>if (!made) { made = true; instance = new T(); } return instance;</c>, that each read of the
  /// global calls. The mark is set first, so a constructor that reads its own instance finds none yet,
  /// and one that throws is not run again. An instance whose constructor only gives its fields values
  /// that depend on nothing is still made when the module is loaded, which no run can tell from the rule.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <returns>The module; the same one where no instance is made so.</returns>
  public static IrModule ByFunctions(IrModule module) {
    var creations = Creations(module);
    var functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    var effects = IrEffectQuery.Of(module);
    var observed = creations.Where(creation => !IsQuiet(((IrNew)creation.Value).Constructor.Function, functions, effects, [])).ToList();
    if (observed.Count == 0)
      return module;

    var taken = module.Functions.Select(function => function.Name).Concat(module.Globals.Select(global => global.Name)).Concat(module.Constants.Select(constant => constant.Name))
      .Concat(module.Types.Select(type => type.Name)).ToHashSet(StringComparer.Ordinal);
    string Take(string name) {
      while (!taken.Add(name))
        name += "_";

      return name;
    }

    var makers = observed.ToDictionary(creation => creation.Global, creation => Take(creation.Global.Name + "_get"));
    var marks = observed.ToDictionary(creation => creation.Global, creation => new IrGlobal(Take(creation.Global.Name + "_made"), IrType.Bool, null));
    var rewriter = new IrGenerics.Rewriter(type => type, name => name, _ => null) {
      After = expression => expression is IrGlobalRef reference && makers.TryGetValue(reference.Global, out var maker) ? new IrCall(maker, reference.Type, []) : expression
    };
    // The quiet ones stay first in the initializer, the others leave it.
    var rest = creations.Where(creation => !observed.Contains(creation)).ToList();
    var stripped = WithoutLeading(module, creations.Count);
    if (rest.Count > 0) {
      var name = module.Initializer!;
      var initializer = functions[name];
      var body = new IrBlock([.. rest, .. initializer.Body.Statements.Skip(creations.Count)]);
      stripped = module with { Functions = [.. module.Functions.Select(function => function == initializer ? function with { Body = body } : function)] };
    }

    IrFunction Maker(IrGlobalAssign creation) => new(makers[creation.Global], false, creation.Global.Type, [], [], new IrBlock([
      new IrIf(new IrUnary(IrUnaryOp.LogicalNot, new IrGlobalRef(marks[creation.Global])), new IrBlock([
        new IrGlobalAssign(marks[creation.Global], new IrConst(IrType.Bool, 1)),
        creation
      ]), null),
      new IrReturn(new IrGlobalRef(creation.Global))
    ]));

    return stripped with {
      Functions = [.. stripped.Functions.Select(rewriter.Function), .. observed.Select(Maker)],
      Globals = [.. module.Globals, .. observed.Select(creation => marks[creation.Global])],
      InstancesByFunctions = true
    };
  }

  /// <summary>
  /// Whether a constructor does nothing a run could tell the time of: it gives fields of its new object
  /// values that read no state, write nothing, cannot trap and end, and calls constructors that do the same.
  /// </summary>
  private static bool IsQuiet(string constructor, Dictionary<string, IrFunction> functions, IrEffectTable effects, HashSet<string> seen) {
    if (!functions.TryGetValue(constructor, out var function) || function.Parameters.Count == 0 || !seen.Add(constructor))
      return false;

    var self = function.Parameters[0];
    bool IsSelf(IrExpr expression) => expression is IrLocalRef reference && reference.Local == self;
    bool Settled(IrExpr value) => effects.Expression(value) is var done && !done.WritesAnything && !done.MayTrap && !done.MayNotTerminate
      && !done.ReadsEverything && done.Reads.All(place => place.Kind is IrPlaceKind.Local or IrPlaceKind.Field)
      && !IrTree.Nodes(value).Any(node => node is IrLambda || IsSelf(node));
    return function.Body.Statements.All(statement => statement switch {
      IrFieldStore store => IsSelf(store.Target) && Settled(store.Value),
      IrExprStmt { Expression: IrCall { Arguments: [{ } target, ..] } call } => IsSelf(target) && call.Arguments.Skip(1).All(Settled) && IsQuiet(call.Function, functions, effects, seen),
      IrReturn { Value: null } => true,
      _ => false
    });
  }

}
