using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// Closures that only their own function calls, lifted into functions of the module (#2550): a lambda called where it
/// is made, <c>(() =&gt; …)()</c>, or held by a variable nothing gives another value, lends or captures, which only calls
/// it, <c>const s = (i) =&gt; f(iv, i); s(0);</c>. The function takes what the lambda captures before its own parameters,
/// and each call passes the variables as they are then, which is what the closure reads where it runs. Only a lambda
/// that captures an array or a collection, which a Rust closure would have to borrow for as long as it lives, and that
/// gives none of its captures another value - a number it changes is held in an array of one element first; a lambda
/// inside an async function or an iterator stays.
/// </summary>
internal static class LambdaLifting {

  /// <summary>The module with the closures that only their own function calls lifted into functions.</summary>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    if (!module.Functions.Any(function => IrTree.Nodes(function.Body).Any(node => node is IrLambda)))
      return module;

    var names = module.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    var lifted = new List<IrFunction>();
    var functions = module.Functions.Select(function => Lifted(function, names, lifted)).ToList();
    return lifted.Count == 0 ? module : module with { Functions = [.. functions, .. lifted] };
  }

  private static IrFunction Lifted(IrFunction function, HashSet<string> names, List<IrFunction> lifted) {
    if (function.IsAsync || IrSequences.IsIterator(function))
      return function;

    function = Boxed(function);

    var nodes = IrTree.Nodes(function.Body).ToList();
    var lambdas = nodes.OfType<IrLambda>().ToList();
    if (lambdas.Count == 0)
      return function;

    // The variables that hold a lambda and are only called: declared with it once, never assigned, named only as a callee.
    var statements = ArrayOwnership.Statements(function.Body).ToList();
    var callees = nodes.OfType<IrInvoke>().Select(invoke => invoke.Callee).ToHashSet(ReferenceEqualityComparer.Instance);
    var held = new Dictionary<IrLocal, IrLambda>(ReferenceEqualityComparer.Instance);
    foreach (var declare in statements.OfType<IrDeclare>()) {
      if (declare is not { Local: var local, Initializer: IrLambda lambda } || !Liftable(lambda)
          || statements.Count(statement => statement is IrDeclare other && ReferenceEquals(other.Local, local)) != 1
          || statements.Any(statement => statement is IrAssign assign && ReferenceEquals(assign.Local, local))
          || lambdas.Any(other => other.Captures.Contains(local))
          || nodes.Any(node => node is IrLocalRef reference && ReferenceEquals(reference.Local, local) && !callees.Contains(node)))
        continue;

      held[local] = lambda;
    }

    var made = new Dictionary<IrLambda, string>(ReferenceEqualityComparer.Instance);
    string NameOf(IrLambda lambda) {
      if (made.TryGetValue(lambda, out var name))
        return name;

      var stem = function.Name.Replace('.', '_') + "Lambda";
      for (var index = 0; ; ++index) {
        name = stem + index.ToString(CultureInfo.InvariantCulture);
        if (names.Add(name))
          break;
      }

      made[lambda] = name;
      lifted.Add(new IrFunction(name, false, lambda.ReturnType, [.. lambda.Captures, .. lambda.Parameters], lambda.Locals, lambda.Body));
      return name;
    }

    var body = AliasSpecialization.Rewrite(function.Body, expression => expression switch {
      IrInvoke { Callee: IrLambda lambda } invoke when Liftable(lambda) => Call(NameOf(lambda), lambda, invoke),
      IrInvoke { Callee: IrLocalRef { Local: var local } } invoke when held.TryGetValue(local, out var lambda) => Call(NameOf(lambda), lambda, invoke),
      _ => expression
    });
    if (made.Count == 0)
      return function;

    body = Without(body, held);
    return function with { Body = body, Locals = [.. function.Locals.Where(local => !held.ContainsKey(local))] };
  }

  /// <summary>
  /// A function with the numbers a liftable lambda gives new values, <c>si++</c> of <c>const sks = () =&gt; { sk[si++] = …; }</c>,
  /// held in arrays of one element: the lifted function writes the element, which the function and every closure read.
  /// Only variables the function declares with a value, outside every loop header.
  /// </summary>
  private static IrFunction Boxed(IrFunction function) {
    var statements = ArrayOwnership.Statements(function.Body).ToList();
    var declared = statements.OfType<IrDeclare>().Where(declare => declare.Initializer is not null).Select(declare => declare.Local).ToHashSet(ReferenceEqualityComparer.Instance);
    var looped = statements.SelectMany(statement => statement switch {
      IrFor loop => loop.PerIteration,
      IrForEachCollection loop => [loop.Element, loop.Value],
      IrForEachSequence loop => [loop.Element],
      _ => Enumerable.Empty<IrLocal?>()
    }).OfType<IrLocal>().ToHashSet(ReferenceEqualityComparer.Instance);
    var boxes = new Dictionary<IrLocal, IrLocal>(ReferenceEqualityComparer.Instance);
    foreach (var lambda in IrTree.Nodes(function.Body).OfType<IrLambda>().Where(lambda => lambda.Captures.Any(capture => capture.Type.IsArray || capture.Type.IsCollection)))
      foreach (var capture in Changed(lambda))
        if ((capture.Type.IsInteger || capture.Type.IsFloat) && declared.Contains(capture) && !looped.Contains(capture)
            && statements.Count(statement => statement is IrDeclare other && ReferenceEquals(other.Local, capture)) == 1 && !boxes.ContainsKey(capture))
          boxes[capture] = new IrLocal(capture.Name + "Box", IrType.Array(capture.Type));
    if (boxes.Count == 0)
      return function;

    IrExpr Element(IrLocal box) => new IrArrayLoad(new IrLocalRef(box), new IrConst(IrType.I32, 0));
    IrBlock Block(IrBlock block) {
      var rewritten = block.Statements.Select(statement => {
        statement = statement switch {
          IrDeclare { Local: var local, Initializer: { } value } when boxes.TryGetValue(local, out var box) => new IrDeclare(box, new IrIntrinsic(IrIntrinsicOp.ArrayOf, box.Type, [value])),
          IrAssign { Local: var local, Value: var value } when boxes.TryGetValue(local, out var box) => new IrStore(new IrLocalRef(box), new IrConst(IrType.I32, 0), value),
          _ => statement
        };
        var blocks = statement is IrBlock nested ? [nested] : IrTree.Blocks(statement);
        if (blocks.Count > 0)
          statement = statement is IrBlock ? Block((IrBlock)statement) : IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(Block)]);
        return AliasSpecialization.Rewrite(new IrBlock([statement]), Expression).Statements[0];
      }).ToList();
      return new IrBlock(rewritten);
    }

    IrExpr Expression(IrExpr expression) => expression switch {
      IrLocalRef { Local: var local } when boxes.TryGetValue(local, out var box) => Element(box),
      IrLambda lambda => lambda with {
        Captures = [.. lambda.Captures.Select(capture => boxes.GetValueOrDefault(capture) ?? capture).Distinct(ReferenceEqualityComparer.Instance).Cast<IrLocal>()],
        Body = Block(lambda.Body)
      },
      _ => expression
    };

    return function with { Body = Block(function.Body), Locals = [.. function.Locals.Select(local => boxes.GetValueOrDefault(local) ?? local)] };
  }

  /// <summary>The captures a lambda gives new values: assigns, steps or binds.</summary>
  private static IEnumerable<IrLocal> Changed(IrLambda lambda)
    => ArrayOwnership.Statements(lambda.Body).OfType<IrAssign>().Select(assign => assign.Local)
      .Concat(IrTree.Nodes(lambda.Body).SelectMany(node => node switch {
        IrStep { Target: IrLocalRef stepped } => [stepped.Local],
        IrBind bind => [bind.Local],
        _ => Enumerable.Empty<IrLocal>()
      }))
      .Where(lambda.Captures.Contains).Distinct(ReferenceEqualityComparer.Instance).Cast<IrLocal>();

  /// <summary>The call of a lifted lambda: what it captures, then the arguments.</summary>
  private static IrCall Call(string name, IrLambda lambda, IrInvoke invoke)
    => new(name, invoke.Type, [.. lambda.Captures.Select(capture => (IrExpr)new IrLocalRef(capture)), .. invoke.Arguments]);

  /// <summary>Whether a lambda may be a function of the module: it captures an array or a collection, gives no capture another value, and awaits nothing.</summary>
  private static bool Liftable(IrLambda lambda) {
    if (!lambda.Captures.Any(capture => capture.Type.IsArray || capture.Type.IsCollection))
      return false;

    var inner = IrTree.Nodes(lambda.Body).ToList();
    return !ArrayOwnership.Statements(lambda.Body).Any(statement => statement is IrAssign assign && lambda.Captures.Contains(assign.Local))
      && !inner.Any(node => node is IrStep { Target: IrLocalRef stepped } && lambda.Captures.Contains(stepped.Local)
        || node is IrBind bind && lambda.Captures.Contains(bind.Local) || node is IrAwait);
  }

  /// <summary>A block without the declarations of the variables that held the lifted lambdas.</summary>
  private static IrBlock Without(IrBlock block, IReadOnlyDictionary<IrLocal, IrLambda> held) {
    var statements = new List<IrStmt>();
    foreach (var statement in block.Statements) {
      if (statement is IrDeclare declare && held.ContainsKey(declare.Local))
        continue;

      statements.Add(statement switch {
        IrBlock nested => Without(nested, held),
        _ when IrTree.Blocks(statement) is { Count: > 0 } blocks => IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(inner => Without(inner, held))]),
        _ => statement
      });
    }

    return new IrBlock(statements);
  }

}
