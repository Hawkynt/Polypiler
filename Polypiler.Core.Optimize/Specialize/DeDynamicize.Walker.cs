using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Dynamic;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;
using Polypiler.Core.Recognize;

namespace Polypiler.Core.Optimize.Specialize;

public static partial class DeDynamicize {

  /// <summary>A call of a function of the module, and the clone it goes to; <see langword="null"/> for the function itself.</summary>
  private sealed record CallSite(string Function, Signature? Target, IReadOnlyList<DynamicFact> Arguments);

  /// <summary>A loop or a switch the walk is in: the states its breaks and, for a loop, its continues leave with.</summary>
  private sealed class Frame(bool loop) {

    public bool IsLoop { get; } = loop;

    public List<DynamicState<IrLocal>> Breaks { get; } = [];

    public List<DynamicState<IrLocal>> Continues { get; } = [];

  }

  /// <summary>
  /// The forward analysis of one function or clone: the state of the variant places before every
  /// statement, at every loop's condition and where each local was assigned or read; and from them the
  /// locals it types, and the function with them typed.
  /// </summary>
  private sealed partial class Walker {

    private readonly Program _program;
    private readonly DynamicFacts _domain;
    private readonly IDynamicSemantics _table;
    private readonly HashSet<IrLocal> _tracked = [];
    private readonly HashSet<IrLocal> _escaping;

    /// <summary>The variables a block value names: they change where the walk does not look, and it does not follow them (#1994).</summary>
    private readonly HashSet<IrLocal> _opaque;
    private readonly Dictionary<IrLocal, DynamicFact> _reaching = [];
    private readonly Dictionary<IrLocal, DynamicFact> _assigned = [];
    private readonly HashSet<IrLocal> _impure = [];
    private readonly Dictionary<IrLocal, HashSet<DynamicType>> _values = [];
    private readonly Dictionary<IrLocal, (DynamicFact Fact, string Where)> _first = [];
    private readonly Dictionary<IrLocal, string> _reasons = [];
    private readonly Dictionary<IrStmt, DynamicState<IrLocal>> _before = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrStmt, DynamicState<IrLocal>> _conditions = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrStmt, DynamicState<IrLocal>> _heads = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrStmt, (bool Then, bool Else)> _reached = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IrCall, List<DynamicFact>> _arguments = new(ReferenceEqualityComparer.Instance);
    private readonly Stack<Frame> _frames = new();
    private readonly Stack<List<DynamicState<IrLocal>>> _tries = new();
    private readonly HashSet<IrLocal> _captured = [];
    private readonly HashSet<IrLocal> _closureWritten = [];
    private readonly HashSet<IrLocal> _lambdaParameters = [];
    private readonly List<IrLocal> _lambdaLocals = [];
    private Dictionary<IrLocal, DynamicFact> _closed = [];
    private DynamicState<IrLocal> _entry;

    public Walker(Program program, IrFunction function, Signature? signature) {
      this._program = program;
      this._domain = program.Domain;
      this._table = program.Semantics;
      this.Function = function;
      this.Signature = signature;
      this._escaping = Escaping(function.Body);
      this._opaque = IrBlockValues.Named(function.Body);
      // A variable a block value names changes where the walk does not look (#1994): it is not followed at all.
      this._escaping.UnionWith(this._opaque);
      foreach (var parameter in function.Parameters.Where(parameter => parameter.Type.IsVariant && !this._opaque.Contains(parameter)))
        this._tracked.Add(parameter);
      foreach (var local in function.Locals.Where(local => local.Type.IsVariant && !function.Parameters.Contains(local) && !this._opaque.Contains(local)))
        this._tracked.Add(local);

      // The parameters and locals of every lambda are places of the walk too, and a local a lambda
      // captures is one place shared by the function and every closure over it (#1976).
      foreach (var lambda in IrTree.Nodes(function.Body).OfType<IrLambda>()) {
        foreach (var parameter in lambda.Parameters.Where(parameter => parameter.Type.IsVariant)) {
          this._tracked.Add(parameter);
          this._lambdaParameters.Add(parameter);
        }

        foreach (var local in lambda.Locals.Where(local => local.Type.IsVariant && !lambda.Parameters.Contains(local))) {
          this._tracked.Add(local);
          this._lambdaLocals.Add(local);
        }

        this._captured.UnionWith(lambda.Captures);
        this._closureWritten.UnionWith(Written(lambda.Body).Intersect(lambda.Captures));
      }

      this._captured.IntersectWith(this._tracked);
      this._closureWritten.IntersectWith(this._tracked);
      this._entry = this.Entry();
    }

    /// <summary>
    /// The state the body starts in: a parameter holds what the clone's signature says, else anything; a
    /// local the language's value of no assignment yet. A local a closure writes may also hold, from the
    /// start, whatever any of its assignments stores (#1976): a closure may run at any call.
    /// </summary>
    private DynamicState<IrLocal> Entry() {
      var facts = new List<KeyValuePair<IrLocal, DynamicFact>>();
      for (var index = 0; index < this.Function.Parameters.Count; ++index) {
        var parameter = this.Function.Parameters[index];
        if (parameter.Type.IsVariant && !this._opaque.Contains(parameter))
          facts.Add(new(parameter, this.Signature?.Parameters[index] is { } typed ? DynamicFact.Proven(typed) : this._domain.Unknown));
      }

      foreach (var local in this.Function.Locals.Where(local => local.Type.IsVariant && !this.Function.Parameters.Contains(local) && !this._opaque.Contains(local)).Concat(this._lambdaLocals))
        facts.Add(new(local, DynamicFact.Proven(Unassigned)));
      foreach (var parameter in this._lambdaParameters)
        facts.Add(new(parameter, this._domain.Unknown));
      return new(facts.Select(fact => this._closureWritten.Contains(fact.Key) ? new KeyValuePair<IrLocal, DynamicFact>(fact.Key, this._domain.Join(fact.Value, this.Closed(fact.Key))) : fact), this._domain.Unknown);
    }

