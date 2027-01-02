using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

internal sealed partial class TypeInference {

  /// <summary>Where the elements an array expression reads live, as far as the text of the file says (#2675).</summary>
  private enum SourceKind {

    /// <summary>Anywhere: what a function from outside the file writes or gives.</summary>
    Unknown,

    /// <summary>The array an expression makes: a <c>new</c>, a literal, a copy, or a call that returns one it made.</summary>
    Made,

    /// <summary>The array a caller passes for a parameter.</summary>
    Passed,

    /// <summary>The array a variable of the module or a static field holds.</summary>
    Global,

    /// <summary>The array a field of a key holds, of whatever object.</summary>
    Field,

    /// <summary>An array another array or a collection holds.</summary>
    Row

  }

  /// <summary>One array an expression may be, or be a view of.</summary>
  /// <param name="Kind">What says which array it is.</param>
  /// <param name="Of">The expression that makes it, the variable or the key.</param>
  private readonly record struct ArrayOrigin(SourceKind Kind, object? Of = null);

  /// <summary>A write of elements: the array written, and the type of its elements, <see langword="null"/> where any may be written.</summary>
  private readonly record struct ArrayWrite(ArrayOrigin Source, IrType? Element);

  /// <summary>What the calls of a function do to the arrays it can reach.</summary>
  private sealed class Effects {

    /// <summary>The arrays the function writes, those of the functions it calls among them; a <see cref="SourceKind.Passed"/> of its own is what the call passes.</summary>
    public HashSet<ArrayWrite> Writes { get; } = [];

    /// <summary>The arrays the function returns or gives a view of.</summary>
    public HashSet<ArrayOrigin> Returns { get; } = [];

  }

  /// <summary>A call as the analysis follows it: the function that makes it, the call, and the functions of the file it may reach.</summary>
  private sealed record Reaching(FunctionModel Caller, Node Call, IReadOnlyList<Node> Arguments, IReadOnlyList<FunctionModel> Callees);

  private static readonly HashSet<string> SameArrayMethods = ["subarray", "fill", "sort", "reverse", "set", "copyWithin"];
  private static readonly HashSet<string> NewArrayMethods = ["slice", "map", "filter", "concat", "from", "of", "split", "toReversed", "toSorted", "with", "encode", "keys", "values", "entries", "flat", "flatMap", "splice"];
  private static readonly HashSet<string> HeldArrayMethods = ["at", "pop", "shift", "find", "get", "reduce"];
  private static readonly HashSet<string> WritingMethods = ["fill", "sort", "reverse", "set", "copyWithin"];
  private static readonly HashSet<string> KeepingMethods = ["push", "unshift", "splice", "fill", "set", "add", "concat"];
  private static readonly HashSet<string> CallingMethods = ["forEach", "map", "filter", "reduce", "reduceRight", "some", "every", "find", "findIndex", "from", "sort"];

  private Dictionary<FunctionModel, Effects>? _effects;
  private readonly Dictionary<ArrayOrigin, HashSet<ArrayOrigin>> _holding = [];
  private readonly Dictionary<Variable, List<(FunctionModel Model, Node Value)>> _assigned = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<FunctionModel, List<Reaching>> _callers = [];
  private readonly Dictionary<(FunctionModel, Node), Reaching?> _reaching = [];
  private readonly Dictionary<FunctionModel, List<Node>> _own = [];
  private readonly Dictionary<FunctionModel, HashSet<Node>> _within = [];
  private HashSet<ArrayOrigin> _kept = [];
  private bool _grown;

