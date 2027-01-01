using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Dynamic;
using Polypiler.Core.IR;
using Polypiler.Core.Recognize;

namespace Polypiler.Core.Optimize.Specialize;

public static partial class DeDynamicize {

  private sealed partial class Walker {

    private Dictionary<string, string> _names = [];

    /// <summary>The locals the rewrite adds, each holding a value of a union it reads twice: declared at the start of the body.</summary>
    private readonly List<IrLocal> _temporaries = [];

    /// <summary>How many lambdas the rewrite is inside: a return there is the lambda's, not the function's.</summary>
    private int _lambdaDepth;

    /// <summary>The names of every temporary the rewrite added, in the function and in its lambdas.</summary>
    private readonly HashSet<string> _temporaryNames = new(System.StringComparer.Ordinal);

    /// <summary>The boxes the rewrite made of values of a union, each with the value it boxes, so that a box made a union again is that value.</summary>
    private readonly Dictionary<IrExpr, IrExpr> _boxed = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The function with the walk's findings applied: the typed locals and parameters, their assignments
    /// unboxed and their reads boxed, boxes cancelled, operations of exact operands expanded, payloads
    /// read where their tag is proven marked as tested, branches no value reaches folded, and calls
    /// sent to their clones.
    /// </summary>
    public IrFunction Rewrite(string name, Dictionary<string, string> names) {
      this._names = names;
      var body = (IrBlock)this.Rewritten(this.Function.Body, this._entry);
      // A temporary of an operand the rewrite tried to expand and then kept is in no statement.
      var bound = IrTree.Nodes(body).OfType<IrBind>().Select(bind => bind.Local).ToHashSet();
      var temporaries = this._temporaries.Where(bound.Contains).ToList();
      if (temporaries.Count > 0)
        body = body with { Statements = [.. temporaries.Select(local => (IrStmt)new IrDeclare(local, null)), .. body.Statements] };
      return this.Function with {
        Name = name,
        ReturnType = this.ReturnType,
        Parameters = [.. this.Function.Parameters.Select(this.Local)],
        Locals = [.. this.Function.Locals.Select(this.Local), .. temporaries],
        Body = body
      };
    }

    private IrLocal Local(IrLocal local) => this.Retyped.TryGetValue(local, out var typed) ? typed.Local : this.Unioned.TryGetValue(local, out var union) ? union.Local
      : this.Optionals.TryGetValue(local, out var optional) ? optional.Local : local;