    /// <summary>The join of every value a captured local is assigned anywhere, in the function or in a closure, as the last round found it.</summary>
    private DynamicFact Closed(IrLocal local) => this._closed.GetValueOrDefault(local, this._domain.Unreachable);

    public IrFunction Function { get; }

    public Signature? Signature { get; }

    /// <summary>The join of every value the function returns; the dynamic fact for a function that does not return a variant.</summary>
    public DynamicFact Returned { get; private set; }

    /// <summary>The join of every value the walk saw assigned to each global the analysis may type (#1977).</summary>
    public Dictionary<string, DynamicFact> GlobalWrites { get; } = new(StringComparer.Ordinal);

    /// <summary>The calls of functions of the module, and where each goes, after <see cref="Run"/>.</summary>
    public Dictionary<IrCall, CallSite> Calls { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The locals and parameters the walk types: each with its new local and its exact element.</summary>
    private Dictionary<IrLocal, (IrLocal Local, DynamicExact Type)> Retyped { get; } = [];

    /// <summary>The locals the walk makes closed unions (#1589): each with its new local and the union of exact elements it holds.</summary>
    private Dictionary<IrLocal, (IrLocal Local, DynamicUnion Type)> Unioned { get; } = [];

    /// <summary>The type the function or clone returns.</summary>
    private IrType ReturnType { get; set; } = IrType.Void;

    /// <summary>The union the function or clone returns where its result is one (#1589), else <see langword="null"/>.</summary>
    public DynamicUnion? ResultUnion { get; private set; }

    /// <summary>The locals the body, or a lambda in it, binds, steps or iterates with, or writes in a statement the walk does not model: they stay as they are.</summary>
    private static HashSet<IrLocal> Escaping(IrBlock body) {
      var escaping = new HashSet<IrLocal>();
      foreach (var node in IrTree.Nodes(body)) {
        if (node is IrBind bind)
          escaping.Add(bind.Local);
        else if (node is IrStep { Target: IrLocalRef target })
          escaping.Add(target.Local);
      }

      void Visit(IrStmt statement) {
        if (statement is IrFor { PerIteration.Count: > 0 } loop)
          escaping.UnionWith(loop.PerIteration);
        foreach (var block in IrTree.Blocks(statement))
          foreach (var inner in block.Statements)
            Visit(inner);
      }

      Visit(body);
      foreach (var lambda in IrTree.Nodes(body).OfType<IrLambda>())
        Visit(lambda.Body);
      return escaping;
    }

    public void Run() {
      this.Returned = this._domain.Unreachable;
      this.Block(this.Function.Body, this._entry);
      // A captured local holds the join of every value assigned it, in the function and in every closure
      // over it, which the walks find round after round, widened, until it stops growing (#1976). Out of
      // rounds, the captured locals stay as they are.
      for (var round = 0; this._captured.Count > 0; ++round) {
        var closed = this._captured.ToDictionary(local => local,
          local => this._escaping.Contains(local) ? this._domain.Unknown : this._domain.Widen(this.Closed(local), this._assigned.GetValueOrDefault(local, this._domain.Unreachable)));
        if (closed.All(pair => pair.Value == this.Closed(pair.Key)))
          break;
        if (round >= this._program.Options.MostRounds) {
          this._escaping.UnionWith(this._captured);
          closed = this._captured.ToDictionary(local => local, _ => this._domain.Unknown);
        }

        this._closed = closed;
        this._entry = this.Entry();
        this.Block(this.Function.Body, this._entry);
      }
      if (!this.Function.ReturnType.IsVariant)
        this.Returned = DynamicFact.Proven(Program.Exact(this.Function.ReturnType));

      foreach (var (call, arguments) in this._arguments) {
        var (_, clone) = this._program.Call(call.Function, arguments);
        this.Calls[call] = new(call.Function, clone, arguments);
      }

      // A local every read of which sees one exact type is that type; an assignment of another value
      // reaches no read, so it is a dead store, which the rewrite keeps only for its effects. A local
      // no read sees is the one exact type of every value assigned it but the initial Empty.
      foreach (var local in this._tracked.Where(local => !this._escaping.Contains(local) && !this.Function.Parameters.Contains(local) && !this._lambdaParameters.Contains(local) && !this._impure.Contains(local))) {
        var values = this._values.GetValueOrDefault(local, []);
        var fact = this._reaching.TryGetValue(local, out var read) ? read
          : DynamicFact.Proven(values.Where(value => value != Unassigned).Aggregate(DynamicType.Nothing, (joined, value) => DynamicType.Join(joined, value, this._domain.Policy)));
        if (fact is { IsStatic: true, Type.Plain: DynamicExact { BoxTag: not null } exact }
            && values.All(value => value.Plain == exact || DynamicType.Meet(value.Plain, exact, this._domain.Policy) is DynamicNothing))
          this.Retyped[local] = (local with { Type = exact.Type }, exact);
        else if (this._program.Options.Unions && !this._captured.Contains(local) && !this._lambdaLocals.Contains(local) && fact is { IsStatic: true, Type.Plain: DynamicUnion union } && union.ToIrType() is { } type
            && union.Members.All(member => member is DynamicExact { BoxTag: not null })
            && values.All(value => union.Members.Contains(value.Plain) || Within(value.Plain, union) || DynamicType.Meet(value.Plain, union, this._domain.Policy) is DynamicNothing))
          // A local of two to four exact types, each value it is assigned one of them or a union of some of them, is their union.
          this.Unioned[local] = (local with { Type = type }, union);
        else
          // A local of one exact type that may still hold Empty or Null is an optional of them (#2029);
          // a target that writes no such optional is given a variant again (IrMissingSets.ToVariants).
          this.MakeOptional(local, fact, values);
      }

      if (this.Signature is { } signature)
        for (var index = 0; index < this.Function.Parameters.Count; ++index) {
          var parameter = this.Function.Parameters[index];
          if (signature.Parameters[index] is DynamicExact exact)
            this.Retyped[parameter] = (parameter with { Type = exact.Type }, exact);
          else if (signature.Parameters[index] is DynamicUnion union)
            this.Unioned[parameter] = (parameter with { Type = union.ToIrType()! }, union);
        }

      this.ResultUnion = null;
      var narrows = this.Function.ReturnType.IsVariant && this._program.Narrows(this.Function, this.Signature);
      if (narrows && this.Returned is { IsStatic: true, Type.Plain: DynamicExact { BoxTag: not null } result })
        this.ReturnType = result.Type;
      else if (narrows && this._program.Options.Unions && this.Returned is { IsStatic: true, Type.Plain: DynamicUnion returned } && Program.IsUnionOfTags(returned)) {
        this.ResultUnion = returned;
        this.ReturnType = returned.ToIrType()!;
      } else
        this.ReturnType = this.Function.ReturnType;
    }

    /// <summary>Whether an element is a union whose every member is a member of another union.</summary>
    private static bool Within(DynamicType element, DynamicUnion union) => element is DynamicUnion inner && inner.Members.All(union.Members.Contains);

    /// <summary>What the walk found, for a frontend that writes the typing itself.</summary>
    public DynamicFunctionTyping Typing(string name, bool kept, Dictionary<string, string> names) {
      IReadOnlyDictionary<IrLocal, DynamicType> Plain(DynamicState<IrLocal> state)
        => this._tracked.ToDictionary(local => local, local => state[local].Certainty == Certainty.Dynamic ? DynamicType.Variant : state[local].Type.Plain);
      return new(this.Function.Name, name, this.Signature is { } signature ? [.. signature.Parameters.Select(parameter => parameter as DynamicExact)] : null, kept,
        this.Retyped.ToDictionary(pair => pair.Key, pair => pair.Value.Type),
        this._tracked.ToDictionary(local => local, local => this._escaping.Contains(local) ? DynamicType.Variant : this._assigned.GetValueOrDefault(local, this._domain.Unreachable).Type.Plain),
        this._heads.ToDictionary<KeyValuePair<IrStmt, DynamicState<IrLocal>>, IrStmt, IReadOnlyDictionary<IrLocal, DynamicType>>(pair => pair.Key, pair => Plain(pair.Value), ReferenceEqualityComparer.Instance),
        this.Calls.ToDictionary<KeyValuePair<IrCall, CallSite>, IrCall, string>(pair => pair.Key, pair => pair.Value.Target is { } clone ? names[Program.Key(pair.Value.Function, clone)] : pair.Value.Function, ReferenceEqualityComparer.Instance),
        this.Returned with { Type = this.Returned.Type.Plain }, this.ReturnType) {
        Optionals = this.Optionals.ToDictionary(pair => pair.Key, pair => new IrMissingLocals.Storage(pair.Value.Local.Type, pair.Value.Present.BoxTag!.Value))
      };
    }

    /// <summary>The element of a local that holds the language's value of no assignment yet, Visual Basic's <c>Empty</c>.</summary>
    private static readonly DynamicType Unassigned = DynamicType.OfTag(IrVariantTag.Empty);

    #region Facts

    /// <summary>The fact of an expression in a state: of its tag for a variant, of its value for another type.</summary>
    private DynamicFact Eval(IrExpr expression, DynamicState<IrLocal> state) {
      if (this._table.Classify(expression) is { } call)
        return DynamicFact.Proven(this._table.Result(call.Operation, this.Eval(call.Left, state).Type, call.Right is null ? DynamicType.Nothing : this.Eval(call.Right, state).Type));

      switch (expression) {
        case IrVariantOf { Value: { Type.IsInteger: true } payload } made when IrVariants.PayloadType(made.Tag) == payload.Type && Constant(payload) is { } value:
          return DynamicFact.Proven(DynamicType.Exact(payload.Type, made.Tag, ValueRange.Of(value)));
        case IrVariantOf { Value: { Type.IsInteger: true } payload } made when IrVariants.PayloadType(made.Tag) == payload.Type && RangeOf(payload) is { } range:
          return DynamicFact.Proven(DynamicType.Exact(payload.Type, made.Tag, range));
        case IrVariantOf made:
          return DynamicFact.Proven(DynamicType.OfTag(made.Tag));
        case { Type.IsInteger: true } when Constant(expression) is { } value:
          return DynamicFact.Proven(DynamicType.Exact(expression.Type, null, ValueRange.Of(value)));
        case { Type.IsInteger: true } when RangeOf(expression) is { } range:
          return DynamicFact.Proven(DynamicType.Exact(expression.Type, null, range));
        case IrLocalRef reference when this._tracked.Contains(reference.Local):
          return state[reference.Local];
        case IrGlobalRef reference when this._program.Globals.TryGetValue(reference.Global.Name, out var global):
          return global;
        case IrConditional choice:
          return this._domain.Join(this.Eval(choice.WhenTrue, state), this.Eval(choice.WhenFalse, state));
        case IrCall direct when this._program.Functions.ContainsKey(direct.Function) && !this._table.IsHelper(direct.Function):
          return this._program.Call(direct.Function, [.. direct.Arguments.Select(argument => this.Eval(argument, state))], register: false).Result;
        case { Type.IsVariant: true }:
          return this._domain.Unknown;
        default:
          return DynamicFact.Proven(Program.Exact(expression.Type));
      }
    }

    /// <summary>
    /// The value of an integer expression of constants - negated, added, subtracted, multiplied or
    /// converted, as a frontend writes <c>-1</c> - where every step fits its type; <see langword="null"/>
    /// for every other expression.
    /// </summary>
    private static Int128? Constant(IrExpr expression) {
      Int128? value = expression switch {
        IrConst { Type.IsInteger: true } constant => IrOperators.Number(constant.Type, constant.Value),
        IrUnary { Op: IrUnaryOp.Negate or IrUnaryOp.NegateChecked } negation => -Constant(negation.Operand),
        IrConvert { Operand.Type.IsInteger: true } conversion => Constant(conversion.Operand),
        IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.AddChecked } sum => Constant(sum.Left) + Constant(sum.Right),
        IrBinary { Op: IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked } difference => Constant(difference.Left) - Constant(difference.Right),
        IrBinary { Op: IrBinaryOp.Multiply or IrBinaryOp.MultiplyChecked } product => Constant(product.Left) * Constant(product.Right),
        _ => null
      };
      return value is { } number && expression.Type.IsInteger && ValueRange.Of(expression.Type).Contains(number) ? number : null;
    }

