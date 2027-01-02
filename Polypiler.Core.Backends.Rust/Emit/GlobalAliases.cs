using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// A variable that names a module-level array and nothing else and writes it, <c>const b = kB, c = kC;</c> (asymmetric/cross.js's
/// KeccakF scratch), read and written as the global wherever it stands: Rust keeps a global that is written behind a lock, which no
/// variable can hold the array of. Only where the variable is declared with the global, never given another value nor captured,
/// and nothing in the module gives the global another array, so that the variable and the global stay the one array (#3182).
/// </summary>
internal static class GlobalAliases {

  /// <summary>The module with every variable that only names a global array replaced by the global.</summary>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var reassigned = module.Functions.SelectMany(function => Statements(function.Body)).OfType<IrGlobalAssign>().Select(assign => assign.Global).ToHashSet();
    var functions = module.Functions.Select(function => Replaced(function, reassigned)).ToList();
    return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : module with { Functions = functions };
  }

  private static IrFunction Replaced(IrFunction function, HashSet<IrGlobal> reassigned) {
    var statements = Statements(function.Body).ToList();
    var nodes = IrTree.Nodes(function.Body).ToList();
    var candidates = new Dictionary<IrLocal, IrGlobal>();
    foreach (var declare in statements.OfType<IrDeclare>()) {
      if (declare is not { Local: { Type.IsArray: true, IsReference: false } local, Initializer: IrGlobalRef { Global: var global } }
        || global.Type != local.Type || reassigned.Contains(global) || function.Parameters.Contains(local)
        || statements.Count(statement => statement is IrDeclare { Local: var other } && other == local) != 1
        || statements.Any(statement => statement is IrAssign { Local: var other } && other == local)
        || nodes.Any(node => node is IrBind bind && bind.Local == local || node is IrLambda lambda && lambda.Captures.Contains(local)))
        continue;

      candidates[local] = global;
    }

    // One variable that writes the global, or the function writing it itself, makes every variable of it the global: a copy
    // taken once would no longer see the writes the others make.
    var written = candidates.Where(pair => Written(array => array is IrLocalRef { Local: var named } && named == pair.Key, statements, nodes)).Select(pair => pair.Value)
      .Concat(candidates.Values.Distinct().Where(global => Written(array => array is IrGlobalRef { Global: var named } && named == global, statements, nodes)))
      .ToHashSet();
    var aliases = candidates.Where(pair => written.Contains(pair.Value)).ToDictionary(pair => pair.Key, pair => pair.Value);

    if (aliases.Count == 0)
      return function;

    return function with { Body = Block(function.Body, aliases), Locals = [.. function.Locals.Where(local => !aliases.ContainsKey(local))] };
  }

  /// <summary>
  /// Whether the function writes the elements of an array: a store, a step, a fill or a copy into it. A variable of a global
  /// nothing in the function writes keeps the copy of the table it takes once (#2471), which reads no lock per element.
  /// </summary>
  private static bool Written(Func<IrExpr, bool> names, List<IrStmt> statements, List<IrExpr> nodes) {
    return statements.Any(statement => statement is IrStore store && names(store.Array))
      || nodes.Any(node => node switch {
        IrStep { Target: IrArrayLoad stepped } => names(stepped.Array),
        IrIntrinsic { Op: IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig } written => names(written.Arguments[0]),
        IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy } copy => names(copy.Arguments[2]),
        _ => false
      });
  }

  private static IrBlock Block(IrBlock block, Dictionary<IrLocal, IrGlobal> aliases)
    => new([.. block.Statements.Where(statement => statement is not IrDeclare { Local: var local } || !aliases.ContainsKey(local)).Select(statement => Statement(statement, aliases))]);

  private static IrStmt Statement(IrStmt statement, Dictionary<IrLocal, IrGlobal> aliases) {
    if (statement is IrBlock inner)
      return Block(inner, aliases);

    return IrTree.With(statement, [.. IrTree.Expressions(statement).Select(expression => Expression(expression, aliases))], [.. IrTree.Blocks(statement).Select(block => Block(block, aliases))]);
  }

  private static IrExpr Expression(IrExpr expression, Dictionary<IrLocal, IrGlobal> aliases) {
    if (expression is IrLocalRef { Local: var local } && aliases.TryGetValue(local, out var global))
      return new IrGlobalRef(global);
    if (expression is IrLambda lambda)
      return lambda with { Body = Block(lambda.Body, aliases) };

    var operands = IrTree.Operands(expression);
    if (operands.Count == 0)
      return expression;

    var rebuilt = operands.Select(operand => Expression(operand, aliases)).ToList();
    return rebuilt.SequenceEqual(operands, ReferenceEqualityComparer.Instance) ? expression : IrTree.With(expression, rebuilt);
  }

  /// <summary>Every statement of a block, those of nested blocks and of lambdas' bodies among them.</summary>
  private static IEnumerable<IrStmt> Statements(IrBlock block) {
    foreach (var statement in block.Statements) {
      yield return statement;
      foreach (var nested in (statement is IrBlock inner ? [inner] : IrTree.Blocks(statement)).SelectMany(Statements))
        yield return nested;
      foreach (var lambda in IrTree.Expressions(statement).SelectMany(IrTree.Nodes).OfType<IrLambda>())
        foreach (var nested in Statements(lambda.Body))
          yield return nested;
    }
  }

}