    /// <summary>What a walk on the places of the function found: every parameter, local and result.</summary>
    public IEnumerable<DynamicPlace> Places(string name) {
      DynamicFact Declared(IrType type) => DynamicFact.Proven(Program.Exact(type));
      for (var index = 0; index < this.Function.Parameters.Count; ++index) {
        var parameter = this.Function.Parameters[index];
        var fact = this.Retyped.TryGetValue(parameter, out var typed) ? DynamicFact.Proven(typed.Type)
          : this.Unioned.TryGetValue(parameter, out var union) ? DynamicFact.Proven(union.Type)
          : parameter.Type.IsVariant ? this._domain.Unknown : Declared(parameter.Type);
        yield return new(name, parameter.Name, DynamicPlaceKind.Parameter, fact,
          fact.Type is DynamicVariant ? (this.Signature is null && this.Function.IsPublic ? "a parameter of a public function, which the host may call with any value" : "a parameter whose calls pass more than one type") : null);
      }

      foreach (var local in this.Function.Locals.Where(local => !this.Function.Parameters.Contains(local))) {
        var fact = this.Retyped.TryGetValue(local, out var typed) ? DynamicFact.Proven(typed.Type)
          : this.Unioned.TryGetValue(local, out var union) ? DynamicFact.Proven(union.Type)
          : this.Optionals.TryGetValue(local, out var optional) ? DynamicFact.Proven(optional.Element)
          : !local.Type.IsVariant ? Declared(local.Type)
          : this._escaping.Contains(local) ? this._domain.Unknown
          : this._reaching.TryGetValue(local, out var read) ? read : this._assigned.GetValueOrDefault(local, this._domain.Unreachable);
        string? reason = null;
        if (local.Type.IsVariant && !this.Retyped.ContainsKey(local) && !this.Unioned.ContainsKey(local) && !this.Optionals.ContainsKey(local))
          reason = this._escaping.Contains(local) ? "captured, bound or written where the analysis does not follow it"
            : this._reasons.GetValueOrDefault(local) ?? (fact.Type is DynamicNothing ? "never assigned nor read" : fact.Type is DynamicOptional { Missing: not DynamicMissing.None } ? "read where it may still be missing" : "holds more than one type");
        yield return new(name, local.Name, DynamicPlaceKind.Local, fact.Type is DynamicVariant ? this._domain.Unknown : fact, reason);
      }

      if (this.Function.ReturnType.Representation != IrType.Void) {
        var result = this.ResultUnion is { } union ? DynamicFact.Proven(union) : !this.ReturnType.IsVariant ? Declared(this.ReturnType) : this.Signature is null ? this._domain.Unknown : this.Returned;
        yield return new(name, name, DynamicPlaceKind.Result, result.Type is DynamicVariant ? this._domain.Unknown : result,
          this.ReturnType.IsVariant ? (this.Signature is null ? "the result of a function the host or a dynamic call may call" : "returns more than one type") : null);
      }
    }

    #region Statements

    private IrStmt Rewritten(IrStmt statement, DynamicState<IrLocal>? inherited) {
      var state = this._before.TryGetValue(statement, out var known) ? known : inherited;
      switch (statement) {
        case IrBlock block:
          var current = state;
          var statements = new List<IrStmt>();
          foreach (var inner in block.Statements) {
            statements.Add(this.Rewritten(inner, current));
            current = this._before.TryGetValue(inner, out var next) ? next : current;
          }

          return block with { Statements = statements };
        case IrAssign assign when this.Retyped.TryGetValue(assign.Local, out var typed):
          if (this.Stores(assign.Value, state, typed.Type))
            return assign with { Local = typed.Local, Value = this.Unboxed(assign.Value, state, typed.Type) };
          // A dead store: no read sees it; its value is evaluated for its effects alone.
          var effect = this.Rewritten(assign.Value, state);
          return IrShape.IsSideEffectFree(effect) && IrShape.IsTrapFree(effect) ? new IrBlock([]) { Origins = assign.Origins } : new IrExprStmt(effect) { Origins = assign.Origins };
        case IrAssign assign when this.Unioned.TryGetValue(assign.Local, out var union):
          if (this.Member(assign.Value, state, union.Type) is { } stored)
            return assign with { Local = union.Local, Value = stored };
          var lost = this.Rewritten(assign.Value, state);
          return IrShape.IsSideEffectFree(lost) && IrShape.IsTrapFree(lost) ? new IrBlock([]) { Origins = assign.Origins } : new IrExprStmt(lost) { Origins = assign.Origins };
        case IrAssign assign when this.Optionals.TryGetValue(assign.Local, out var optional):
          if (this.Holds(assign.Value, state, optional))
            return assign with { Local = optional.Local, Value = this.Optional(assign.Value, state, optional) };
          var unheld = this.Rewritten(assign.Value, state);
          return IrShape.IsSideEffectFree(unheld) && IrShape.IsTrapFree(unheld) ? new IrBlock([]) { Origins = assign.Origins } : new IrExprStmt(unheld) { Origins = assign.Origins };
        case IrDeclare declare when this.Optionals.TryGetValue(declare.Local, out var optional):
          return declare with {
            Local = optional.Local,
            Initializer = declare.Initializer is null || !this.Holds(declare.Initializer, state, optional) ? Initial(optional) : this.Optional(declare.Initializer, state, optional)
          };
        case IrDeclare declare when this.Unioned.TryGetValue(declare.Local, out var union):
          return declare with { Local = union.Local, Initializer = declare.Initializer is null ? null : this.Member(declare.Initializer, state, union.Type) };
        case IrDeclare declare when this.Retyped.TryGetValue(declare.Local, out var typed):
          return declare with {
            Local = typed.Local,
            Initializer = declare.Initializer is null || !this.Stores(declare.Initializer, state, typed.Type) ? null : this.Unboxed(declare.Initializer, state, typed.Type)
          };
        case IrGlobalAssign assign when this._program.TypedGlobals.TryGetValue(assign.Global.Name, out var global):
          return assign with { Global = global.Global, Value = this.Unboxed(assign.Value, state, global.Type) };
        case IrReturn { Value: { } value } result when this._lambdaDepth == 0 && this.ResultUnion is { } union:
          return result with { Value = this.Member(value, state, union) ?? Zero(this.ReturnType) };
        case IrReturn { Value: { } value } result when this._lambdaDepth == 0 && !this.ReturnType.IsVariant && this.Function.ReturnType.IsVariant:
          return result with { Value = this.Unboxed(value, state, (DynamicExact)this.Returned.Type) };
        case IrIf conditional when this._reached.TryGetValue(conditional, out var reached) && reached != (true, true) && reached != (false, false)
          && Pure(conditional.Condition):
          // A tag test whose one branch no value reaches is the other branch.
          var kept = reached.Then ? conditional.Then : conditional.Else ?? new IrBlock([]);
          return this.Rewritten(kept, state);
      }

      var expressions = IrTree.Expressions(statement);
      var condition = this._conditions.TryGetValue(statement, out var tested) ? tested : state;
      return IrTree.With(statement, [.. expressions.Select(expression => this.Rewritten(expression, statement is IrWhile or IrDoWhile or IrFor ? condition : state))],
        [.. IrTree.Blocks(statement).Select(block => (IrBlock)this.Rewritten(block, state))]);
    }