    /// <summary>
    /// The range of a typed integer expression narrower than its type: a constant; an integer widened
    /// from a narrower one, as a frontend boxes an <c>i32</c> as the IV it is; <c>+</c>, <c>-</c> or
    /// <c>*</c> of such operands whose exact result lies in the type, so that it cannot wrap.
    /// <see langword="null"/> for every other expression.
    /// </summary>
    private static ValueRange? RangeOf(IrExpr expression) {
      static ValueRange Of(IrExpr operand) => RangeOf(operand) ?? ValueRange.Of(operand.Type);
      static bool Small(ValueRange range) => ValueRange.Of(IrType.I64).Covers(range);
      if (Constant(expression) is { } value)
        return ValueRange.Of(value);
      ValueRange? range = expression switch {
        IrConvert { Type.IsInteger: true, Operand.Type: { IsInteger: true, IsEnum: false } } conversion => Of(conversion.Operand),
        IrBinary { Type: { IsInteger: true, IsEnum: false }, Op: IrBinaryOp.Add or IrBinaryOp.AddChecked } sum when sum.Left.Type.IsInteger && sum.Right.Type.IsInteger
          => new ValueRange(Of(sum.Left).Min + Of(sum.Right).Min, Of(sum.Left).Max + Of(sum.Right).Max),
        IrBinary { Type: { IsInteger: true, IsEnum: false }, Op: IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked } difference when difference.Left.Type.IsInteger && difference.Right.Type.IsInteger
          => new ValueRange(Of(difference.Left).Min - Of(difference.Right).Max, Of(difference.Left).Max - Of(difference.Right).Min),
        IrBinary { Type: { IsInteger: true, IsEnum: false }, Op: IrBinaryOp.Multiply or IrBinaryOp.MultiplyChecked } product when product.Left.Type.IsInteger && product.Right.Type.IsInteger
          && Small(Of(product.Left)) && Small(Of(product.Right)) => Hull(Of(product.Left), Of(product.Right)),
        _ => null
      };
      return range is { } bounds && ValueRange.Of(expression.Type).Covers(bounds) && bounds != ValueRange.Of(expression.Type) ? bounds : null;

      static ValueRange Hull(ValueRange x, ValueRange y) => new(
        Int128.Min(Int128.Min(x.Min * y.Min, x.Min * y.Max), Int128.Min(x.Max * y.Min, x.Max * y.Max)),
        Int128.Max(Int128.Max(x.Min * y.Min, x.Min * y.Max), Int128.Max(x.Max * y.Min, x.Max * y.Max)));
    }

