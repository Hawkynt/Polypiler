using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// A loop over a local list of fields of <c>this</c> whose rows it writes, as Blowfish and bcrypt fill their S-boxes
/// (#2891): <c>const boxes = [this.s1, this.s2]; for (let n = 0; n &lt; boxes.length; n++) { const s = boxes[n]; … s[i] = v; }</c>.
/// A Rust list holds copies, which the writes would miss, and a copy written back after the loop is wrong where a
/// method the loop calls reads the fields. The loop becomes one copy of its body per field, the counter in each the
/// constant it holds and the list's element the field, so each row is the field where it is used.
/// <para>
/// It does so only where that computes what the source does: the list is declared in the function's body, its fields
/// are of <c>this</c>, the function names it nowhere but in the loop's bound and as its element at the counter, and
/// the loop counts from zero by one to its length, without a break, a continue or a lambda in its body. Nothing after
/// the list is made stores one of the fields, and no call after it may, directly or through the calls it makes; a
/// call of a function value, or a lambda, counts as one that may. Elsewhere the list stays, and with it the refusal.
/// </para>
/// </summary>
internal static class FieldListLoops {

  /// <summary>The most fields of a list that is written out, one copy each.</summary>
  public const int Limit = 8;

  /// <summary>The module with every such loop written out per field.</summary>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    if (!module.Functions.Any(Candidate))
      return module;

    var byName = module.Functions.GroupBy(function => function.Name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
    var changed = false;
    var functions = module.Functions.Select(function => {
      if (!Candidate(function))
        return function;

      var rewritten = Rewritten(function, module, byName);
      changed |= !ReferenceEquals(rewritten, function);
      return rewritten;
    }).ToList();
    return changed ? module with { Functions = functions } : module;
  }

  /// <summary>Whether a function declares a list of arrays in its body made of fields: the only place this rewrite looks.</summary>
  private static bool Candidate(IrFunction function)
    => function.Body.Statements.Any(statement => statement is IrDeclare { Initializer: IrCollection { Op: IrCollectionOp.ListOf, Type.Element.IsArray: true, Arguments: [IrFieldLoad, ..] } });

  /// <summary>The function with its loops over a list of fields written out, or the function itself.</summary>
  private static IrFunction Rewritten(IrFunction function, IrModule module, IReadOnlyDictionary<string, IrFunction> byName) {
    var statements = function.Body.Statements.ToList();
    var locals = function.Locals.ToList();
    var taken = new HashSet<string>([.. function.Parameters.Select(local => local.Name), .. function.Locals.Select(local => local.Name)], StringComparer.Ordinal);
    var changed = false;
    for (var at = 0; at < statements.Count; ++at) {
      if (statements[at] is not IrDeclare { Initializer: IrCollection { Op: IrCollectionOp.ListOf } list } declare || Fields(function, list) is not { } fields)
        continue;

      var loopAt = statements.FindIndex(at + 1, statement => statement is IrBlock block && Loop(block, declare.Local, fields.Count) is not null);
      if (loopAt < 0)
        continue;

      var loop = Loop((IrBlock)statements[loopAt], declare.Local, fields.Count)!;
      var later = statements.Skip(at + 1).ToList();
      if (!OnlyInLoop(later, declare.Local, loop) || !WritesARow(loop, declare.Local) || MayStore(later, fields, module, byName))
        continue;

      var copies = new List<IrStmt>();
      // The first copy keeps the body's variables, which the loop no longer declares; each other one has new ones.
      for (var index = 0; index < fields.Count; ++index) {
        var copy = Substituted(loop.Body, declare.Local, loop.Counter, index, list.Arguments[index]);
        copies.Add(index == 0 ? copy : Fresh(copy, locals, taken));
      }

      statements[loopAt] = new IrBlock(copies);
      statements.RemoveAt(at);
      locals.Remove(declare.Local);
      locals.Remove(loop.Counter);
      --at;
      changed = true;
    }

    return changed ? function with { Body = new IrBlock(statements), Locals = locals } : function;
  }

  /// <summary>The fields a list is made of, where every element is a field of <c>this</c> and there are at most <see cref="Limit"/>; otherwise <see langword="null"/>.</summary>
  private static IReadOnlyList<IrField>? Fields(IrFunction function, IrCollection list) {
    if (list.Type.Element is not { IsArray: true } || list.Arguments.Count is 0 or > Limit || function.Parameters is not [{ Name: "this" } self, ..])
      return null;
    if (IrClosures.Within(function.Body).Any(statement => statement is IrAssign assign && ReferenceEquals(assign.Local, self)))
      return null;

    var fields = new List<IrField>();
    foreach (var element in list.Arguments) {
      if (element is not IrFieldLoad { Target: IrLocalRef { Local: var target } } load || !ReferenceEquals(target, self))
        return null;

      fields.Add(load.Field);
    }

    return fields;
  }