  /// <summary>
  /// Whether a copy of a view passed to a function that only reads the parameter could be told from the view (#2675): the function
  /// keeps the parameter past the call, or something the call runs - the function, what it calls, an argument evaluated after the
  /// view - may write an element of the array the view is of. Two arrays a caller from outside passes, or stores into two fields,
  /// are taken as two, as for an Array copied at the boundary (#2431).
  /// </summary>
  /// <param name="caller">The function that makes the call.</param>
  /// <param name="call">The call, a <c>new</c> or a <c>super(…)</c>.</param>
  /// <param name="argument">The argument, or the element of an array literal that is the argument.</param>
  /// <param name="parameter">The parameter it reaches.</param>
  public bool TellsCopy(FunctionModel caller, Node call, Node argument, Variable parameter) {
    if (!this.KeepsNoReference(parameter))
      return true;

    this.Analyse();
    var asking = this._scope;
    this.Enter(caller);
    try {
      var element = this.Of(argument).Element?.Ir;
      var viewed = this.Sources(caller, argument);
      var written = new HashSet<ArrayWrite>();
      // The overload by the class of the receiver is the one the inference takes; one it cannot name may be anything.
      if (this.ReachingOf(caller, call) is { Callees.Count: > 0 } reaching)
        this.Passing(reaching, written);
      else
        written.Add(new(new(SourceKind.Unknown), null));
      foreach (var later in Inside(call).Where(later => later.Start >= argument.End))
        this.Write(caller, later, written);
      return this.Meets(caller, viewed, [.. written.Where(write => write.Element is null || element is null || write.Element == element || IsBuffer(write.Source)).Select(write => write.Source)], []);
    } finally {
      this._scope = asking;
    }
  }

  private static IReadOnlyList<Node> Arguments(Node call) => call switch {
    CallExpression invoked => [.. invoked.Arguments],
    NewExpression created => [.. created.Arguments],
    _ => []
  };

  /// <summary>
  /// Whether two sets of arrays of a function may share one: directly, through what a field, a variable of the module or a row holds,
  /// or because one call of the function passes the same array for both.
  /// </summary>
  private bool Meets(FunctionModel model, HashSet<ArrayOrigin> first, HashSet<ArrayOrigin> second, List<(FunctionModel, HashSet<ArrayOrigin>, HashSet<ArrayOrigin>)> seen) {
    if (first.Count == 0 || second.Count == 0)
      return false;

    var (one, other) = (this.Holding(first, model), this.Holding(second, model));
    if (one.Overlaps(other) || one.Concat(other).Any(origin => origin.Kind == SourceKind.Unknown))
      return true;
    if (seen.Exists(entry => entry.Item1 == model && entry.Item2.SetEquals(first) && entry.Item3.SetEquals(second)))
      return false;
    // A chain of callers this long is not followed: what they pass may be one array.
    if (seen.Count == 512)
      return true;

    seen.Add((model, first, second));
    bool Passed(ArrayOrigin origin) => origin is { Kind: SourceKind.Passed, Of: Variable parameter } && model.Parameters.Contains(parameter);
    return (first.Any(Passed) || second.Any(Passed)) && this._callers.GetValueOrDefault(model, []).Exists(reaching
      => this.Meets(reaching.Caller, this.Through(reaching, model, first), this.Through(reaching, model, second), seen));
  }

  /// <summary>
  /// The arrays of a function as its caller names them: what the call passes for each parameter. A variable of
  /// <paramref name="seen"/> is being followed already, as <c>x</c> is in <c>x = f(x)</c>, and adds nothing.
  /// </summary>
  private HashSet<ArrayOrigin> Through(Reaching reaching, FunctionModel callee, IEnumerable<ArrayOrigin> origins, HashSet<Variable>? seen = null) {
    var result = new HashSet<ArrayOrigin>();
    foreach (var origin in origins)
      if (origin is { Kind: SourceKind.Passed, Of: Variable parameter } && callee.Parameters.IndexOf(parameter) is var index and >= 0) {
        if (reaching.Arguments.Take(index + 1).Any(argument => argument is SpreadElement))
          result.Add(new(SourceKind.Row));
        else if (reaching.Arguments.ElementAtOrDefault(index) is { } argument)
          this.TraceIn(reaching.Caller, argument, result, seen ?? []);
      } else
        result.Add(origin);

    return result;
  }

  /// <summary>
  /// A set of arrays with every array the fields, the variables of the module and the rows in it may hold. The parameters of the
  /// function asked about stay what one call passes; those of other functions are what any call passes them.
  /// </summary>
  private HashSet<ArrayOrigin> Holding(IEnumerable<ArrayOrigin> origins, FunctionModel? asked = null) {
    var result = new HashSet<ArrayOrigin>();
    var pending = new Stack<ArrayOrigin>(origins);
    while (pending.Count > 0) {
      var origin = pending.Pop();
      if (result.Add(origin) && !(origin is { Kind: SourceKind.Passed, Of: Variable parameter } && asked?.Parameters.Contains(parameter) == true))
        foreach (var held in this._holding.GetValueOrDefault(origin, []))
          pending.Push(held);
    }

    return result;
  }