    /// <summary>Records what an expression reads: the facts of the tracked locals, and the arguments of the calls of the module's functions; the body of a lambda is walked where the lambda is made.</summary>
    private void Reads(IrExpr expression, DynamicState<IrLocal> state) {
      var pending = new Stack<IrExpr>();
      pending.Push(expression);
      while (pending.TryPop(out var node)) {
        if (node is IrLambda lambda) {
          this.Lambda(lambda, state);
          continue;
        }

        if (node is IrLocalRef reference && this._tracked.Contains(reference.Local))
          this.Reach(reference.Local, state[reference.Local], null);
        else if (node is IrCall call && this._program.Functions.ContainsKey(call.Function) && !this._table.IsHelper(call.Function)) {
          var facts = call.Arguments.Select(argument => this.Eval(argument, state)).ToList();
          this._arguments[call] = this._arguments.TryGetValue(call, out var known) ? [.. known.Zip(facts, this._domain.Join)] : facts;
        }

        foreach (var operand in IrTree.Operands(node))
          pending.Push(operand);
      }
    }

    /// <summary>
    /// The body of a lambda, walked where the lambda is made (#1976): its captures hold what they hold
    /// there or any value they are assigned anywhere, as the closure may run later; its parameters hold
    /// anything and its locals start unassigned. Its returns, loops and handlers are its own.
    /// </summary>
    private void Lambda(IrLambda lambda, DynamicState<IrLocal> state) {
      var entry = state;
      foreach (var captured in lambda.Captures.Where(this._tracked.Contains))
        entry = entry.With(captured, this._domain.Join(state[captured], this.Closed(captured)));
      foreach (var parameter in lambda.Parameters.Where(this._tracked.Contains))
        entry = entry.With(parameter, this._domain.Unknown);
      foreach (var local in lambda.Locals.Where(local => this._tracked.Contains(local) && !lambda.Parameters.Contains(local)))
        entry = entry.With(local, this._closureWritten.Contains(local) ? this._domain.Join(DynamicFact.Proven(Unassigned), this.Closed(local)) : DynamicFact.Proven(Unassigned));

      var returned = this.Returned;
      var frames = this._frames.ToArray();
      var tries = this._tries.ToArray();
      this._frames.Clear();
      this._tries.Clear();
      this.Block(lambda.Body, entry);
      this.Returned = returned;
      foreach (var frame in frames.Reverse())
        this._frames.Push(frame);
      foreach (var attempt in tries.Reverse())
        this._tries.Push(attempt);
    }