  /// <summary>A loop over a list: its counter, declared zero, the body without the step that adds one, and whether its bound reads the list's length.</summary>
  private sealed record Counted(IrLocal Counter, IrBlock Body, bool CountsTheList);

  /// <summary>
  /// The loop a block is, <c>{ let n = 0; while (n &lt; list.length) { …; n = n + 1; } }</c> or its <c>for</c>, over the list;
  /// or <see langword="null"/>. The bound may be the list's length as a constant, as bcrypt writes <c>s &lt; 4</c>.
  /// </summary>
  private static Counted? Loop(IrBlock block, IrLocal list, int length) {
    if (block.Statements is not [IrDeclare { Local: var counter, Initializer: IrConst { Value: 0 } }, var loop] || !counter.Type.IsInteger)
      return null;

    var (condition, body, step) = loop switch {
      IrWhile { Body.Statements.Count: > 0 } whileLoop => (whileLoop.Condition, new IrBlock([.. whileLoop.Body.Statements.SkipLast(1)]), (IReadOnlyList<IrStmt>)[whileLoop.Body.Statements[^1]]),
      IrFor { PerIteration.Count: 0 } forLoop => (forLoop.Condition, forLoop.Body, forLoop.Step.Statements),
      _ => default((IrExpr, IrBlock, IReadOnlyList<IrStmt>)?)
    } ?? default;
    if (condition is not IrBinary { Op: IrBinaryOp.Less, Left: IrLocalRef { Local: var bounded }, Right: var bound } || !ReferenceEquals(bounded, counter)
        || step is not [var only] || !Steps(only, counter))
      return null;
    if (bound is IrCollection { Op: IrCollectionOp.ListCount, Arguments: [IrLocalRef { Local: var counted }] } ? !ReferenceEquals(counted, list) : bound is not IrConst { Value: var value } || value != length)
      return null;

    var inner = IrClosures.Within(body).ToList();
    if (inner.Any(statement => statement is IrBreak or IrContinue || statement is IrAssign assign && ReferenceEquals(assign.Local, counter))
        || IrTree.Nodes(body).Any(node => node is IrLambda || node is IrStep { Target: IrLocalRef { Local: var stepped } } && ReferenceEquals(stepped, counter)))
      return null;

    return new Counted(counter, body, bound is IrCollection);
  }

  /// <summary>Whether a statement adds one to the counter: <c>n = n + 1</c> or <c>n++</c>.</summary>
  private static bool Steps(IrStmt statement, IrLocal counter) => statement switch {
    IrAssign { Value: IrBinary { Op: IrBinaryOp.Add, Left: IrLocalRef { Local: var read }, Right: IrConst { Value: 1 } } } assign
      => ReferenceEquals(assign.Local, counter) && ReferenceEquals(read, counter),
    IrExprStmt { Expression: IrStep { Increment: true, Target: IrLocalRef { Local: var stepped } } } => ReferenceEquals(stepped, counter),
    _ => false
  };

