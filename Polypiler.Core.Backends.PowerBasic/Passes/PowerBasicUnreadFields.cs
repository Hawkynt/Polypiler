using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.PowerBasic.Passes;

/// <summary>
/// O0334 in the PowerBASIC backend (#2832): the fields of a class that no code reads go, with the stores
/// into them. A PowerBASIC program shows no object outside itself, so a field nothing reads is seen by
/// nothing: Cipher's algorithms keep their name, year, icon, documentation and the like in fields only a
/// web page reads, and their values - a year that may be <c>null</c>, an emoji, a list of links - are
/// what PowerBASIC could not hold. A field goes when no field of its name is read anywhere in the module
/// and every store into it writes the receiver of the constructor or method it stands in, which is never
/// <c>null</c>, so that no store that could trap goes. A store that goes leaves the evaluation of its value
/// behind, unless the value is inert: a constant, a local, an optional of one, an array or list of inert
/// values, or a new object whose constructor only fills it with inert values. The pass runs until nothing
/// changes, so the objects only such fields held go too.
/// </summary>
public static class PowerBasicUnreadFields {

  /// <summary>The module without the stores into the fields no code reads.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module, the same one when no field goes.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var classes = module.Types.OfType<IrClassType>().Where(type => !type.IsLibrary).ToList();
    var owned = classes.SelectMany(type => type.Fields).Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
    var receivers = new Dictionary<string, IrLocal>(StringComparer.Ordinal);
    var functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    var constructors = classes.SelectMany(type => type.Constructors).Select(constructor => constructor.Function).ToHashSet(StringComparer.Ordinal);
    foreach (var name in constructors.Concat(classes.SelectMany(type => type.Methods).Where(method => !method.IsStatic).Select(method => method.Function)))
      if (functions.TryGetValue(name, out var function) && function.Parameters.Count > 0)
        receivers[name] = function.Parameters[0];