    /// <summary>
    /// Joins a fact into what a local holds where it is read, or into what it is assigned; keeps the
    /// first assignment and the one whose join made the assigned values a variant.
    /// </summary>
    private void Reach(IrLocal local, DynamicFact fact, IrStmt? assignment) {
      if (assignment is null) {
        this._reaching[local] = this._domain.Join(this._reaching.GetValueOrDefault(local, this._domain.Unreachable), fact);
        return;
      }

      (this._values.TryGetValue(local, out var values) ? values : this._values[local] = []).Add(fact.Type);
      var before = this._assigned.GetValueOrDefault(local, this._domain.Unreachable);
      var after = this._domain.Join(before, fact);
      this._assigned[local] = after;
      var where = Where(assignment);
      if (!this._first.ContainsKey(local) && Present(fact.Type) is not DynamicNothing)
        this._first[local] = (fact, where);
      if (after.Type.Level >= 5 && before.Type.Level < 5 && !this._reasons.ContainsKey(local)) {
        var first = this._first.TryGetValue(local, out var known) ? known : (Fact: fact, Where: where);
        this._reasons[local] = fact.Type is DynamicVariant ? $"assigned a value of any type{where}" : $"assigned {Present(first.Fact.Type)}{first.Where} and {Present(fact.Type)}{where}";
      }
    }

    /// <summary>An element without its missing values, as a reason names it.</summary>
    private static DynamicType Present(DynamicType type) => type is DynamicOptional optional ? optional.Value : type;

    /// <summary>Where a statement came from, as <c> at 12:5</c>; empty where nothing recorded it.</summary>
    private static string Where(IrStmt statement) => statement.Origins.OfType<SourceSpan>().FirstOrDefault() is { } span ? $" at {span.StartLine}:{span.StartColumn}" : "";

    #endregion

    #region Statements

    private DynamicState<IrLocal>? Join(IEnumerable<DynamicState<IrLocal>?> states) {
      DynamicState<IrLocal>? joined = null;
      foreach (var state in states.OfType<DynamicState<IrLocal>>())
        joined = joined is null ? state : joined.Join(state, this._domain);
      return joined;
    }

    private void Record(Dictionary<IrStmt, DynamicState<IrLocal>> table, IrStmt statement, DynamicState<IrLocal> state)
      => table[statement] = table.TryGetValue(statement, out var known) ? known.Join(state, this._domain) : state;

    private DynamicState<IrLocal>? Block(IrBlock block, DynamicState<IrLocal>? state) {
      foreach (var statement in block.Statements) {
        if (state is null)
          return null;
        state = this.Statement(statement, state);
      }

      return state;
    }

    private DynamicState<IrLocal>? Statement(IrStmt statement, DynamicState<IrLocal> state) {
      this.Record(this._before, statement, state);
      if (this._tries.TryPeek(out var attempt))
        attempt.Add(state);
      var after = this.Transfer(statement, state);
      if (after is not null && this._tries.TryPeek(out attempt))
        attempt.Add(after);
      return after;
    }