  /// <summary>Whether the statements after the list name it only in the loop, as its bound and as its element at the counter.</summary>
  private static bool OnlyInLoop(IReadOnlyList<IrStmt> later, IrLocal list, Counted loop) {
    var reads = later.SelectMany(IrClosures.Within).SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes)
      .Count(node => node is IrLocalRef reference && ReferenceEquals(reference.Local, list));
    var expected = (loop.CountsTheList ? 1 : 0) + IrTree.Nodes(loop.Body).Count(node => Element(node, list, loop.Counter));
    var assigned = later.SelectMany(IrClosures.Within).Any(statement => statement is IrAssign assign && ReferenceEquals(assign.Local, list));
    return !assigned && reads == expected;
  }

  /// <summary>Whether an expression is the list's element at the counter.</summary>
  private static bool Element(IrExpr node, IrLocal list, IrLocal counter)
    => node is IrCollection { Op: IrCollectionOp.ListGet, Arguments: [IrLocalRef { Local: var held }, IrLocalRef { Local: var index }] }
      && ReferenceEquals(held, list) && ReferenceEquals(index, counter);

  /// <summary>Whether the body writes a row: a store into the element, or into a variable declared with it.</summary>
  private static bool WritesARow(Counted loop, IrLocal list) {
    var rows = IrClosures.Within(loop.Body).OfType<IrDeclare>().Where(declare => declare.Initializer is { } value && Element(value, list, loop.Counter)).Select(declare => declare.Local).ToList();
    bool Row(IrExpr array) => Element(array, list, loop.Counter) || array is IrLocalRef { Local: var local } && rows.Any(row => ReferenceEquals(row, local));
    return IrClosures.Within(loop.Body).Any(statement => statement is IrStore store && Row(store.Array))
      || IrTree.Nodes(loop.Body).Any(node => node is IrStep { Target: IrArrayLoad stepped } && Row(stepped.Array));
  }

  /// <summary>
  /// Whether the statements may store one of the fields: a store of one, a call that reaches one through the calls it makes,
  /// a call through a function value or a lambda; a virtual call as any method of its name.
  /// </summary>
  private static bool MayStore(IReadOnlyList<IrStmt> statements, IReadOnlyList<IrField> fields, IrModule module, IReadOnlyDictionary<string, IrFunction> byName) {
    var names = new HashSet<string>(fields.Select(field => field.Name), StringComparer.Ordinal);
    var storing = Storing(module, names, byName);
    foreach (var statement in statements.SelectMany(IrClosures.Within)) {
      if (statement is IrFieldStore store && names.Contains(store.Field.Name))
        return true;

      foreach (var node in IrTree.Expressions(statement).SelectMany(IrTree.Nodes))
        if (Callees(node, module) is not { } callees || callees.Any(storing.Contains))
          return true;
    }

    return false;
  }

  /// <summary>The functions that store one of the fields, or call one that does; to a fixed point.</summary>
  private static HashSet<string> Storing(IrModule module, HashSet<string> names, IReadOnlyDictionary<string, IrFunction> byName) {
    var storing = new HashSet<string>(StringComparer.Ordinal);
    var calls = new Dictionary<string, IReadOnlyList<string>?>(StringComparer.Ordinal);
    foreach (var function in module.Functions) {
      var within = IrClosures.Within(function.Body).ToList();
      if (within.Any(statement => statement is IrFieldStore store && names.Contains(store.Field.Name)))
        storing.Add(function.Name);

      var nodes = within.SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes).Select(node => Callees(node, module)).ToList();
      calls[function.Name] = nodes.Any(callees => callees is null) ? null : [.. nodes.SelectMany(callees => callees!)];
    }

    for (var grown = true; grown;) {
      grown = false;
      foreach (var (name, callees) in calls)
        if (!storing.Contains(name) && (callees is null || callees.Any(storing.Contains)) && byName.ContainsKey(name)) {
          storing.Add(name);
          grown = true;
        }
    }

    return storing;
  }

  /// <summary>
  /// The functions of the module a node may call: none for a node that calls nothing, every method of the name for a call
  /// that is not direct; <see langword="null"/> for a call nobody can name (a function value, a lambda).
  /// </summary>
  private static IEnumerable<string>? Callees(IrExpr node, IrModule module) => node switch {
    IrCall call => [call.Function],
    IrMethodCall { Kind: IrMethodCallKind.Direct } call => [call.Method.Function],
    IrMethodCall call => module.Functions.Where(function => function.Name.EndsWith("." + call.Method.Name, StringComparison.Ordinal)).Select(function => function.Name),
    IrNew created => [created.Constructor.Function],
    IrInvoke or IrLambda => null,
    _ => []
  };

  /// <summary>A body with the counter the constant of one pass and the list's element at it the field.</summary>
  private static IrBlock Substituted(IrBlock body, IrLocal list, IrLocal counter, int index, IrExpr field) {
    var value = new IrConst(counter.Type, index);
    // The elements first: the rewrite goes from the operands up, and the counter is an operand of each.
    var fields = AliasSpecialization.Rewrite(body, node => Element(node, list, counter) ? field : node);
    return AliasSpecialization.Rewrite(fields, node => node is IrLocalRef reference && ReferenceEquals(reference.Local, counter) ? value : node);
  }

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

  private static IrBlock Renamed(IrBlock block, Dictionary<IrLocal, IrLocal> renamed) {
    var expressions = AliasSpecialization.Rewrite(block, node => node switch {
      IrLocalRef reference when renamed.TryGetValue(reference.Local, out var local) => new IrLocalRef(local),
      IrRefLoad through when renamed.TryGetValue(through.Reference, out var local) => new IrRefLoad(local),
      IrBind bind when renamed.TryGetValue(bind.Local, out var local) => bind with { Local = local },
      _ => node
    });
    return Declared(expressions, renamed);
  }

  /// <summary>A block whose declarations, assignments and stores through a reference name the new variables.</summary>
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
