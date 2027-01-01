using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// <c>generateSequence</c> with the steps after it and the call that ends it (#2697), fused into one
/// loop as the sequence would run it lazily: <c>generateSequence(seed) { next }</c> and
/// <c>generateSequence { next }</c>, then <c>takeWhile</c>, <c>filter</c>, <c>filterNot</c> and
/// <c>map</c> in any number and order, ended by <c>toList</c>, <c>first</c> or <c>firstOrNull</c>, with
/// or without a predicate. A sequence kept as a value is refused.
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>The steps of a sequence the subset fuses into its loop.</summary>
  private static readonly HashSet<string> _sequenceSteps = new(System.StringComparer.Ordinal) { "takeWhile", "filter", "filterNot", "map" };

  /// <summary>The calls that end a sequence the subset fuses into its loop.</summary>
  private static readonly HashSet<string> _sequenceEnds = new(System.StringComparer.Ordinal) { "toList", "first", "firstOrNull" };

  /// <summary>
  /// A call that ends a chain from <c>generateSequence</c>, lowered as one loop; <see langword="null"/>
  /// where the call is none. Each element is made only when the one before it has gone through every
  /// step, and the function of the next element is called only where the chain asks for one more: the
  /// order of the lambdas' effects is the sequence's.
  /// </summary>
  private IrExpr? GeneratedSequence(KMember member, KCall call) {
    if (!_sequenceEnds.Contains(member.Name) || call.Arguments.Count > 0 && call.Trailing is not null)
      return null;

    var steps = new List<(string Name, KLambda Lambda)>();
    var source = member.Receiver;
    while (source is KCall { Callee: KMember { Safe: false } inner } step && _sequenceSteps.Contains(inner.Name) && LambdaOf(step) is { } lambda && step.Arguments.Count == (step.Trailing is null ? 1 : 0)) {
      steps.Insert(0, (inner.Name, lambda));
      source = inner.Receiver;
    }

    if (source is not KCall { Callee: KName { Name: "generateSequence" } } generator || this.Scope.FindFunction("generateSequence") is not null || this._functions.ContainsKey("generateSequence"))
      return null;

    if (member.Safe)
      throw Refuse(KotlinFrontend.Function, member, $"?.{member.Name} of a sequence is outside the imported subset");

    var given = generator.Trailing is { } trailing ? [.. generator.Arguments, trailing] : generator.Arguments;
    if (given is not ([KLambda] or [_, KLambda]) || given.Any(argument => argument is KNamedArgument))
      throw Refuse(KotlinFrontend.Function, generator, "generateSequence of anything but a seed and a lambda or a lambda alone is outside the imported subset");

    var next = (KLambda)given[^1];
    var predicate = call.Trailing ?? (call.Arguments.Count == 1 ? call.Arguments[0] as KLambda : null);
    if (call.Arguments.Count > 0 && predicate is null || member.Name == "toList" && predicate is not null)
      throw Refuse(KotlinFrontend.Function, call, $"{member.Name} of a sequence with these arguments is outside the imported subset");

    var statements = new List<IrStmt>();
    var saved = this._pending.ToList();
    this._pending.Clear();

    // The element: the seed, then what the function of the next element gives; a null ends the sequence.
    IrExpr? seed = given.Count == 2 ? this.Expression(given[0], null) : null;
    if (seed is not null && this.IsChar(seed))
      throw Refuse(KotlinFrontend.Type, given[0], "a sequence of Char elements is outside the imported subset: the IR holds their codes");

    var produced = this.InferResult(next, seed is null ? [] : [seed.Type.IsOptional ? seed.Type.Underlying! : seed.Type], "generateSequence");
    var element = seed?.Type.Underlying ?? seed?.Type ?? produced.Underlying ?? produced;
    if (element == IrType.Void || produced != element && produced != IrType.Optional(element))
      throw Refuse(KotlinFrontend.Function, next, $"generateSequence of {this.An(seed?.Type ?? produced)} whose next element is a {produced}");

    var nullable = seed is { Type.IsOptional: true } || produced.IsOptional || seed is null;
    var cursorType = nullable ? IrType.Optional(element) : element;
    var cursor = this.NewLocal("next", cursorType);
    statements.AddRange(this._pending);
    this._pending.Clear();

    // The first element: the seed, or for generateSequence { … } what the function gives first.
    var started = seed is null ? this.NewLocal("started", IrType.Bool) : null;
    if (started is null) {
      statements.Add(new IrDeclare(cursor, nullable && !seed!.Type.IsOptional ? new IrSome(seed) : seed));
    } else {
      statements.Add(new IrDeclare(cursor, new IrNone(cursorType)));
      statements.Add(new IrDeclare(started, new IrConst(IrType.Bool, 0)));
    }

    // What the chain ends with: the list, or the element found and whether one was.
    var last = steps.Aggregate(element, (type, step) => step.Name == "map" ? this.InferResult(step.Lambda, [type], "map") : type);
    var list = this.NewLocal("list", IrType.List(last));
    var found = this.NewLocal("found", IrType.Optional(last));
    statements.Add(member.Name == "toList" ? new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, IrType.List(last), [])) : new IrDeclare(found, new IrNone(IrType.Optional(last))));

    var body = new List<IrStmt>();
    // The next element where one is wanted: the first of generateSequence { … }, or the one after the element before.
    IrStmt Advance(IrExpr? from) {
      var advance = new List<IrStmt>();
      var value = this.Inline(next, "generateSequence", from is null ? [] : [from], produced, advance)!;
      advance.Add(new IrAssign(cursor, nullable && !produced.IsOptional ? new IrSome(Local(value)) : Local(value)));
      return new IrBlock(advance);
    }

    if (started is not null)
      body.Add(new IrIf(Not(Local(started)), new IrBlock([Advance(null), new IrAssign(started, new IrConst(IrType.Bool, 1))]), null));
    if (nullable)
      body.Add(new IrIf(new IrIsNone(Local(cursor)), new IrBlock([new IrBreak()]), null));

    var current = this.NewLocal("element", element);
    body.Add(new IrDeclare(current, nullable ? new IrUnwrap(Local(cursor)) { IsTested = true } : Local(cursor)));

    // The steps, each inside the one before it: a filter that fails skips the rest, a takeWhile that fails ends the loop.
    var into = body;
    IrExpr value = Local(current);
    var type = element;
    foreach (var (name, lambda) in steps) {
      switch (name) {
        case "map": {
          var result = this.InferResult(lambda, [type], name);
          value = Local(this.Inline(lambda, name, [value], result, into)!);
          type = result;
          break;
        }
        case "takeWhile": {
          var test = this.Inline(lambda, name, [value], IrType.Bool, into)!;
          into.Add(new IrIf(Not(Local(test)), new IrBlock([new IrBreak()]), null));
          break;
        }
        default: {
          var test = this.Inline(lambda, name, [value], IrType.Bool, into)!;
          var kept = new List<IrStmt>();
          into.Add(new IrIf(name == "filter" ? Local(test) : Not(Local(test)), new IrBlock(kept), null));
          into = kept;
          break;
        }
      }
    }

    if (member.Name == "toList") {
      into.Add(new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(list), value])));
    } else if (predicate is null) {
      into.Add(new IrAssign(found, new IrSome(value)));
      into.Add(new IrBreak());
    } else {
      var test = this.Inline(predicate, member.Name, [value], IrType.Bool, into)!;
      into.Add(new IrIf(Local(test), new IrBlock([new IrAssign(found, new IrSome(value)), new IrBreak()]), null));
    }

    // The next element, unless the loop always ends with the first: first() straight after the steps that map.
    if (member.Name == "toList" || predicate is not null || !ReferenceEquals(into, body))
      body.Add(Advance(Local(current)));
    statements.Add(new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock(body)));
    this.Restore(saved, statements);
    return member.Name switch {
      "toList" => Local(list),
      "firstOrNull" => Local(found),
      _ => new IrConditional(new IrIsNone(Local(found)),
        new IrThrowExpression(last, this.NewException(IrExceptionClass.KeyNotFoundException, predicate is null ? "Sequence is empty." : "Sequence contains no element matching the predicate.")),
        new IrUnwrap(Local(found)) { IsTested = true })
    };
  }

}