    private DynamicState<IrLocal>? Transfer(IrStmt statement, DynamicState<IrLocal> state) {
      switch (statement) {
        case IrBlock block:
          return this.Block(block, state);
        case IrAssign assign:
          this.Reads(assign.Value, state);
          this.Term(assign, state);
          return this.Assign(assign.Local, assign.Value, state, assign);
        case IrDeclare declare:
          if (declare.Initializer is null)
            return state;
          if (!IrShape.IsSideEffectFree(declare.Initializer) || !IrShape.IsTrapFree(declare.Initializer))
            this._impure.Add(declare.Local);
          this.Reads(declare.Initializer, state);
          return this.Assign(declare.Local, declare.Initializer, state, declare);
        case IrIf conditional:
          return this.If(conditional, state);
        case IrWhile loop:
          return this.Loop(loop, state, loop.Condition, null, loop.Body, null);
        case IrFor loop:
          return this.Loop(loop, state, loop.Condition, null, loop.Body, loop.Step);
        case IrDoWhile loop:
          return this.Loop(loop, state, null, loop.Condition, loop.Body, null);
        case IrSwitch choice:
          return this.Switch(choice, state);
        case IrBreak:
          this._frames.Peek().Breaks.Add(state);
          return null;
        case IrContinue:
          this._frames.First(frame => frame.IsLoop).Continues.Add(state);
          return null;
        case IrReturn result:
          if (result.Value is { } value) {
            this.Reads(value, state);
            this.Returned = this._domain.Join(this.Returned, this.Eval(value, state));
          }

          return null;
        case IrThrow thrown:
          this.Reads(thrown.Exception, state);
          return null;
        case IrRethrow or IrYieldBreak:
          return null;
        case IrTry attempt:
          return this.Try(attempt, state);
        case IrGlobalAssign assign when this._program.Typable.ContainsKey(assign.Global.Name):
          this.Reads(assign.Value, state);
          this.GlobalWrites[assign.Global.Name] = this._domain.Join(this.GlobalWrites.GetValueOrDefault(assign.Global.Name, this._domain.Unreachable), this.Eval(assign.Value, state));
          return state;
        case IrExprStmt or IrStore or IrFieldStore or IrGlobalAssign or IrWriteLine or IrYield or IrYieldFrom:
          foreach (var expression in IrTree.Expressions(statement))
            this.Reads(expression, state);
          return state;
        default:
          return this.Opaque(statement, state);
      }
    }

    private DynamicState<IrLocal> Assign(IrLocal local, IrExpr value, DynamicState<IrLocal> state, IrStmt statement) {
      if (!this._tracked.Contains(local))
        return state;
      var fact = this.Eval(value, state);
      this.Reach(local, fact, statement);
      return state.With(local, this._closureWritten.Contains(local) ? this._domain.Join(fact, this.Closed(local)) : fact);
    }

    private DynamicState<IrLocal>? If(IrIf conditional, DynamicState<IrLocal> state) {
      this.Reads(conditional.Condition, state);
      var then = this.Refine(conditional.Condition, state, true);
      var otherwise = this.Refine(conditional.Condition, state, false);
      var reached = this._reached.GetValueOrDefault(conditional);
      this._reached[conditional] = (reached.Then || then is not null, reached.Else || otherwise is not null);
      var end = then is null ? null : this.Block(conditional.Then, then);
      var other = otherwise is null ? null : conditional.Else is null ? otherwise : this.Block(conditional.Else, otherwise);
      return this.Join([end, other]);
    }

    /// <summary>
    /// A loop: its head joins the state before it with those its passes end in, until they no longer
    /// grow; after <see cref="DeDynamicizeOptions.MostRounds"/> passes every place it changes is dynamic,
    /// and one more pass records the states of that head.
    /// </summary>
    private DynamicState<IrLocal>? Loop(IrStmt loop, DynamicState<IrLocal> entry, IrExpr? test, IrExpr? testAfter, IrBlock body, IrBlock? step) {
      var head = entry;
      DynamicState<IrLocal>? exit;
      var counted = test is null ? null : this.Counted(test, body, step);
      for (var round = 0; ; ++round) {
        if (counted is not null)
          this.Begin(counted);
        var frame = new Frame(true);
        this._frames.Push(frame);
        DynamicState<IrLocal>? next;
        if (test is not null) {
          this.Record(this._conditions, loop, head);
          this.Reads(test, head);
          var end = this.Block(body, this.Refine(test, head, true));
          var passed = this.Join([end, .. frame.Continues]);
          next = step is null || passed is null ? passed : this.Block(step, passed);
          exit = this.Join([this.Refine(test, head, false), .. frame.Breaks]);
        } else {
          var end = this.Join([this.Block(body, head), .. frame.Continues]);
          if (end is not null) {
            this.Record(this._conditions, loop, end);
            this.Reads(testAfter!, end);
          }

          next = end is null ? null : this.Refine(testAfter!, end, true);
          exit = this.Join([end is null ? null : this.Refine(testAfter!, end, false), .. frame.Breaks]);
        }

        this._frames.Pop();
        var grown = next is null ? head : head.Join(next, this._domain, widen: true);
        if (counted is not null && next is not null && round < this._program.Options.MostRounds)
          grown = this.Bounded(counted, entry, head, grown);
        if (grown.SameAs(head)) {
          this.Record(this._heads, loop, head);
          return exit;
        }
        if (round >= this._program.Options.MostRounds) {
          // Out of passes: what the loop changes may hold anything; one more pass records it.
          var dynamic = head.Places.Where(place => grown[place] != head[place]).Aggregate(grown, (known, place) => known.With(place, this._domain.Unknown));
          foreach (var place in head.Places.Where(place => grown[place] != head[place]))
            this.Reach(place, this._domain.Unknown, null);
          if (dynamic.SameAs(head)) {
            this.Record(this._heads, loop, head);
            return exit;
          }
          head = dynamic;
          continue;
        }

        head = grown;
      }
    }