    /// <summary>
    /// Whether a condition can be left out: it has no effect and never traps - tag tests among them, whose
    /// conversion of a tag to a narrower integer cannot fail, as every tag fits an <c>i16</c>.
    /// </summary>
    private static bool Pure(IrExpr condition) => condition switch {
      IrConvert { Contract: IrConversion.Trap } conversion => conversion.Type.Bits >= 16 && Tag(conversion.Operand) && Pure(conversion.Operand),
      IrVariantTagOf { Value: IrLocalRef } => true,
      IrVariantTagOf => false,
      _ => IrShape.IsSideEffectFreeNode(condition) && IrShape.IsTrapFreeNode(condition) && IrTree.Operands(condition).All(Pure)
    };

    /// <summary>Whether an expression is the tag of a variant, converted or not.</summary>
    private static bool Tag(IrExpr expression) => expression is IrVariantTagOf || expression is IrConvert conversion && Tag(conversion.Operand);

    /// <summary>Whether an assignment of a value to a local typed as an element stores one of it: the value is proven of the element where it is assigned; one that is not reaches no read.</summary>
    private bool Stores(IrExpr value, DynamicState<IrLocal>? state, DynamicExact type)
      => state is null || this.Eval(value, state).Type.Plain == type;

    /// <summary>
    /// A value of a place that is a closed union - a local, a parameter of a clone, a result - from an
    /// expression of the dynamic type proven of one of its members, or of a union of some of them: that
    /// member made of the payload, or the member the tag names; <see langword="null"/> for a value of
    /// none of them, which no read sees.
    /// </summary>
    private IrExpr? Member(IrExpr value, DynamicState<IrLocal>? state, DynamicUnion union) {
      if (state is null)
        return null;
      var type = union.ToIrType()!;
      switch (this.Eval(value, state).Type.Plain) {
        case DynamicExact member when union.Members.Contains(member):
          return new IrUnionOf(type, type.UnionType!.Members.ToList().IndexOf(member.Type), this.Unboxed(value, state, member));
        case DynamicUnion held when Within(held, union):
          return this.Unboxed(this.Rewritten(value, state), held, union);
        default:
          return null;
      }
    }