    while (true) {
      var unread = Unread(module, owned, receivers);
      var inert = Inert(constructors, functions, receivers);
      var changed = false;
      var rewritten = module.Functions.Select(function => {
        var body = Rewrite(function.Body, unread, inert, constructors, receivers.GetValueOrDefault(function.Name));
        if (ReferenceEquals(body, function.Body))
          return function;

        changed = true;
        return function with { Body = body };
      }).ToList();
      if (!changed)
        return module;

      module = module with { Functions = rewritten };
      functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    }
  }

  /// <summary>
  /// The constructors whose call does nothing but fill the object: every statement stores an inert value into
  /// the receiver, calls such a constructor, or returns nothing. Found as a fixpoint, base constructors first.
  /// </summary>
  private static HashSet<string> Inert(HashSet<string> constructors, Dictionary<string, IrFunction> functions, Dictionary<string, IrLocal> receivers) {
    var inert = new HashSet<string>(StringComparer.Ordinal);
    for (var grown = true; grown;) {
      grown = false;
      foreach (var name in constructors.Where(name => !inert.Contains(name) && functions.ContainsKey(name)))
        if (functions[name].Body.Statements.All(statement => statement switch {
          IrReturn { Value: null } => true,
          IrFieldStore { Target: IrLocalRef target } store => ReferenceEquals(target.Local, receivers.GetValueOrDefault(name)) && Inert(store.Value, inert),
          IrExprStmt { Expression: IrCall call } => Inert(call, inert),
          _ => false
        }))
          grown = inert.Add(name);
    }

    return inert;
  }

  /// <summary>
  /// The fields of the module's classes that go: no field of the name is read, and every store into one
  /// stands in the body of a constructor or method, outside any lambda, and writes its receiver.
  /// </summary>
  private static HashSet<string> Unread(IrModule module, HashSet<string> owned, Dictionary<string, IrLocal> receivers) {
    var unread = new HashSet<string>(owned, StringComparer.Ordinal);
    foreach (var function in module.Functions) {
      var receiver = receivers.GetValueOrDefault(function.Name);
      foreach (var node in IrTree.Nodes(function.Body))
        if (node is IrFieldLoad load)
          unread.Remove(load.Field.Name);

      foreach (var (store, nested) in Stores(function.Body, false))
        if (nested || receiver is null || store.Target is not IrLocalRef target || !ReferenceEquals(target.Local, receiver))
          unread.Remove(store.Field.Name);
    }

    return unread;
  }

  /// <summary>Every store of fields within a block, with whether it stands in the body of a lambda or a block value.</summary>
  internal static IEnumerable<(IrFieldStore Store, bool Nested)> Stores(IrBlock block, bool nested) {
    foreach (var statement in block.Statements) {
      if (statement is IrFieldStore store)
        yield return (store, nested);
      foreach (var expression in IrTree.Expressions(statement))
        foreach (var node in IrTree.Nodes(expression))
          foreach (var inner in node switch { IrLambda lambda => Stores(lambda.Body, true), IrBlockValue value => Stores(value.Body, true), _ => [] })
            yield return inner;
      foreach (var inner in IrTree.Blocks(statement).SelectMany(inner => Stores(inner, nested)))
        yield return inner;
    }
  }

  /// <summary>A block without the stores into unread fields and without the evaluation of inert values, a constructor's call of its base kept; the same block when nothing goes.</summary>
  private static IrBlock Rewrite(IrBlock block, HashSet<string> unread, HashSet<string> inert, HashSet<string> constructors, IrLocal? receiver) {
    var statements = new List<IrStmt>();
    var changed = false;
    foreach (var statement in block.Statements) {
      switch (statement) {
        case IrFieldStore store when receiver is not null && unread.Contains(store.Field.Name) && store.Target is IrLocalRef target && ReferenceEquals(target.Local, receiver):
          changed = true;
          statements.AddRange(Effects(store.Value, inert).Select(effect => new IrExprStmt(effect)));
          continue;
        case IrExprStmt kept when !(kept.Expression is IrCall { Function: var called } && constructors.Contains(called))
          && Effects(kept.Expression, inert) is var effects && !(effects.Count == 1 && ReferenceEquals(effects[0], kept.Expression)):
          changed = true;
          statements.AddRange(effects.Select(effect => new IrExprStmt(effect)));
          continue;
        case IrBlock inner:
          var rewritten = Rewrite(inner, unread, inert, constructors, receiver);
          changed |= !ReferenceEquals(rewritten, inner);
          statements.Add(rewritten);
          continue;
      }

      var blocks = IrTree.Blocks(statement);
      var replaced = blocks.Select(inner => Rewrite(inner, unread, inert, constructors, receiver)).ToList();
      if (replaced.Where((inner, index) => !ReferenceEquals(inner, blocks[index])).Any()) {
        changed = true;
        statements.Add(IrTree.With(statement, IrTree.Expressions(statement), replaced));
      } else {
        statements.Add(statement);
      }
    }

    return changed ? block with { Statements = statements } : block;
  }

  /// <summary>
  /// Whether evaluating a value does nothing but make it: a constant, a local, <c>null</c>, an optional of
  /// an inert value, an array or list of them, or a new object or base constructor call whose constructor
  /// only fills the object with inert values.
  /// </summary>
  internal static bool Inert(IrExpr value, IReadOnlySet<string> inert) => value switch {
    IrConst or IrStrConst or IrConstRef or IrLocalRef or IrNull or IrNone => true,
    IrSome some => Inert(some.Value, inert),
    IrNew created => inert.Contains(created.Constructor.Function) && created.Arguments.All(argument => Inert(argument, inert)),
    IrCall call => inert.Contains(call.Function) && call.Arguments.All(argument => Inert(argument, inert)),
    IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } made => made.Arguments.All(argument => Inert(argument, inert)),
    IrCollection made when Makes(made) => made.Arguments.All(argument => Inert(argument, inert)),
    _ => false
  };

  /// <summary>Whether an operation only makes a list: a new one, a literal, or the list of an array literal; the list of any other array traps where the array is <c>null</c>.</summary>
  private static bool Makes(IrCollection made)
    => made.Op is IrCollectionOp.ListNew or IrCollectionOp.ListOf || made is { Op: IrCollectionOp.ListFromArray, Arguments: [IrIntrinsic { Op: IrIntrinsicOp.ArrayOf }] };

  /// <summary>
  /// What of a value whose result nobody uses still has to be evaluated, in order: nothing of an inert value,
  /// the parts of an optional, an array, a list or a new object of a constructor that does nothing, else the value.
  /// </summary>
  internal static List<IrExpr> Effects(IrExpr value, IReadOnlySet<string> inert) {
    if (Inert(value, inert))
      return [];

    IReadOnlyList<IrExpr>? parts = value switch {
      IrSome some => [some.Value],
      IrNew created when inert.Contains(created.Constructor.Function) => created.Arguments,
      IrCall call when inert.Contains(call.Function) => call.Arguments,
      IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } made => made.Arguments,
      IrCollection made when Makes(made) => made.Arguments,
      _ => null
    };
    return parts is null ? [value] : [.. parts.SelectMany(part => Effects(part, inert))];
  }

}