    private DynamicState<IrLocal>? Switch(IrSwitch choice, DynamicState<IrLocal> state) {
      this.Reads(choice.Value, state);
      var tested = TagTested(choice.Value);
      var frame = new Frame(false);
      this._frames.Push(frame);
      var ends = new List<DynamicState<IrLocal>?>();
      var labels = choice.Sections.SelectMany(section => section.Labels).ToList();
      foreach (var section in choice.Sections) {
        var entry = tested is null ? state : this.Join([.. section.Labels.Select(label => this.Narrow(state, tested, label)),
          section.IsDefault ? this.Without(state, tested, labels) : null]);
        ends.Add(entry is null ? null : this.Block(section.Body, entry));
      }

      this._frames.Pop();
      var unmatched = choice.Sections.Any(section => section.IsDefault) ? null : tested is null ? state : this.Without(state, tested, labels);
      return this.Join([.. ends, .. frame.Breaks, unmatched]);
    }

    /// <summary>A try: every catch starts from what holds anywhere in the body; a finally block from what holds where the body or a catch ends or leaves.</summary>
    private DynamicState<IrLocal>? Try(IrTry attempt, DynamicState<IrLocal> state) {
      var inside = new List<DynamicState<IrLocal>> { state };
      this._tries.Push(inside);
      var end = this.Block(attempt.Body, state);
      this._tries.Pop();
      var handler = this.Join(inside)!;
      if (this._tries.TryPeek(out var outer))
        outer.AddRange(inside);
      var ends = new List<DynamicState<IrLocal>?> { end };
      foreach (var clause in attempt.Catches) {
        if (clause.Filter is { } filter)
          this.Reads(filter, handler);
        ends.Add(this.Block(clause.Body, handler));
      }

      var after = this.Join(ends);
      if (attempt.Finally is not { } final)
        return after;
      // The finally block also runs where an exception leaves the try.
      var finished = this.Block(final, this.Join([after, handler])!);
      return after is null ? null : finished;
    }

    /// <summary>A statement the walk does not model: every tracked local it writes may hold anything and is left as it is.</summary>
    private DynamicState<IrLocal> Opaque(IrStmt statement, DynamicState<IrLocal> state) {
      var written = Written(statement).Where(this._tracked.Contains).ToList();
      this._escaping.UnionWith(written);
      // A global it assigns, there or in a lambda it makes, holds what the walk cannot know (#1977).
      this._program.EscapingGlobals.UnionWith(Statements(statement).Concat(IrTree.Nodes(statement).OfType<IrLambda>().SelectMany(lambda => Statements(lambda.Body)))
        .OfType<IrGlobalAssign>().Select(assign => assign.Global.Name));
      var havoc = written.Aggregate(state, (known, local) => known.With(local, this._domain.Unknown));
      foreach (var local in written)
        this.Reach(local, this._domain.Unknown, null);
      foreach (var node in IrTree.Nodes(statement).OfType<IrLocalRef>().Where(reference => this._tracked.Contains(reference.Local)))
        this.Reach(node.Local, havoc[node.Local], null);
      var inner = Statements(statement).ToList();
      if (inner.OfType<IrReturn>().Any(result => result.Value is not null))
        this.Returned = this._domain.Join(this.Returned, this._domain.Unknown);
      if (inner.Any(inside => inside is IrBreak or IrContinue))
        foreach (var frame in this._frames) {
          frame.Breaks.Add(havoc);
          frame.Continues.Add(havoc);
        }

      return havoc;
    }

    #endregion

    #region Refinement

    /// <summary>The local a tag test is of, and the tag: <c>IrVariantTagOf(x) == k</c>, in either order and through conversions.</summary>
    private (IrLocal Local, IrVariantTag Tag)? TagTest(IrExpr left, IrExpr right) {
      var (a, b) = (Bare(left), Bare(right));
      if (a is IrConst && b is IrVariantTagOf)
        (a, b) = (b, a);
      return a is IrVariantTagOf { Value: IrLocalRef reference } && this._tracked.Contains(reference.Local) && b is IrConst constant && Enum.IsDefined((IrVariantTag)constant.Value)
        ? (reference.Local, (IrVariantTag)constant.Value)
        : null;
    }

    /// <summary>The local whose tag a switch selects on, or <see langword="null"/>.</summary>
    private IrLocal? TagTested(IrExpr value) => Bare(value) is IrVariantTagOf { Value: IrLocalRef reference } && this._tracked.Contains(reference.Local) ? reference.Local : null;

    private static IrExpr Bare(IrExpr expression) => expression is IrConvert conversion ? Bare(conversion.Operand) : expression;

