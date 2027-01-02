using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// A sequence with the steps after it and the call that ends it (#2697), fused into one loop as the
/// sequence would run it lazily: <c>generateSequence(seed) { next }</c>, <c>generateSequence { next }</c>,
/// <c>lineSequence()</c> of a string and <c>asSequence()</c> of a list or a set (#4783), then <c>takeWhile</c>,
/// <c>filter</c>, <c>filterNot</c>, <c>map</c> and <c>mapNotNull</c> in any number and order, ended by <c>toList</c>,
/// <c>associate</c>, <c>first</c> or <c>firstOrNull</c>, the last two with or without a predicate. A sequence kept as a
/// value is refused.
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>The steps of a sequence the subset fuses into its loop.</summary>
  private static readonly HashSet<string> _sequenceSteps = new(System.StringComparer.Ordinal) { "takeWhile", "filter", "filterNot", "map", "mapNotNull" };

  /// <summary>The calls that end a sequence the subset fuses into its loop.</summary>
  private static readonly HashSet<string> _sequenceEnds = new(System.StringComparer.Ordinal) { "toList", "first", "firstOrNull", "associate" };

  /// <summary>
  /// A call that ends a chain from a sequence, lowered as one loop; <see langword="null"/>
  /// where the call is none. Each element is made only when the one before it has gone through every
  /// step, and the function of the next element is called only where the chain asks for one more: the
  /// order of the lambdas' effects is the sequence's.
  /// </summary>
  private IrExpr? GeneratedSequence(KMember member, KCall call) {
    if (!_sequenceEnds.Contains(member.Name) || call.Arguments.Count > 0 && call.Trailing is not null)
      return null;

    if (call is { Trailing: null, Arguments: [not KLambda] } && this.StepLambda(call) is { } calling)
      call = call with { Arguments = [calling] };

    var steps = new List<(string Name, KLambda Lambda)>();
    var source = member.Receiver;
    while (source is KCall { Callee: KMember { Safe: false } inner } step) {
      if (InstanceFilter(inner, step) is { } instances)
        steps.Insert(0, ("mapNotNull", instances));
      else if (_sequenceSteps.Contains(inner.Name) && step.Arguments.Count == (step.Trailing is null ? 1 : 0) && this.StepLambda(step) is { } lambda)
        steps.Insert(0, (inner.Name, lambda));
      else
        break;

      source = inner.Receiver;
    }

    if (source is KCall { Callee: KMember { Safe: false, Name: "lineSequence" or "asSequence" } origin, Arguments: [], Trailing: null })
      return this.ElementSequence(origin, member, call, steps);

    if (source is not KCall { Callee: KName { Name: "generateSequence" } } generator || this.Scope.FindFunction("generateSequence") is not null || this._functions.ContainsKey("generateSequence"))
      return null;

    if (member.Safe)
      throw Refuse(KotlinFrontend.Function, member, $"?.{member.Name} of a sequence is outside the imported subset");

    var given = generator.Trailing is { } trailing ? [.. generator.Arguments, trailing] : generator.Arguments;
    if (given is not ([KLambda] or [_, KLambda]) || given.Any(argument => argument is KNamedArgument))
      throw Refuse(KotlinFrontend.Function, generator, "generateSequence of anything but a seed and a lambda or a lambda alone is outside the imported subset");

    var next = (KLambda)given[^1];
    var ending = EndingOf(member, call);
    var statements = new List<IrStmt>();
    var saved = this._pending.ToList();
    this._pending.Clear();

    // The element: the seed, then what the function of the next element gives; a null ends the sequence.
    IrExpr? seed = given.Count == 2 ? this.Expression(given[0], null) : null;
    if (seed is not null && this.IsChar(seed))
      this.RequireChars(given[0], "a sequence");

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

    var (value, leaves) = this.Fuse(steps, member, call, ending, Local(current), body, statements);

    // The next element, unless the loop always ends with the first: first() straight after the steps that map.
    if (!leaves)
      body.Add(Advance(Local(current)));
    statements.Add(new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock(body)));
    this.Restore(saved, statements);
    return value;
  }

  /// <summary>
  /// A chain from <c>lineSequence()</c> of a string or <c>asSequence()</c> of a list or a set (#4783): a loop over the lines
  /// or the elements; <see langword="null"/> where the receiver is none of them or the program has an extension of the name.
  /// The lines are parted before the loop, which nothing can observe: a string does not change.
  /// </summary>
  private IrExpr? ElementSequence(KMember origin, KMember member, KCall call, List<(string Name, KLambda Lambda)> steps) {
    if (this.ProbedType(origin.Receiver) is not { } probed || member.Name == "associate" && LambdaOf(call) is null)
      return null;

    var type = probed.IsOptional ? probed.Underlying! : probed;
    var lines = origin.Name == "lineSequence";
    if (lines ? !type.IsString : !type.IsList && type.Kind != IrTypeKind.Set)
      return null;

    if (this.ExtensionsOf(this._extensions, type, origin.Name) is not null)
      return null;

    if (member.Safe)
      throw Refuse(KotlinFrontend.Function, member, $"?.{member.Name} of a sequence is outside the imported subset");

    var ending = EndingOf(member, call);
    var statements = new List<IrStmt>();
    var saved = this._pending.ToList();
    this._pending.Clear();
    var receiver = this.Value(this.Expression(origin.Receiver, null));
    var elements = lines ? this.Lines(receiver) : receiver;
    this.Flush(statements);
    var source = this.NewLocal("source", elements.Type);
    statements.Add(new IrDeclare(source, elements));
    var current = this.NewLocal("element", elements.Type.Element!);
    var body = new List<IrStmt>();
    var (value, _) = this.Fuse(steps, member, call, ending, Local(current), body, statements);
    statements.Add(new IrForEachCollection(Local(source), EnumerationMode.Checked, current, null, new IrBlock(body)));
    this.Restore(saved, statements);
    return value;
  }

  /// <summary>The lambda of the call that ends a chain: the predicate of <c>first</c> and <c>firstOrNull</c> or the pairs of <c>associate</c>; <see langword="null"/> where it has none.</summary>
  private static KLambda? EndingOf(KMember member, KCall call) {
    var ending = LambdaOf(call);
    return call.Arguments.Count > (call.Trailing is null && ending is not null ? 1 : 0) || member.Name == "toList" && ending is not null || member.Name == "associate" && ending is null
      ? throw Refuse(KotlinFrontend.Function, call, $"{member.Name} of a sequence with these arguments is outside the imported subset")
      : ending;
  }

  /// <summary>
  /// What one element goes through: the steps, each inside the one before it - a filter that fails skips the rest, a
  /// takeWhile that fails ends the loop - and then the end, whose local goes to <paramref name="before"/>, the statements
  /// before the loop. The value of the chain after the loop, and whether the loop always ends with its first element.
  /// </summary>
  private (IrExpr Value, bool Leaves) Fuse(List<(string Name, KLambda Lambda)> steps, KMember member, KCall call, KLambda? ending, IrExpr value, List<IrStmt> body, List<IrStmt> before) {
    var into = body;
    foreach (var (name, lambda) in steps) {
      switch (name) {
        case "map" or "mapNotNull": {
          // A lambda that ends in a nullable variable, { it }, gives its null too, which mapNotNull drops.
          var produced = this.InferResult(lambda, [value.Type], name, this.IsChar(value), nullable: true);
          value = Local(this.Inline(lambda, name, [value], produced, into)!);
          if (name == "map" || !produced.IsOptional)
            break;

          var present = this.NewLocal("present", produced.Underlying!);
          var kept = new List<IrStmt> { new IrDeclare(present, new IrUnwrap(value) { IsTested = true }) };
          into.Add(new IrIf(Not(new IrIsNone(value)), new IrBlock(kept), null));
          if (this.IsChar(value))
            this._charLocals.Add(present);

          (into, value) = (kept, Local(present));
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

    if (member.Name != "associate" && this.IsChar(value))
      this.RequireChars(steps.Count > 0 ? steps[^1].Lambda : call, "a sequence");

    switch (member.Name) {
      case "toList": {
        var list = this.NewLocal("list", this.Checked(IrType.List(value.Type), call));
        before.Add(new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, list.Type, [])));
        into.Add(new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(list), value])));
        return (Local(list), false);
      }
      case "associate": {
        var produced = this.InferResult(ending!, [value.Type], member.Name, this.IsChar(value));
        if (this.ContainerOf(produced) is not { } pair || !this.IsTuple(pair) || this._entries.Contains(pair) || pair.Fields.Count != 2)
          throw Refuse(KotlinFrontend.Function, ending!, $"associate of a lambda that gives {this.An(produced)}, not a Pair, is outside the imported subset");

        var map = this.NewLocal("associated", this.PairMap(pair, call));
        before.Add(new IrDeclare(map, new IrCollection(IrCollectionOp.MapNew, map.Type, [])));
        into.Add(PutPair(Local(map), Local(this.Inline(ending!, member.Name, [value], produced, into)!), pair));
        return (Local(map), false);
      }
    }

    if (value.Type.IsOptional)
      throw Refuse(KotlinFrontend.Type, call, $"{member.Name} of a sequence of nullable elements is outside the imported subset");

    var found = this.NewLocal("found", this.Nullable(value.Type, call));
    before.Add(new IrDeclare(found, new IrNone(found.Type)));
    IrExpr result = member.Name == "firstOrNull" ? Local(found) : new IrConditional(new IrIsNone(Local(found)),
      new IrThrowExpression(value.Type, this.NewException(IrExceptionClass.KeyNotFoundException, ending is null ? "Sequence is empty." : "Sequence contains no element matching the predicate.")),
      new IrUnwrap(Local(found)) { IsTested = true });
    List<IrStmt> hit = [new IrAssign(found, new IrSome(value)), new IrBreak()];
    if (ending is null) {
      into.AddRange(hit);
      return (result, ReferenceEquals(into, body));
    }

    var matches = this.Inline(ending, member.Name, [value], IrType.Bool, into)!;
    into.Add(new IrIf(Local(matches), new IrBlock(hit), null));
    return (result, false);
  }

}