  /// <summary>The least fixed point of what the functions of the file write, return and store, over the calls between them.</summary>
  private void Analyse() {
    if (this._effects is not null)
      return;

    var asking = this._scope;
    var models = this._binders.Keys.ToList();
    this._effects = models.ToDictionary(model => model, _ => new Effects());
    foreach (var model in models) {
      foreach (var flow in model.Flows.Where(flow => flow is { Kind: FlowKind.Assign or FlowKind.Field or FlowKind.Entry, Target: not null })) {
        if (!this._assigned.TryGetValue(flow.Target!, out var values))
          this._assigned[flow.Target!] = values = [];
        values.Add((model, flow.Node));
      }
    }

    foreach (var model in models)
      foreach (var call in Own(model))
        if (this.ReachingOf(model, call) is { } reaching)
          foreach (var callee in reaching.Callees)
            if (this._callers.TryGetValue(callee, out var callers))
              callers.Add(reaching);
            else
              this._callers[callee] = [reaching];

    do {
      this._grown = false;
      foreach (var model in models)
        this.Follow(model);
      this._kept = this.Holding(this._holding.Where(pair => pair.Key.Kind != SourceKind.Passed).SelectMany(pair => pair.Value)
        .Concat(this._effects.Values.SelectMany(effects => effects.Writes).Select(write => write.Source)));
    } while (this._grown);

    this._scope = asking;
  }

  /// <summary>The nodes of a function that run when it does: its parameters and its body, without the bodies of the functions inside it.</summary>
  private List<Node> Own(FunctionModel model) {
    if (this._own.TryGetValue(model, out var known))
      return known;

    // The initializers of the module run in no function of the file; their values are the flows of their model.
    var roots = model.Candidate.Function is Node function ? [.. function is IFunction { Params: var parameters } ? parameters : [], model.Candidate.Function.Body] : new List<Node>();
    return this._own[model] = [.. roots.Concat(model.Flows.Where(flow => flow is { Kind: FlowKind.Assign, Target: not null } && !roots.Exists(root => root.Start <= flow.Node.Start && flow.Node.End <= root.End)).Select(flow => flow.Node))
      .SelectMany(Inside)];
  }

  /// <summary>Every node of a function, those of the functions inside it among them.</summary>
  private HashSet<Node> Within(FunctionModel model) {
    if (!this._within.TryGetValue(model, out var nodes))
      this._within[model] = nodes = model.Candidate.Function is Node function ? new(function.DescendantNodes(), ReferenceEqualityComparer.Instance) : [];

    return nodes;
  }

  private static IEnumerable<Node> Inside(Node root) {
    var pending = new Stack<Node>([root]);
    while (pending.Count > 0) {
      var node = pending.Pop();
      yield return node;
      if (node is not IFunction)
        foreach (var child in node.ChildNodes)
          pending.Push(child);
    }
  }

  /// <summary>Adds what one function writes, returns and stores to what is known, and notes whether that is more than before.</summary>
  private void Follow(FunctionModel model) {
    this.Enter(model);
    var effects = this._effects![model];
    var writes = new HashSet<ArrayWrite>();
    foreach (var root in Own(model)) {
      this.Write(model, root, writes);
      this.Store(model, root);
    }

    // A function inside that the function hands out as a value may run whenever the function does.
    foreach (var (node, nested) in model.Nested)
      if (node is not FunctionDeclaration && this._effects.TryGetValue(this.ModelOf(nested), out var inner)) {
        writes.UnionWith(inner.Writes);
        this.Hold(new(SourceKind.Row), inner.Returns);
        // What calls it from the library gives it the elements of an array.
        foreach (var parameter in this.ModelOf(nested).Parameters)
          this.Hold(new(SourceKind.Passed, parameter), [new(SourceKind.Row)]);
      }

    foreach (var value in model.FunctionValues.Values)
      foreach (var parameter in this.ModelOf(value).Parameters)
        this.Hold(new(SourceKind.Passed, parameter), [new(SourceKind.Row)]);

    foreach (var (target, value) in model.Flows.Where(flow => flow is { Kind: FlowKind.Assign, Target.IsGlobal: true }).Select(flow => (flow.Target!, flow.Node)))
      this.Hold(new(SourceKind.Global, target), this.Sources(model, value));

    foreach (var returned in model.Flows.Where(flow => flow.Kind is FlowKind.Return or FlowKind.Yield)) {
      var value = returned.Node is ReturnStatement { Argument: var given } ? given : returned.Node;
      if (value is not null)
        foreach (var origin in this.Sources(model, value))
          this._grown |= effects.Returns.Add(origin);
    }

    // An array the function makes while it runs is none its caller holds already, so writing it is nothing to the caller. One a
    // function around it made stays: a closure writes the array of the call that made the closure.
    var made = this.Within(model);
    foreach (var write in writes)
      if (write.Source is not { Kind: SourceKind.Made, Of: Node site } || !made.Contains(site))
        this._grown |= effects.Writes.Add(write);
  }