    /// <summary>The state where a condition has a truth value: narrowed by the tag tests it makes; <see langword="null"/> where it cannot have it.</summary>
    private DynamicState<IrLocal>? Refine(IrExpr condition, DynamicState<IrLocal>? state, bool truth) {
      if (state is null)
        return null;
      switch (condition) {
        case IrUnary { Op: IrUnaryOp.LogicalNot } negation:
          return this.Refine(negation.Operand, state, !truth);
        case IrBinary { Op: IrBinaryOp.LogicalAnd } both:
          return truth ? this.Refine(both.Right, this.Refine(both.Left, state, true), true)
            : this.Join([this.Refine(both.Left, state, false), this.Refine(both.Right, this.Refine(both.Left, state, true), false)]);
        case IrBinary { Op: IrBinaryOp.LogicalOr } either:
          return truth ? this.Join([this.Refine(either.Left, state, true), this.Refine(either.Right, this.Refine(either.Left, state, false), true)])
            : this.Refine(either.Right, this.Refine(either.Left, state, false), false);
        case IrBinary { Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual } test when this.TagTest(test.Left, test.Right) is var (local, tag):
          return (test.Op == IrBinaryOp.Equal) == truth ? this.Narrow(state, local, (long)tag) : this.Without(state, local, [(long)tag]);
        case IrCall when truth && this._table.Classify(condition) is { Operation: DynamicOperation.LoopTest, Left: IrLocalRef { Local: var counter }, Right: { } limit, Step: { } step } && this._tracked.Contains(counter) && !this._closureWritten.Contains(counter):
          return this.Bounded(state, counter, this.Eval(limit, state).Type, this.Eval(step, state).Type);
        default:
          return state;
      }
    }

    /// <summary>
    /// The state where the test of a counted loop holds: an integer counter has not passed the limit,
    /// so its range ends at the limit's - above for a step proven not negative, below for one proven
    /// negative; a step of unknown sign, or a limit that is no integer of a range, narrows nothing.
    /// </summary>
    private DynamicState<IrLocal> Bounded(DynamicState<IrLocal> state, IrLocal counter, DynamicType limit, DynamicType step) {
      static ValueRange? Bounds(DynamicType type) => type is DynamicExact { Type.IsInteger: true } exact ? exact.Range ?? ValueRange.Of(exact.Type) : null;
      if (Bounds(limit) is not { } end || Bounds(step) is not { } by || (by.Min < 0 && by.Max >= 0))
        return state;
      var bound = by.Min >= 0 ? new ValueRange(Int128.MinValue, end.Max) : new ValueRange(end.Min, Int128.MaxValue);
      DynamicType Narrowed(DynamicType member) => member is DynamicExact { Type.IsInteger: true } exact && Bounds(exact) is { } own
        ? DynamicType.Exact(exact.Type, exact.Tag, new ValueRange(Int128.Max(own.Min, bound.Min), Int128.Min(own.Max, bound.Max)))
        : member;
      var fact = state[counter];
      var narrowed = fact.Type switch {
        DynamicExact => Narrowed(fact.Type),
        DynamicUnion union => DynamicType.Union(this._domain.Policy, [.. union.Members.Select(Narrowed)]),
        _ => fact.Type
      };
      return state.With(counter, fact with { Type = narrowed });
    }

    private DynamicState<IrLocal>? Narrow(DynamicState<IrLocal> state, IrLocal local, long tag) {
      if (!Enum.IsDefined((IrVariantTag)tag) || IrVariants.PayloadType((IrVariantTag)tag) is null && !IrVariants.IsMissing((IrVariantTag)tag))
        return state;
      var narrowed = DynamicType.Meet(state[local].Type, DynamicType.OfTag((IrVariantTag)tag), this._domain.Policy);
      // A closure may change a local it writes between the test and a read: the test proves no more than that the branch is reached.
      return narrowed is DynamicNothing ? null : this._closureWritten.Contains(local) ? state : state.With(local, state[local] with { Type = narrowed, Certainty = Certainty.Proven });
    }

    private DynamicState<IrLocal>? Without(DynamicState<IrLocal> state, IrLocal local, IEnumerable<long> tags) {
      var rest = tags.Where(tag => Enum.IsDefined((IrVariantTag)tag)).Aggregate(state[local].Type, (type, tag) => Remove(type, (IrVariantTag)tag));
      return rest is DynamicNothing ? null : this._closureWritten.Contains(local) ? state : state.With(local, state[local] with { Type = rest });
    }

    /// <summary>An element without the values of one tag.</summary>
    private DynamicType Remove(DynamicType type, IrVariantTag tag) => type switch {
      DynamicOptional optional when tag is IrVariantTag.Empty or IrVariantTag.Null
        => DynamicType.Optional(optional.Value, optional.Missing & ~(tag == IrVariantTag.Empty ? DynamicMissing.Empty : DynamicMissing.Null)),
      DynamicOptional optional => DynamicType.Optional(this.Remove(optional.Value, tag), optional.Missing),
      DynamicUnion union => DynamicType.Union(this._domain.Policy, [.. union.Members.Select(member => this.Remove(member, tag))]),
      DynamicExact exact when exact.BoxTag == tag => DynamicType.Nothing,
      _ => type
    };

    #endregion

  }

}
