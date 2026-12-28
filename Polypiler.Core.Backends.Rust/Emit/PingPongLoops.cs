using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// A loop of a known number of passes that ends each pass by swapping two array variables (#3904): the ping-pong of
/// asymmetric/hqc.js's <c>Hadamard</c>, <c>let from = source; let to = new Int32Array(128); for (…7 passes…) { …; const swap
/// = from; from = to; to = swap; }</c>. Rust cannot hold the caller's array and a new one in one variable, but which array
/// each variable holds in a pass follows from the pass alone: two passes are one with the variables as they are and one
/// with them exchanged, so the loop runs two passes a round without the swap, an odd last pass follows the loop, and what
/// comes after it reads each variable by the other's name. No variable is given another array any more.
/// <para>
/// Only a loop whose counter starts and stops at constants, steps by one, is the last statement's step, and whose body neither
/// leaves early nor names the swapped variables otherwise than to read and write their elements, in a block that declares both
/// and where no closure names them. Elsewhere the loop stays, and with it the refusal of the variable that holds both.
/// </para>
/// </summary>
internal static class PingPongLoops {

  /// <summary>The module with every such loop written two passes a round.</summary>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var changed = false;
    var functions = module.Functions.Select(function => {
      if (!IrTree.Nodes(function.Body).OfType<IrLocalRef>().Any(reference => reference.Local.Type.IsArray))
        return function;

      var locals = function.Locals.ToList();
      var taken = new HashSet<string>([.. function.Parameters.Select(local => local.Name), .. function.Locals.Select(local => local.Name)], StringComparer.Ordinal);
      var body = Block(function.Body, function, locals, taken);
      if (ReferenceEquals(body, function.Body))
        return function;

      changed = true;
      return function with { Body = body, Locals = locals };
    }).ToList();
    return changed ? module with { Functions = functions } : module;
  }

  /// <summary>A loop of passes that swaps two arrays: its counter, the bounds, the body without the swap and the step, the swapped variables and the swap's temporary.</summary>
  private sealed record PingPong(IrLocal Counter, long Start, long Stop, IrBlock Body, IrLocal First, IrLocal Second, IrLocal Temporary);

  private static IrBlock Block(IrBlock block, IrFunction function, List<IrLocal> locals, HashSet<string> taken) {
    var statements = new List<IrStmt>(block.Statements.Count);
    var changed = false;
    for (var at = 0; at < block.Statements.Count; ++at) {
      var statement = block.Statements[at];
      if (statement is IrBlock loopBlock && Loop(loopBlock) is { } loop && Declares(block.Statements.Take(at), loop) && Allowed(function, loop)) {
        var passes = Math.Max(0, loop.Stop - loop.Start);
        var swapped = new Dictionary<IrLocal, IrLocal>(ReferenceEqualityComparer.Instance) { [loop.First] = loop.Second, [loop.Second] = loop.First };
        var step = Step(loop.Counter);
        IrStmt[] round = [loop.Body, step, Fresh(Renamed(loop.Body, swapped), locals, taken), step];
        var bound = new IrConst(loop.Counter.Type, loop.Start + passes / 2 * 2);
        statements.Add(new IrBlock([
          new IrDeclare(loop.Counter, new IrConst(loop.Counter.Type, loop.Start)),
          new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(loop.Counter), bound), new IrBlock(round))
        ]));
        locals.Remove(loop.Temporary);
        var rest = new IrBlock([.. block.Statements.Skip(at + 1)]);
        if (passes % 2 == 1) {
          // The last pass, its counter the constant it has, then everything after it with the variables exchanged.
          var last = AliasSpecialization.Rewrite(loop.Body, node => node is IrLocalRef reference && ReferenceEquals(reference.Local, loop.Counter) ? new IrConst(loop.Counter.Type, loop.Stop - 1) : node);
          statements.Add(Fresh(last, locals, taken));
          rest = Renamed(rest, swapped);
        }

        statements.AddRange(Block(rest, function, locals, taken).Statements);
        return block with { Statements = statements };
      }

      var blocks = IrTree.Blocks(statement);
      var inner = statement is IrBlock nested ? [Block(nested, function, locals, taken)] : blocks.Select(nested => Block(nested, function, locals, taken)).ToList();
      if (inner.Where((rewritten, index) => !ReferenceEquals(rewritten, blocks[index])).Any()) {
        changed = true;
        statements.Add(statement is IrBlock ? inner[0] : IrTree.With(statement, IrTree.Expressions(statement), inner));
      } else {
        statements.Add(statement);
      }
    }

    return changed ? block with { Statements = statements } : block;
  }

  private static IrAssign Step(IrLocal counter)
    => new(counter, new IrBinary(IrBinaryOp.Add, new IrLocalRef(counter), new IrConst(counter.Type, 1)));

  /// <summary>
  /// The loop a block is, <c>{ let n = c0; while (n &lt; c1) { …; const t = a; a = b; b = t; n = n + 1; } }</c> or its
  /// <c>for</c>, with <c>a</c> and <c>b</c> arrays; or <see langword="null"/>.
  /// </summary>
  private static PingPong? Loop(IrBlock block) {
    if (block.Statements is not [IrDeclare { Local: var counter, Initializer: IrConst { Value: var start } }, var loop] || !counter.Type.IsInteger)
      return null;

    var (condition, statements, step) = loop switch {
      IrWhile { Body.Statements.Count: > 4 } whileLoop => (whileLoop.Condition, whileLoop.Body.Statements.SkipLast(1).ToList(), (IReadOnlyList<IrStmt>)[whileLoop.Body.Statements[^1]]),
      IrFor { PerIteration.Count: 0, Body.Statements.Count: > 3 } forLoop => (forLoop.Condition, forLoop.Body.Statements.ToList(), forLoop.Step.Statements),
      _ => default((IrExpr, List<IrStmt>, IReadOnlyList<IrStmt>)?)
    } ?? default;
    if (condition is not IrBinary { Op: IrBinaryOp.Less, Left: IrLocalRef { Local: var bounded }, Right: IrConst { Value: var stop } } || !ReferenceEquals(bounded, counter)
        || step is not [IrAssign { Value: IrBinary { Op: IrBinaryOp.Add, Left: IrLocalRef { Local: var read }, Right: IrConst { Value: 1 } } } stepped]
        || !ReferenceEquals(stepped.Local, counter) || !ReferenceEquals(read, counter))
      return null;
    if (statements[^3..] is not [IrDeclare { Local: var temporary, Initializer: IrLocalRef { Local: var first } },
          IrAssign { Local: var assigned, Value: IrLocalRef { Local: var second } }, IrAssign { Local: var other, Value: IrLocalRef { Local: var kept } }]
        || !first.Type.IsArray || first.Type != second.Type || ReferenceEquals(first, second)
        || !ReferenceEquals(assigned, first) || !ReferenceEquals(other, second) || !ReferenceEquals(kept, temporary))
      return null;

    var body = new IrBlock(statements[..^3]);
    var inner = IrClosures.Within(body).ToList();
    if (inner.Any(statement => statement is IrBreak or IrContinue or IrReturn or IrThrow or IrTry
          || statement is IrAssign assign && (ReferenceEquals(assign.Local, counter) || ReferenceEquals(assign.Local, first) || ReferenceEquals(assign.Local, second))
          || statement is IrDeclare declare && (ReferenceEquals(declare.Local, first) || ReferenceEquals(declare.Local, second)))
        || IrTree.Nodes(body).Any(node => node is IrLambda || node is IrStep { Target: IrLocalRef { Local: var steppedLocal } } && ReferenceEquals(steppedLocal, counter)
          || node is IrLocalRef reference && ReferenceEquals(reference.Local, temporary)))
      return null;

    return new PingPong(counter, start, stop, body, first, second, temporary);
  }

  /// <summary>Whether the statements before the loop in its block declare both swapped variables: what follows the loop is then all that may read them.</summary>
  private static bool Declares(IEnumerable<IrStmt> before, PingPong loop) {
    var declared = before.OfType<IrDeclare>().Select(declare => declare.Local).ToList();
    return declared.Any(local => ReferenceEquals(local, loop.First)) && declared.Any(local => ReferenceEquals(local, loop.Second));
  }

  /// <summary>Whether nothing else names the swap's temporary and no closure of the function names a swapped variable.</summary>
  private static bool Allowed(IrFunction function, PingPong loop)
    => IrTree.Nodes(function.Body).OfType<IrLocalRef>().Count(reference => ReferenceEquals(reference.Local, loop.Temporary)) == 1
      && !IrTree.Nodes(function.Body).OfType<IrLambda>().Any(lambda => IrTree.Nodes(lambda.Body).OfType<IrLocalRef>()
        .Any(reference => ReferenceEquals(reference.Local, loop.First) || ReferenceEquals(reference.Local, loop.Second)));

  /// <summary>A copy of a body whose every variable it declares is a new one, so that the copies side by side never declare one twice.</summary>
  private static IrBlock Fresh(IrBlock body, List<IrLocal> locals, HashSet<string> taken) {
    var renamed = new Dictionary<IrLocal, IrLocal>(ReferenceEqualityComparer.Instance);
    foreach (var declare in IrClosures.Within(body).OfType<IrDeclare>())
      if (!renamed.ContainsKey(declare.Local)) {
        var name = declare.Local.Name;
        for (var suffix = 1; !taken.Add(name); ++suffix)
          name = declare.Local.Name + suffix.ToString(CultureInfo.InvariantCulture);

        var local = declare.Local with { Name = name };
        locals.Add(local);
        renamed[declare.Local] = local;
      }

    return renamed.Count == 0 ? body : Renamed(body, renamed);
  }

  /// <summary>A block that names other variables in place of some: their reads, declarations, assignments and bindings.</summary>
  private static IrBlock Renamed(IrBlock block, Dictionary<IrLocal, IrLocal> renamed) {
    var expressions = AliasSpecialization.Rewrite(block, node => node switch {
      IrLocalRef reference when renamed.TryGetValue(reference.Local, out var local) => new IrLocalRef(local),
      IrRefLoad through when renamed.TryGetValue(through.Reference, out var local) => new IrRefLoad(local),
      IrBind bind when renamed.TryGetValue(bind.Local, out var local) => bind with { Local = local },
      _ => node
    });
    return Declared(expressions, renamed);
  }

  private static IrBlock Declared(IrBlock block, Dictionary<IrLocal, IrLocal> renamed)
    => new([.. block.Statements.Select(statement => {
      var inner = statement is IrBlock nested ? Declared(nested, renamed)
        : IrTree.Blocks(statement) is { Count: > 0 } blocks ? IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(nested => Declared(nested, renamed))])
        : statement;
      return inner switch {
        IrDeclare declare when renamed.TryGetValue(declare.Local, out var local) => declare with { Local = local },
        IrAssign assign when renamed.TryGetValue(assign.Local, out var local) => assign with { Local = local },
        IrRefStore store when renamed.TryGetValue(store.Reference, out var local) => store with { Reference = local },
        _ => inner
      };
    })]);

}