  private void Hold(ArrayOrigin place, IEnumerable<ArrayOrigin> origins) {
    if (!this._holding.TryGetValue(place, out var held))
      this._holding[place] = held = [];
    foreach (var origin in origins)
      this._grown |= held.Add(origin);
  }

  /// <summary>What a node stores where a field, a row or a parameter holds it.</summary>
  private void Store(FunctionModel model, Node node) {
    switch (node) {
      case AssignmentExpression { Left: MemberExpression target } stored when model.Bindings.GetValueOrDefault(target) is not Variable:
        if (this.KeyedNames(target) is { } named)
          foreach (var possible in named)
            this.Hold(new(SourceKind.Field, possible), this.Sources(model, stored.Right));
        else
          this.Hold(Binder.KeyOf(target) is { } key && !IsElement(target) ? new(SourceKind.Field, key) : new(SourceKind.Row), this.Sources(model, stored.Right));
        // A setter of the key is called with the value.
        if (Binder.KeyOf(target) is { } set)
          foreach (var parameter in this.Accessors(MemberKind.Setter, set).SelectMany(setter => setter.Parameters))
            this.Hold(new(SourceKind.Passed, parameter), this.Sources(model, stored.Right));
        break;
      case Property { Value: Expression value } property when property.Key is Identifier or StringLiteral:
        this.Hold(new(SourceKind.Field, property.Key is Identifier { Name: var name } ? name : ((StringLiteral)property.Key).Value), this.Sources(model, value));
        break;
      case ArrayExpression literal:
        foreach (var item in literal.Elements)
          if (item is not null and not SpreadElement)
            this.Hold(new(SourceKind.Row), this.Sources(model, item));
        break;
      case CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: var method } } } call when KeepingMethods.Contains(method) && this.ReachingOf(model, call) is null:
        foreach (var item in call.Arguments)
          if (item is not SpreadElement && this.MayHold(item))
            this.Hold(new(SourceKind.Row), this.Sources(model, item));
        break;
    }

    if (this.ReachingOf(model, node) is { } reaching)
      foreach (var callee in reaching.Callees)
        foreach (var parameter in callee.Parameters)
          this.Hold(new(SourceKind.Passed, parameter), this.Through(reaching, callee, [new(SourceKind.Passed, parameter)]));
  }

  /// <summary>
  /// The fields <c>o[key]</c> of an object of a class may be (#2955): the one a copy by key binds the key to, or any of the class;
  /// <see langword="null"/> for every other member.
  /// </summary>
  private IReadOnlyCollection<string>? KeyedNames(MemberExpression member)
    => !IsElement(member) || this.Of(member.Object).Class is not { } holder || this.Of(member.Property).Kind != JsKind.String ? null
      : this.BoundKey(member) is { } bound ? [bound] : [.. holder.Keys];

  private static bool IsElement(MemberExpression member) => member is { Computed: true, Property: not StringLiteral };

  /// <summary>The getters or the setters of a key, of any class.</summary>
  private IEnumerable<FunctionModel> Accessors(MemberKind kind, string key)
    => this.Classes.Values.Distinct().SelectMany(type => type.Members).Where(member => member.Member == kind && member.Key == key).Select(this.ModelOf);

  /// <summary>What a node itself writes, and the functions of the file it calls.</summary>
  private void Write(FunctionModel model, Node node, HashSet<ArrayWrite> writes) {
    switch (node) {
      case AssignmentExpression { Left: var left }:
        this.Elements(model, left, writes);
        break;
      case UpdateExpression { Argument: MemberExpression stepped }:
        this.Elements(model, stepped, writes);
        break;
      case ForOfStatement { Left: var each }:
        this.Elements(model, each, writes);
        break;
      case ForInStatement { Left: var key }:
        this.Elements(model, key, writes);
        break;
      case MemberExpression { Computed: false } read when Binder.KeyOf(read) is { } name:
        foreach (var getter in this.Accessors(MemberKind.Getter, name))
          writes.UnionWith(this.EffectsOf(getter).Writes);
        break;
    }

    if (this.ReachingOf(model, node) is { } reaching)
      this.Passing(reaching, writes);
    else if (node is CallExpression call)
      this.Library(model, call, writes);
  }

  /// <summary>What a function does, nothing for one the analysis has not met.</summary>
  private Effects EffectsOf(FunctionModel model) => this._effects!.GetValueOrDefault(model) ?? _none;

  private static readonly Effects _none = new();

  private void Elements(FunctionModel model, Node left, HashSet<ArrayWrite> writes) {
    foreach (var target in Targets(left))
      this.Element(model, target, writes);
  }

  private static IEnumerable<MemberExpression> Targets(Node left)
    => left is MemberExpression member ? [member] : left is ArrayPattern or ObjectPattern ? left.DescendantNodes().OfType<MemberExpression>() : [];

  private void Element(FunctionModel model, MemberExpression target, HashSet<ArrayWrite> writes) {
    if (model.Bindings.GetValueOrDefault(target) is Variable)
      return;
    if (!IsElement(target)) {
      if (Binder.KeyOf(target) is { } key)
        foreach (var setter in this.Accessors(MemberKind.Setter, key))
          writes.UnionWith(this.EffectsOf(setter).Writes);
      return;
    }

    var element = this.Of(target.Object).Element?.Ir;
    foreach (var origin in this.Sources(model, target.Object))
      writes.Add(new(origin, element));
  }

  /// <summary>What a call of the library writes: the receiver of <c>set</c> or <c>fill</c> and its like, the array a random source or an encoder fills.</summary>
  private void Library(FunctionModel model, CallExpression call, HashSet<ArrayWrite> writes) {
    if (call.Callee is not MemberExpression { Property: Identifier { Name: var method } } invoked) {
      // A function value of which the file holds no function comes from outside, which may write what it can reach.
      if (call.Callee is Identifier name && model.Bindings.GetValueOrDefault(name) is Variable)
        writes.Add(new(new(SourceKind.Unknown), null));
      return;
    }

    if (WritingMethods.Contains(method) && this.MayHold(invoked.Object))
      foreach (var origin in this.Sources(model, invoked.Object))
        writes.Add(new(origin, this.Of(invoked.Object).Element?.Ir));
    else if (method.Length > 3 && method.StartsWith("set", System.StringComparison.Ordinal) && char.IsUpper(method[3]) && this.Of(invoked.Object).Class is null)
      foreach (var origin in this.Sources(model, invoked.Object))
        writes.Add(new(origin, null));
    else if (method is "getRandomValues" or "randomFillSync" or "copy" && call.Arguments.Count > 0)
      foreach (var origin in this.Sources(model, call.Arguments[0]))
        writes.Add(new(origin, null));
    else if (method == "encodeInto" && call.Arguments.Count > 1)
      foreach (var origin in this.Sources(model, call.Arguments[1]))
        writes.Add(new(origin, null));
    else if (this.Of(invoked.Object).Class is { IsLibrary: false } owner && Binder.KeyOf(invoked) is { } key && owner.Field(key) is not null)
      writes.Add(new(new(SourceKind.Unknown), null));
  }

  /// <summary>What the functions a call reaches write, as the caller names it.</summary>
  private void Passing(Reaching reaching, HashSet<ArrayWrite> writes) {
    foreach (var callee in reaching.Callees)
      foreach (var write in this.EffectsOf(callee).Writes.ToList())
        foreach (var origin in this.Through(reaching, callee, [write.Source]))
          writes.Add(new(origin, write.Element));
  }

  /// <summary>The functions of the file a node calls, or <see langword="null"/> where it calls none: every override of a method, every function a value may be.</summary>
  private Reaching? ReachingOf(FunctionModel model, Node node) {
    if (node is not (CallExpression or NewExpression))
      return null;
    if (this._reaching.TryGetValue((model, node), out var known))
      return known;

    var asking = this._scope;
    this.Enter(model);
    IEnumerable<Candidate> callees = node switch {
      NewExpression creation => this.Names.ClassNamed(creation.Callee)?.Initial is { } initial ? [initial] : [],
      CallExpression { Callee: Super } => model.Candidate.Class?.Base?.Initial is { } initial ? [initial] : [],
      CallExpression { Callee: FunctionExpression or ArrowFunctionExpression } direct when model.Nested.TryGetValue(direct.Callee, out var nested) => [nested],
      CallExpression { Callee: MemberExpression { Object: Super } above } => Binder.KeyOf(above) is { } key && model.Candidate.Class?.Base?.Member(MemberKind.Method, key) is { } method ? [method] : [],
      CallExpression call when this.Names.Callee(call.Callee) is { } callee => [callee],
      CallExpression { Callee: MemberExpression invoked } call when Binder.KeyOf(invoked) is { } key => this.Of(invoked.Object) is var receiver && receiver.Class is { } owner
        ? this.MethodOf(owner, key) is { } method && this.Of(call.Callee).Kind != JsKind.Function ? [method] : this.Values(call.Callee)
        : receiver.Kind is JsKind.Unknown or JsKind.Conflict ? this.Classes.Values.Distinct().Select(type => type.OwnMember(MemberKind.Method, key)).OfType<Candidate>() : this.Values(call.Callee),
      CallExpression call => this.Values(call.Callee),
      _ => []
    };
    var models = callees.Select(this.ModelOf).SelectMany(callee => this.OverridesOf(callee).Prepend(callee)).Distinct().ToList();
    this._scope = asking;
    return this._reaching[(model, node)] = models.Count == 0 ? null : new(model, node, Arguments(node), models);
  }

  private IEnumerable<Candidate> Values(Node callee) => this.Of(callee) is { Kind: JsKind.Function, Callable: { } shape } ? [.. shape.Members] : [];

  /// <summary>Whether an expression may be an array or hold one: a number, a string or an object of a class is none.</summary>
  private bool MayHold(Node node) => this.Of(node).Kind is JsKind.Array or JsKind.Unknown or JsKind.Conflict or JsKind.Record or JsKind.Map or JsKind.Set or JsKind.Sequence || this.Of(node).Wrapped is not null;

  private void TraceIn(FunctionModel model, Node node, HashSet<ArrayOrigin> into, HashSet<Variable> seen) {
    var asking = this._scope;
    this.Enter(model);
    this.Trace(model, node, into, seen);
    this._scope = asking;
  }

  /// <summary>The arrays an expression of a function may be, or be a view of.</summary>
  private HashSet<ArrayOrigin> Sources(FunctionModel model, Node node) {
    var origins = new HashSet<ArrayOrigin>();
    this.Trace(model, node, origins, []);
    return origins;
  }

  private void Trace(FunctionModel model, Node node, HashSet<ArrayOrigin> into, HashSet<Variable> seen) {
    switch (node) {
      case Identifier name:
        this.Trace(model.Bindings.GetValueOrDefault(name), name, into, seen);
        break;
      case MemberExpression member when model.Bindings.GetValueOrDefault(member) is Variable field:
        this.Trace(field, member, into, seen);
        break;
      // The buffer of a view is the memory of the array the view is of.
      case MemberExpression { Computed: false, Property: Identifier { Name: "buffer" } } memory when this.Of(memory.Object).Class is null:
        this.Trace(model, memory.Object, into, seen);
        break;
      case MemberExpression member when !IsElement(member) && Binder.KeyOf(member) is { } key:
        if (key == "length")
          break;
        into.Add(new(SourceKind.Field, key));
        foreach (var getter in this.Accessors(MemberKind.Getter, key))
          into.UnionWith(this.EffectsOf(getter).Returns);
        break;
      case MemberExpression keyed when this.KeyedNames(keyed) is { } named:
        into.UnionWith(named.Select(name => new ArrayOrigin(SourceKind.Field, name)));
        break;
      case MemberExpression:
        if (this.MayHold(node))
          into.Add(new(SourceKind.Row));
        break;
      case ConditionalExpression choice:
        this.Trace(model, choice.Consequent, into, seen);
        this.Trace(model, choice.Alternate, into, seen);
        break;
      case LogicalExpression either:
        this.Trace(model, either.Left, into, seen);
        this.Trace(model, either.Right, into, seen);
        break;
      case SequenceExpression sequence:
        this.Trace(model, sequence.Expressions[^1], into, seen);
        break;
      case AssignmentExpression assignment:
        this.Trace(model, assignment.Right, into, seen);
        break;
      case ForOfStatement:
        into.Add(new(SourceKind.Row));
        break;
      case Property { Computed: false, Key: Identifier { Name: var taken } }:
        into.Add(new(SourceKind.Field, taken));
        break;
      case AwaitExpression awaited:
        this.Trace(model, awaited.Argument, into, seen);
        break;
      case ArrayExpression:
        into.Add(new(SourceKind.Made, node));
        break;
      case CallExpression when this.ReachingOf(model, node) is { } reaching:
        foreach (var callee in reaching.Callees)
          foreach (var returned in this.EffectsOf(callee).Returns.ToList())
            // An array the function made and kept nowhere is a new one for each call.
            foreach (var origin in returned.Kind == SourceKind.Made && !this._kept.Contains(returned) ? [new(SourceKind.Made, node)] : this.Through(reaching, callee, [returned], seen))
              into.Add(origin);
        break;
      case NewExpression creation:
        into.Add(new(SourceKind.Made, node));
        // A typed array or a DataView of a buffer is a view of it.
        if (creation.Arguments.Count > 0 && creation.Callee is Identifier { Name: var made } && (TypedArrays.ContainsKey(made) || made == "DataView")
            && (this.Of(creation.Arguments[0]).Kind is not (JsKind.Number or JsKind.Array) || this.IsBuffer(model, creation.Arguments[0], [])))
          this.Trace(model, creation.Arguments[0], into, seen);
        break;
      case CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: var method } } invoked }:
        if (SameArrayMethods.Contains(method))
          this.Trace(model, invoked.Object, into, seen);
        else if (HeldArrayMethods.Contains(method))
          into.Add(new(SourceKind.Row));
        else if (NewArrayMethods.Contains(method) || !this.MayHold(node))
          into.Add(new(SourceKind.Made, node));
        else
          into.Add(new(SourceKind.Unknown));
        break;
      case CallExpression when this.MayHold(node):
        into.Add(new(SourceKind.Unknown));
        break;
    }
  }

  /// <summary>
  /// Whether an expression is a buffer, whose bytes a typed array made of it shares (#2926): the type of a made <c>ArrayBuffer</c>
  /// is that of an array of bytes, of which a typed array takes a copy.
  /// </summary>
  private bool IsBuffer(FunctionModel model, Node node, HashSet<Variable> seen) => node switch {
    NewExpression => IsBuffer(new ArrayOrigin(SourceKind.Made, node)),
    MemberExpression { Computed: false, Property: Identifier { Name: "buffer" } } memory => this.Of(memory.Object).Class is null,
    Identifier name => model.Bindings.GetValueOrDefault(name) is Variable variable && seen.Add(variable)
      && this._assigned.GetValueOrDefault(variable, []).Exists(assigned => this.IsBuffer(assigned.Model, assigned.Value, seen)),
    _ => false
  };

  /// <summary>Whether an array is the memory of a made <c>ArrayBuffer</c>, which typed arrays of any element write.</summary>
  private static bool IsBuffer(ArrayOrigin source) => source is { Kind: SourceKind.Made, Of: NewExpression { Callee: Identifier { Name: "ArrayBuffer" } } };

  private void Trace(object? bound, Node use, HashSet<ArrayOrigin> into, HashSet<Variable> seen) {
    switch (bound) {
      case ModuleConstant constant:
        into.Add(new(SourceKind.Made, constant));
        break;
      case Variable variable when seen.Add(variable):
        if (variable.IsGlobal) {
          into.Add(new(SourceKind.Global, variable));
          break;
        }

        if (variable.IsParameter)
          into.Add(new(SourceKind.Passed, variable));
        if (this._assigned.TryGetValue(variable, out var values))
          foreach (var (model, value) in values)
            this.TraceIn(model, value, into, seen);
        else if (variable is { IsParameter: false, IsUninitialized: false } && variable.Type.Kind is JsKind.Array or JsKind.Unknown or JsKind.Conflict)
          into.Add(new(SourceKind.Unknown));
        break;
      case null when this.MayHold(use):
        into.Add(new(SourceKind.Unknown));
        break;
    }
  }

}