    /// <summary>
    /// A value of the dynamic type proven of one of the members of a union, as a value of a union of
    /// those members or more: the value the rewrite boxed itself, or the member the tag names, the
    /// value evaluated once.
    /// </summary>
    private IrExpr Unboxed(IrExpr boxed, DynamicUnion held, DynamicUnion union) {
      var type = union.ToIrType()!;
      if (this._boxed.TryGetValue(boxed, out var source) && source.Type == type)
        return source;
      var members = type.UnionType!.Members.ToList();
      var (first, again) = this.Once(boxed);
      var exact = held.Members.OfType<DynamicExact>().ToList();
      IrExpr Member(DynamicExact member) => new IrUnionOf(type, members.IndexOf(member.Type), new IrVariantValue(again, member.BoxTag!.Value) { IsTested = true });
      var made = Member(exact[^1]);
      for (var index = exact.Count - 2; index >= 0; --index)
        made = new IrConditional(new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(index == 0 ? first : again), new IrConst(IrType.I32, (long)exact[index].BoxTag!.Value)), Member(exact[index]), made);
      return made;
    }

    /// <summary>A value read more than once, evaluated once: a variable as it is, any other value assigned to a temporary first.</summary>
    private (IrExpr First, IrExpr Again) Once(IrExpr value) {
      if (value is IrLocalRef)
        return (value, value);
      var taken = this.Function.Parameters.Concat(this.Function.Locals).Concat(this._lambdaParameters).Concat(this._lambdaLocals).Select(local => local.Name).ToHashSet(System.StringComparer.Ordinal);
      var name = "union1";
      for (var number = 2; taken.Contains(name) || this._temporaryNames.Contains(name); ++number)
        name = "union" + number;
      var temporary = new IrLocal(name, value.Type);
      this._temporaries.Add(temporary);
      this._temporaryNames.Add(name);
      return (new IrBind(temporary, value), new IrLocalRef(temporary));
    }

    /// <summary>A value of a union where a variant is expected: the box of the member it holds, chosen by its tag, the value evaluated once.</summary>
    private IrExpr Boxed(IrExpr value, DynamicUnion union) {
      var type = value.Type.UnionType!;
      var (first, again) = this.Once(value);
      IrExpr Box(int index) => new IrVariantOf(union.Members.OfType<DynamicExact>().Single(member => member.Type == type.Members[index]).BoxTag!.Value,
        new IrUnionValue(again, index) { IsTested = true });
      var boxed = Box(type.Members.Count - 1);
      for (var index = type.Members.Count - 2; index >= 0; --index)
        boxed = new IrConditional(new IrBinary(IrBinaryOp.Equal, new IrUnionTagOf(index == 0 ? first : again), new IrConst(IrType.I32, index)), Box(index), boxed);
      this._boxed[boxed] = value;
      return boxed;
    }

    /// <summary>A value of a union no path reaches, which only a statement the walk never reached holds: its first member's zero.</summary>
    private static IrUnionOf Zero(IrType union) {
      var member = union.UnionType!.Members[0];
      return new IrUnionOf(union, 0, member.IsString ? new IrStrConst("") : new IrConst(member, 0));
    }

    /// <summary>A value of a typed local, parameter or result from an expression of the dynamic type: the payload of its box, which the facts prove of the tag.</summary>
    private IrExpr Unboxed(IrExpr value, DynamicState<IrLocal>? state, DynamicExact type) {
      var rewritten = this.Rewritten(value, state);
      var tag = type.BoxTag!.Value;
      if (rewritten is IrVariantOf { Value: { } payload } box && box.Tag == tag)
        return payload;
      var tested = state is not null && this.Eval(value, state) is { IsStatic: true, Type: DynamicExact proven } && proven.BoxTag == tag;
      return tested ? this.Payload(rewritten, tag) : new IrVariantValue(rewritten, tag);
    }

    #endregion

    #region Expressions

    private IrExpr Rewritten(IrExpr expression, DynamicState<IrLocal>? state) {
      if (expression is IrLambda lambda)
        return this.Rewritten(lambda);
      if (state is not null && this._table.Classify(expression) is { } call && this.Expanded(expression, call, state) is { } expanded)
        return expanded;

      if (expression is IrCall direct && this.Calls.TryGetValue(direct, out var site)
          && (site.Target is not null || this._program.Walkers[Program.Key(site.Function, null)].ReturnType != direct.Type))
        return this.Cloned(direct, site, state);

      // The body of a block value no walk followed: its calls are sent where they go, its variables stay as they are (#1994).
      if (expression is IrBlockValue block)
        return new IrBlockValue((IrBlock)this.Rewritten(block.Body, null), this.Rewritten(block.Value, null)) { Origins = block.Origins };

      var operands = IrTree.Operands(expression);
      var rebuilt = operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(operand => this.Rewritten(operand, state))]);
      switch (rebuilt) {
        case IrLocalRef reference when this.Retyped.TryGetValue(reference.Local, out var typed):
          return new IrVariantOf(typed.Type.BoxTag!.Value, new IrLocalRef(typed.Local)) { Origins = reference.Origins };
        case IrGlobalRef reference when this._program.TypedGlobals.TryGetValue(reference.Global.Name, out var global):
          return new IrVariantOf(global.Type.BoxTag!.Value, new IrGlobalRef(global.Global)) { Origins = reference.Origins };
        case IrLocalRef reference when this.Unioned.TryGetValue(reference.Local, out var union):
          return this.Boxed(new IrLocalRef(union.Local), union.Type);
        case IrLocalRef reference when this.Optionals.TryGetValue(reference.Local, out var optional):
          return this.Boxed(reference, optional);
        case IrVariantValue value when this.Unwrapped(value) is { } unwrapped:
          return unwrapped;
        case IrVariantValue { Value: IrVariantOf { Value: { } payload } box } value when box.Tag == value.Tag:
          return payload;
        case IrVariantValue { IsTested: false } value when state is not null && expression is IrVariantValue original
          && this.Eval(original.Value, state) is { IsStatic: true, Type: DynamicExact proven } && proven.BoxTag == value.Tag:
          return value with { IsTested = true };
        case IrVariantTagOf { Value: IrVariantOf { Value: var payload } box } when payload is null || IrShape.IsSideEffectFree(payload) && IrShape.IsTrapFree(payload):
          return new IrConst(IrType.I32, (long)box.Tag);
        default:
          return rebuilt;
      }
    }

    /// <summary>
    /// A lambda with the walk's findings applied to its body as to the function's (#1976): its captures,
    /// parameters and locals the typed locals where the walk typed them, the temporaries its body needs
    /// declared at its start.
    /// </summary>
    private IrLambda Rewritten(IrLambda lambda) {
      var outer = this._temporaries.ToList();
      this._temporaries.Clear();
      ++this._lambdaDepth;
      var body = (IrBlock)this.Rewritten(lambda.Body, null);
      --this._lambdaDepth;
      var temporaries = this._temporaries.ToList();
      this._temporaries.Clear();
      this._temporaries.AddRange(outer);
      if (temporaries.Count > 0)
        body = body with { Statements = [.. temporaries.Select(local => (IrStmt)new IrDeclare(local, null)), .. body.Statements] };
      return lambda with {
        Captures = [.. lambda.Captures.Select(this.Local)],
        Parameters = [.. lambda.Parameters.Select(this.Local)],
        Locals = [.. lambda.Locals.Select(this.Local), .. temporaries],
        Body = body
      };
    }

    /// <summary>An operation of the table whose operands are proven exact, expanded to typed IR; <see langword="null"/> where it keeps the helper.</summary>
    private IrExpr? Expanded(IrExpr expression, DynamicCall call, DynamicState<IrLocal> state) {
      var leftFact = this.Eval(call.Left, state);
      var rightFact = call.Right is null ? DynamicFact.Proven(DynamicType.Nothing) : this.Eval(call.Right, state);
      var (left, leftType) = this.Operand(call.Left, leftFact, state);
      var (right, rightType) = call.Right is null ? (null, DynamicType.Nothing) : this.Operand(call.Right, rightFact, state);
      if (left.Type.IsVariant && (call.Right is null || right!.Type.IsVariant))
        return null;
      if (this._table.Result(call.Operation, leftType, rightType) is not DynamicExact { BoxTag: not null } result
        || this._table.Expand(call.Operation, left, leftType, right, rightType) is not { } expanded
        || expanded.Type != result.Type
        || IrTree.Nodes(expanded).OfType<IrCall>().Any(inner => !this._program.Functions.ContainsKey(inner.Function)))
        return null;
      if (expression.Type.IsVariant)
        return new IrVariantOf(result.BoxTag!.Value, expanded) { Origins = expression.Origins };
      return expanded.Type == expression.Type ? expanded with { Origins = expression.Origins } : null;
    }

    /// <summary>An operand as the table's expansion takes it: typed where its fact is a proven exact element with a tag, the rewritten variant otherwise.</summary>
    private (IrExpr Operand, DynamicType Element) Operand(IrExpr operand, DynamicFact fact, DynamicState<IrLocal> state) {
      var rewritten = this.Rewritten(operand, state);
      if (!operand.Type.IsVariant)
        return (rewritten, fact.Type);
      if (fact is not { IsStatic: true, Type: DynamicExact { BoxTag: not null } exact })
        return (rewritten, fact.Type is DynamicExact ? DynamicType.Variant : fact.Type);
      return rewritten is IrVariantOf { Value: { } payload } box && box.Tag == exact.BoxTag
        ? (payload, exact)
        : (this.Payload(rewritten, exact.BoxTag!.Value), exact);
    }

    /// <summary>
    /// A call sent to the clone its arguments chose, or to the function itself where its result was
    /// narrowed: the typed arguments unboxed, an argument of a union made the union, a typed result
    /// boxed again where a variant is expected.
    /// </summary>
    private IrExpr Cloned(IrCall call, CallSite site, DynamicState<IrLocal>? state) {
      var arguments = new List<IrExpr>();
      for (var index = 0; index < call.Arguments.Count; ++index) {
        var parameter = site.Target?.Parameters[index];
        if (parameter is DynamicUnion union) {
          arguments.Add(this.Member(call.Arguments[index], state, union) ?? Zero(union.ToIrType()!));
          continue;
        }

        var rewritten = this.Rewritten(call.Arguments[index], state);
        if (parameter is not DynamicExact exact)
          arguments.Add(rewritten);
        else
          arguments.Add(rewritten is IrVariantOf { Value: { } payload } box && box.Tag == exact.BoxTag ? payload : this.Payload(rewritten, exact.BoxTag!.Value));
      }

      var key = Program.Key(site.Function, site.Target);
      var walker = this._program.Walkers[key];
      var target = new IrCall(site.Target is null ? site.Function : this._names[key], walker.ReturnType, arguments) { Origins = call.Origins };
      return walker.ReturnType == call.Type ? target
        : walker.ResultUnion is { } result ? this.Boxed(target, result)
        : new IrVariantOf(((DynamicExact)walker.Returned.Type).BoxTag!.Value, target);
    }

    #endregion

  }

}
