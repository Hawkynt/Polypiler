using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>What a write to an Array may meet of <c>Object.freeze</c> (#3477).</summary>
internal enum Freezing {

  /// <summary>No Array the write may reach is ever frozen, or the write comes before the only freeze of its Array.</summary>
  Never,

  /// <summary>The Array the write reaches is frozen there, whatever path led to it.</summary>
  Known,

  /// <summary>The Array the write reaches may or may not be frozen there.</summary>
  Possible,

  /// <summary>
  /// The write may meet a frozen Array only one outside code passed back, having got it from the module (#3753): made as written where
  /// the target gives what the module lets out a read-only type, refused where it does not.
  /// </summary>
  Boundary

}

/// <summary>
/// The Arrays <c>Object.freeze</c> may freeze (#3477). A frozen Array keeps its elements and its length: every store of an element or of
/// <c>length</c> throws a <c>TypeError</c> in strict code (ECMA-262 §10.1.9.2 OrdinarySet, §7.3.4 Set), and so does every method that
/// writes through <c>Set</c> or <c>DeletePropertyOrThrow</c> with <c>throw</c> true (§23.1.3). The places of the file - variables, fields,
/// results, the elements of an array - are joined where one value reaches another, in both directions and with the elements of joined
/// places joined as well: the unification of Steensgaard's points-to analysis ("Points-to analysis in almost linear time", POPL 1996).
/// A value that goes where the file does not follow - an argument of a function it does not know, a function value, a thrown value - joins
/// one place of every such value, which every value that comes from where the file does not follow joins as well. A caller from outside
/// the file may pass an Array the file has frozen only where one may leave the file (<see cref="Exposed"/>).
/// </summary>
internal sealed partial class TypeInference {

  /// <summary>A class of places that may hold the same Array; its root holds the freezes of the class.</summary>
  private sealed class Cell {

    public Cell? Parent;

    public Cell? Element;

    public readonly List<CallExpression> Freezes = [];

  }

  /// <summary>The places of the file and what reaches them, found once the types are.</summary>
  private sealed class FrozenPlaces {

    public readonly Cell Unknown = new();

    public readonly Dictionary<(FunctionModel, Node), Cell> Values = [];

    public readonly Dictionary<Node, Cell> ByNode = new(ReferenceEqualityComparer.Instance);

    public readonly Dictionary<object, Cell> Places = new(ReferenceEqualityComparer.Instance);

    public readonly Dictionary<Node, Node> Parents = new(ReferenceEqualityComparer.Instance);

    public readonly HashSet<Variable> Reassigned = [];

    public readonly HashSet<Candidate> Escaping = [];

    public readonly HashSet<CallExpression> Freezes = new(ReferenceEqualityComparer.Instance);

    /// <summary>The flows from a class into another, which join neither: an argument into its parameter, what outside code holds.</summary>
    public readonly List<(Cell From, Cell To)> Flows = [];

    /// <summary>Each freeze of a call, with the function it stands in and what it freezes, which <see cref="NewFreezes"/> sorts.</summary>
    public readonly List<(CallExpression Freeze, FunctionModel Model, Node Frozen)> Made = [];

    /// <summary>The freezes of an Array the file has just made - a literal, a new Array, a fresh result, a constant of one - which no argument brings.</summary>
    public readonly HashSet<CallExpression> NewFreezes = new(ReferenceEqualityComparer.Instance);

    /// <summary>The freezes that reach each class along the flows (<see cref="Propagate"/>).</summary>
    public readonly Dictionary<Cell, HashSet<CallExpression>> Reaching = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether each call of a function returns an Array of its own making, which it keeps nowhere (<see cref="ReturnsFresh"/>).</summary>
    public readonly Dictionary<FunctionModel, bool> Fresh = new(ReferenceEqualityComparer.Instance);

    /// <summary>The indexes of the flows into the outside from a place the target may type read-only at the boundary (#3753).</summary>
    public readonly HashSet<int> Boundary = [];

    /// <summary>Those places - a function's result, a variable, a field's variable, a constant - with the class each lets out.</summary>
    public readonly List<(object Place, Cell Held)> Leaving = [];

    /// <summary>The freezes that reach each class without the flows of <see cref="Boundary"/>: where outside code writes back nothing it got.</summary>
    public readonly Dictionary<Cell, HashSet<CallExpression>> Inner = new(ReferenceEqualityComparer.Instance);

    /// <summary>The places of <see cref="Leaving"/> a freeze reaches at some level without those flows: the ones the boundary marks.</summary>
    public readonly HashSet<object> Marked = new(ReferenceEqualityComparer.Instance);

    /// <summary>The object each <c>new</c> of a class of the file makes, by its class.</summary>
    public readonly List<(ClassModel Type, Cell Instance)> Instances = [];

    public FrozenPlaces() => this.Unknown.Element = this.Unknown;

  }

  private FrozenPlaces? _frozenPlaces;

  private static readonly HashSet<string> _typedArrayNames = [
    "Int8Array", "Uint8Array", "Uint8ClampedArray", "Int16Array", "Uint16Array", "Int32Array", "Uint32Array", "Float32Array", "Float64Array",
    "BigInt64Array", "BigUint64Array", "ArrayBuffer", "DataView", "Error", "RangeError", "TypeError", "Date"
  ];

  /// <summary>
  /// What a write to the Array <paramref name="array"/> stands for, at <paramref name="write"/> of a function, may meet of a freeze:
  /// <see cref="Freezing.Known"/> where the variable it reads holds a frozen Array there on every path, <see cref="Freezing.Never"/>
  /// where no Array it may hold is frozen anywhere, or where the write comes before the only freezes of a fresh Array of its own.
  /// </summary>
  public Freezing FreezingOf(FunctionModel model, Node array, Node write) {
    // A file that never names freeze freezes nothing, and its places need not be found.
    if (!source.Contains("freeze", System.StringComparison.Ordinal))
      return Freezing.Never;

    var places = this.FrozenPlacesOf();
    if (places.Freezes.Count == 0)
      return Freezing.Never;

    // Copies of one function share its nodes: the place is the one of the copy the write stands in, where it has one.
    if (!places.Values.TryGetValue((model, array), out var cell) && !places.ByNode.TryGetValue(array, out cell))
      return Freezing.Possible;

    var root = Find(cell);
    var freezing = this.FreezingIn(places, places.Reaching, model, array, write, root);
    return freezing == Freezing.Possible && places.Boundary.Count > 0 && this.FreezingIn(places, places.Inner, model, array, write, root) == Freezing.Never
      ? Freezing.Boundary : freezing;
  }

  private Freezing FreezingIn(FrozenPlaces places, Dictionary<Cell, HashSet<CallExpression>> reaching, FunctionModel model, Node array, Node write, Cell root) {
    if (Reach(reaching, root).Count == 0)
      return Freezing.Never;

    if (this.KnownFrozen(places, model, array, write))
      return Freezing.Known;

    return this.MadeHere(places, array) || this.KnownUnfrozen(places, reaching, model, array, write, root) || JustMade(places, model, array, write) ? Freezing.Never : Freezing.Possible;
  }

  /// <summary>
  /// The places the module lets a frozen Array out of, which a target is to type read-only at the boundary (#3753): functions whose
  /// result, variables and fields whose value, constants - at some level of their elements.
  /// </summary>
  public IReadOnlySet<object> FrozenAtBoundary
    => source.Contains("freeze", System.StringComparison.Ordinal) ? this.FrozenPlacesOf().Marked : new HashSet<object>();

  /// <summary>Whether a node stands in strict code: a module, a class, or below a <c>"use strict"</c> directive (ECMA-262 §11.2.2).</summary>
  public bool IsStrict(Node node) {
    var places = this.FrozenPlacesOf();
    for (Node? at = node; at is not null; at = places.Parents.GetValueOrDefault(at))
      if (at is FunctionBody or Program && at is IHoistingScope scope)
        return scope.Strict || at is Module;

    return false;
  }

  private FrozenPlaces FrozenPlacesOf() {
    if (this._frozenPlaces is { } known)
      return known;

    var places = this._frozenPlaces = new FrozenPlaces();
    var root = this.Initializers.Candidate.Anchor;
    var pending = new Stack<Node>([root]);
    while (pending.Count > 0) {
      var node = pending.Pop();
      foreach (var child in node.ChildNodes) {
        places.Parents[child] = node;
        pending.Push(child);
      }
    }

    var saved = this._scope;
    try {
      foreach (var model in this._binders.Keys.ToList())
        this.FreezeWalk(places, model);

      foreach (var type in this.Classes.Values.Distinct().ToList()) {
        var constructor = type.Constructor is { } made && this._models.TryGetValue(made, out var built) ? built : this.Initializers;
        this._scope = constructor;
        foreach (var field in type.Fields.Where(field => field.Initializer is not null))
          Union(this.PlaceOf(places, field.Variable), this.FrozenValue(places, constructor, field.Initializer!));
      }

      // A table of the module the file never writes is a constant, whose declaration still freezes it where it says so.
      foreach (var declarator in places.Parents.Keys.OfType<VariableDeclarator>())
        if (declarator is { Id: Identifier { Name: var name }, Init: CallExpression { Callee: MemberExpression { Object: Identifier { Name: "Object" }, Property: Identifier { Name: "freeze" } } } freeze }
            && constants.TryGetValue(name, out var constant) && constant.Type.Kind == JsKind.Array) {
          Find(this.PlaceOf(places, constant)).Freezes.Add(freeze);
          places.Freezes.Add(freeze);
        }

      var escaped = new HashSet<Candidate>();
      while (places.Escaping.Except(escaped).FirstOrDefault() is { } escaping) {
        escaped.Add(escaping);
        var model = this.ModelOf(escaping);
        foreach (var parameter in model.Parameters)
          places.Flows.Add((places.Unknown, this.PlaceOf(places, parameter)));

        Escape(places, this.PlaceOf(places, model));
      }

      this.Exposed(places);
      foreach (var (freeze, model, frozen) in places.Made)
        if (this.IsNew(places, model, frozen, 0))
          places.NewFreezes.Add(freeze);

      Propagate(places, places.Flows, places.Reaching);
      if (places.Boundary.Count > 0) {
        Propagate(places, places.Flows.Where((_, index) => !places.Boundary.Contains(index)).ToList(), places.Inner);
        foreach (var (place, held) in places.Leaving) {
          var level = Find(held);
          for (var depth = 0; depth < 8 && level is not null; ++depth, level = level.Element is { } element ? Find(element) : null)
            if (Reach(places.Inner, level).Count > 0) {
              places.Marked.Add(place);
              break;
            }
        }
      }
    } finally {
      this._scope = saved;
    }

    return places;
  }

  /// <summary>
  /// What code outside the file may hold: the results of the functions and members it may call, the fields of the classes whose objects
  /// it may hold, the variables the file exports. Where a frozen Array may be among them, outside code may pass it back to any of those
  /// functions, whose parameters then may hold it; where none may, a caller from outside passes none of the file's frozen Arrays.
  /// </summary>
  private void Exposed(FrozenPlaces places) {
    var outside = new Cell();
    var exposed = this._binders.Keys.Where(model => model != this.Initializers && model.Candidate.Class is null && (model.IsPublic || model.Candidate.IsPublic)).ToList();
    // What outside code may hold flows into the outside, which flows into what it may call: an inclusion, which joins none of the
    // places it gathers, so that an Array of the file that outside code never sees keeps its own class (#3477).
    void Leaves(Cell held, object? place = null) {
      if (place is not null && HoldsArray(place)) {
        places.Boundary.Add(places.Flows.Count);
        places.Leaving.Add((place, held));
      }

      places.Flows.Add((held, outside));
    }

    foreach (var model in exposed)
      Leaves(this.PlaceOf(places, model), model);

    // What reaches a place the file does not follow - a callee it does not know, a function value, a thrown value - outside code may hold.
    Leaves(places.Unknown);

    var program = this.Initializers.Candidate.Anchor as Program;
    var named = program?.Body.OfType<ExportNamedDeclaration>().SelectMany(export => export.Specifiers).Select(specifier => specifier.Local).OfType<Identifier>()
      .Select(local => local.Name).Concat(program.Body.OfType<ExportDefaultDeclaration>().Select(export => export.Declaration).OfType<Identifier>().Select(local => local.Name))
      .ToHashSet() ?? [];
    named.UnionWith(this.Exported);

    // The top levels of the file: the program, and the bodies of a wrapper it runs on the spot and of the UMD factory the wrapper is given.
    var tops = new HashSet<Node>();
    var roots = new HashSet<string>(["module", "exports", "globalThis", "window", "self", "global"], System.StringComparer.Ordinal);
    if (program is not null) {
      tops.Add(program);
      foreach (var statement in program.Body)
        if (statement is ExpressionStatement { Expression: CallExpression { Callee: IFunction wrapper } call }) {
          if (wrapper.Body is FunctionBody body)
            tops.Add(body);

          roots.UnionWith(wrapper.Params.OfType<Identifier>().Select(parameter => parameter.Name));
          foreach (var factory in call.Arguments.OfType<IFunction>())
            if (factory.Body is FunctionBody inner)
              tops.Add(inner);
        }
    }

    // What the file exports to CommonJS, to the global object or as the result of its factory: module.exports, module.exports.X,
    // exports.X, root.X and globalThis.X, and what a top level returns.
    void Expose(Node? value) {
      switch (value) {
        case null:
          return;
        case Identifier { Name: var name } id:
          named.Add(name);
          // A variable or a constant of a top level leaves as itself, below; what else a name holds leaves from here.
          if (places.ByNode.TryGetValue(id, out var cell) && !constants.ContainsKey(name) && !this._globals.Values.Any(global => global.Name == name))
            Leaves(cell);

          return;
        case ObjectExpression literal:
          foreach (var member in literal.Properties)
            Expose(member is Property property ? property.Value : member is SpreadElement spread ? spread.Argument : member);

          return;
        case ArrayExpression list:
          foreach (var element in list.Elements)
            Expose(element is SpreadElement spread ? spread.Argument : element);

          return;
        default:
          if (places.ByNode.TryGetValue(value, out var held))
            Leaves(held);

          if (value is CallExpression { Callee: MemberExpression { Object: Identifier { Name: "Object" }, Property: Identifier { Name: "freeze" } }, Arguments: [var frozen] } freeze) {
            if (frozen is ArrayExpression) {
              Leaves(Frozen(freeze));
              places.Freezes.Add(freeze);
            } else {
              Expose(frozen);
            }
          }

          return;
      }
    }

    static bool IsExports(MemberExpression member) => member is { Computed: false, Object: Identifier { Name: "module" }, Property: Identifier { Name: "exports" } };
    foreach (var node in places.Parents.Keys.ToList())
      if (node is AssignmentExpression { Left: MemberExpression target, Right: var assigned }
          && (IsExports(target) || target.Object is MemberExpression owner && IsExports(owner) || target.Object is Identifier { Name: var root } && roots.Contains(root)))
        Expose(assigned);
      else if (node is ReturnStatement { Argument: var returned } && places.Parents.GetValueOrDefault(node) is { } scope && tops.Contains(scope))
        Expose(returned);

    // Only a declaration of a top level is exported, by its own export or by name: what a script declares there and does not export is
    // internal to the translation, as an UMD factory's locals are to node, and what a declaration nests is no top-level name.
    bool Visible(Node declaration, string name) {
      var at = declaration;
      while (at is not Statement && places.Parents.GetValueOrDefault(at) is { } parent)
        at = parent;

      return places.Parents.GetValueOrDefault(at) switch {
        ExportNamedDeclaration => true,
        { } scope when tops.Contains(scope) => named.Contains(name),
        _ => false
      };
    }

    foreach (var global in this._globals.Values)
      // A variable the module holds as a constant table leaves as the constant, below.
      if (Visible(global.Declaration, global.Name) && !constants.ContainsKey(global.Name))
        Leaves(this.PlaceOf(places, global), global);

    // A variable the file exports holds what its declaration gives it, whether the file reads it as a constant or not at all.
    foreach (var declarator in places.Parents.Keys.OfType<VariableDeclarator>())
      if (declarator.Id is Identifier { Name: var name } id && Visible(id, name)) {
        // An exported variable the module neither holds as a constant nor as a variable is one nothing reads; it is still exported, so
        // what it holds leaves by the export, with no place of the IR to mark (#3753).
        object? declared = constants.TryGetValue(name, out var constant) ? constant
          : this._globals.Values.FirstOrDefault(global => global.Name == name && Visible(global.Declaration, name));
        if (constant is not null)
          Leaves(this.PlaceOf(places, constant), constant);

        if (declarator.Init is CallExpression { Callee: MemberExpression { Object: Identifier { Name: "Object" }, Property: Identifier { Name: "freeze" } }, Arguments: [ArrayExpression] } freeze) {
          Leaves(Frozen(freeze), declared);
          places.Freezes.Add(freeze);
        }
      }

    foreach (var model in exposed)
      foreach (var parameter in model.Parameters)
        places.Flows.Add((outside, this.PlaceOf(places, parameter)));

    this.ExposedClasses(places, outside, named, Visible, Leaves);
  }

  /// <summary>
  /// The classes outside code may hold an object of, whose fields it may read and whose members it may call (#3477): one the file
  /// exports or hands on as a value, one whose own methods hand on <c>this</c>, one an object of which flows to the outside - and the
  /// classes each of those derives from. A class of a file the entry requires, or one the file makes in a way it does not follow, stays
  /// visible as before; a class whose objects never leave the file, as bcrypt-pbkdf.js's EksBlowfish, is internal.
  /// </summary>
  private void ExposedClasses(FrozenPlaces places, Cell outside, HashSet<string> named, System.Func<Node, string, bool> visible, System.Action<Cell, object?> leaves) {
    var candidates = this.Classes.Values.Distinct().Where(type => type.IsPublic).ToList();
    var open = new HashSet<ClassModel>(ReferenceEqualityComparer.Instance);
    var made = places.Instances.Select(instance => instance.Type).ToHashSet(ReferenceEqualityComparer.Instance);
    foreach (var type in candidates)
      if (type.Declaration is not (ClassDeclaration or ClassExpression) || type.Path is not null || !made.Contains(type) || named.Contains(type.Name)
          || visible(type.Declaration, type.Name))
        open.Add(type);

    // A class named anywhere but as what a new makes, what a class extends or what a static member is read from is a value outside
    // code may get; a this anywhere but before a member is the object handed on.
    foreach (var node in places.Parents.Keys) {
      var parent = places.Parents[node];
      if (node is Identifier { Name: var name } && this.Classes.TryGetValue(name, out var valued) && valued.IsPublic
          && parent is not (NewExpression or ClassDeclaration or ClassExpression or MethodDefinition or PropertyDefinition)
          && !(parent is MemberExpression { Computed: false } member && (member.Object == node || member.Property == node))
          && !(parent is VariableDeclarator declarator && declarator.Id == node)
          && !(parent is Property { Computed: false } key && key.Key == node && key.Value != node))
        open.Add(valued);

      if (node is ThisExpression && !(parent is MemberExpression owner && owner.Object == node)) {
        var at = parent;
        while (at is not null and not (ClassDeclaration or ClassExpression))
          at = places.Parents.GetValueOrDefault(at);

        if (at is not null && candidates.FirstOrDefault(type => type.Declaration == at) is { } holder)
          open.Add(holder);
      }
    }

    var done = new HashSet<ClassModel>(ReferenceEqualityComparer.Instance);
    while (true) {
      foreach (var type in open.Except(done).ToList())
        foreach (var ancestor in type.Lineage.Where(ancestor => ancestor.IsPublic && !done.Contains(ancestor))) {
          done.Add(ancestor);
          open.Add(ancestor);
          foreach (var field in ancestor.Fields.Where(field => !field.Key.StartsWith('#')))
            leaves(this.PlaceOf(places, field.Variable), field.Variable);

          foreach (var global in ancestor.Statics.Values)
            leaves(this.PlaceOf(places, global), global);

          foreach (var model in this._binders.Keys.Where(model => model.Candidate.Class == ancestor && !model.Candidate.Name.StartsWith('#'))) {
            leaves(this.PlaceOf(places, model), model);
            foreach (var parameter in model.Parameters)
              places.Flows.Add((outside, this.PlaceOf(places, parameter)));
          }
        }

      // What flows into the outside, or into an Array that does, outside code may hold.
      var leaving = new HashSet<Cell>(ReferenceEqualityComparer.Instance) { Find(outside), Find(places.Unknown) };
      for (var grown = true; grown;) {
        grown = false;
        foreach (var (from, to) in places.Flows)
          if (leaving.Contains(Find(to)) && leaving.Add(Find(from)))
            grown = true;

        foreach (var cell in leaving.ToList())
          if (Find(cell).Element is { } element && leaving.Add(Find(element)))
            grown = true;
      }

      var more = places.Instances.Where(instance => instance.Type.IsPublic && !open.Contains(instance.Type) && leaving.Contains(Find(instance.Instance))).Select(instance => instance.Type).ToList();
      if (more.Count == 0 && open.All(type => done.Contains(type) || !type.IsPublic))
        return;

      open.UnionWith(more);
    }
  }

  /// <summary>Whether a place holds an Array, which a target can type read-only where it leaves the module.</summary>
  private static bool HoldsArray(object place) => place switch {
    // A place nothing types yet - a variable the module exports and never reads - may hold one too; where it turns out to hold none
    // in the IR, the boundary refuses its writes rather than mark it.
    FunctionModel model => model.Result is { Kind: JsKind.Array, IsView: false } || model.Result == JsType.Unknown,
    Variable variable => variable.Type is { Kind: JsKind.Array, IsView: false } || variable.Type == JsType.Unknown,
    // A constant table is an array of the IR whatever its elements, a view of them among them.
    ModuleConstant constant => constant.Constant.Type.IsArray,
    _ => false
  };

  /// <summary>
  /// The freezes that reach each class along the flows (Andersen's inclusion, PhD thesis 1994, over Steensgaard's classes): what one
  /// class holds reaches the class it flows into, with the elements of both; a freeze a class makes itself - of what it holds, wherever
  /// that came from - reaches back every class that flows into it, as that may be the Array it froze. A freeze that reached a class from
  /// one of the classes flowing into it reaches no other class flowing into it: a parameter frozen by one caller's Array is not each
  /// caller's Array frozen.
  /// </summary>
  private static void Propagate(FrozenPlaces places, IReadOnlyList<(Cell From, Cell To)> flows, Dictionary<Cell, HashSet<CallExpression>> into) {
    var edges = new HashSet<(Cell From, Cell To)>();
    var next = new Dictionary<Cell, List<Cell>>(ReferenceEqualityComparer.Instance);
    bool Edge(Cell from, Cell to) {
      var key = (Find(from), Find(to));
      if (key.Item1 == key.Item2 || !edges.Add(key))
        return false;

      if (!next.TryGetValue(key.Item1, out var targets))
        next[key.Item1] = targets = [];

      targets.Add(key.Item2);
      return true;
    }

    foreach (var (from, to) in flows)
      Edge(from, to);

    // The elements flow with the Array. A place that only hands it on - a parameter returned or passed as it is - has no place of
    // elements of its own, so they flow to the nearest places behind it that have one.
    for (var grown = true; grown;) {
      grown = false;
      foreach (var start in next.Keys.Where(cell => cell.Element is not null).ToList()) {
        var seen = new HashSet<Cell>(ReferenceEqualityComparer.Instance) { start };
        var pending = new Stack<Cell>(next[start]);
        while (pending.TryPop(out var at)) {
          if (!seen.Add(at))
            continue;

          if (at.Element is { } taken)
            grown |= Edge(start.Element!, taken);
          else if (next.TryGetValue(at, out var onward))
            foreach (var cell in onward)
              pending.Push(cell);
        }
      }
    }

    var back = new Dictionary<Cell, HashSet<CallExpression>>(ReferenceEqualityComparer.Instance);
    var ahead = new Dictionary<Cell, HashSet<CallExpression>>(ReferenceEqualityComparer.Instance);
    HashSet<CallExpression> Of(Dictionary<Cell, HashSet<CallExpression>> sets, Cell cell)
      => sets.TryGetValue(cell, out var set) ? set : sets[cell] = new(ReferenceEqualityComparer.Instance);

    for (var changed = true; changed;) {
      changed = false;
      foreach (var (from, to) in edges) {
        var count = Of(back, from).Count + Of(ahead, to).Count;
        Of(back, from).UnionWith(to.Freezes.Where(freeze => !places.NewFreezes.Contains(freeze)));
        Of(back, from).UnionWith(Of(back, to));
        Of(ahead, to).UnionWith(from.Freezes);
        Of(ahead, to).UnionWith(Of(back, from));
        Of(ahead, to).UnionWith(Of(ahead, from));
        changed |= Of(back, from).Count + Of(ahead, to).Count != count;
      }
    }

    foreach (var cell in back.Keys.Concat(ahead.Keys).Distinct()) {
      var reaching = new HashSet<CallExpression>(cell.Freezes, ReferenceEqualityComparer.Instance);
      reaching.UnionWith(Of(back, cell));
      reaching.UnionWith(Of(ahead, cell));
      into[cell] = reaching;
    }
  }

  /// <summary>
  /// Whether what a freeze freezes is an Array the file has just made, so that no argument a function was given can be it: an Array literal,
  /// a new Array, the result of a function that makes a new one on each call, or a local or a constant one of those initializes and nothing
  /// assigns again.
  /// </summary>
  private bool IsNew(FrozenPlaces places, FunctionModel model, Node frozen, int depth) {
    switch (frozen) {
      case ArrayExpression or NewExpression { Callee: Identifier { Name: "Array" } }:
        return true;
      case CallExpression call when this.Names.Callee(call.Callee) is { } callee:
        return this.ReturnsFresh(places, this.ModelOf(callee));
      case Identifier name when depth < 4:
        var bound = model.Bindings.GetValueOrDefault(name);
        if (bound is Variable { IsParameter: false } local && !places.Reassigned.Contains(local))
          return places.Parents.GetValueOrDefault(local.Declaration) is VariableDeclarator { Init: { } init } && this.IsNew(places, model, init, depth + 1);
        if (bound is ModuleConstant constant)
          return places.Parents.Keys.OfType<VariableDeclarator>().Where(declarator => declarator.Id is Identifier { Name: var declared } && declared == constant.Name)
            .ToList() is [{ Init: { } value }] && this.IsNew(places, this.Initializers, value, depth + 1);
        return false;
      default:
        return false;
    }
  }

  /// <summary>
  /// The value of a call: what the callee returns flows into it, which joins the caller's places to none of the callee's other callers' -
  /// a freeze of the value still reaches back the callee's result, and from there every call of it.
  /// </summary>
  private static Cell Returned(FrozenPlaces places, Cell result) {
    var value = new Cell();
    places.Flows.Add((result, value));
    return value;
  }

  /// <summary>What the file hands to a place it does not follow flows into the one place of all such values, which joins it to none of them.</summary>
  private static void Escape(FrozenPlaces places, Cell value) => places.Flows.Add((value, places.Unknown));

  /// <summary>A place a store into something the file does not follow writes: what is stored there flows into the place of such values.</summary>
  private static Cell Sink(FrozenPlaces places) {
    var cell = new Cell();
    Escape(places, cell);
    return cell;
  }

  /// <summary>What a read of something the file does not follow gives: whatever such places may hold flows into it.</summary>
  private static Cell Source(FrozenPlaces places) {
    var cell = new Cell();
    places.Flows.Add((places.Unknown, cell));
    return cell;
  }

  /// <summary>A class of its own for the Array a freeze makes where the file exports it, so that the freeze flows into the outside and reaches back no other class that does.</summary>
  private static Cell Frozen(CallExpression freeze) {
    var made = new Cell();
    made.Freezes.Add(freeze);
    return made;
  }

  /// <summary>The freezes that reach the class of a root: its own, and those the flows bring it.</summary>
  private static IReadOnlyCollection<CallExpression> Reach(Dictionary<Cell, HashSet<CallExpression>> reaching, Cell root)
    => reaching.TryGetValue(root, out var freezes) ? freezes : root.Freezes;

  private void FreezeWalk(FrozenPlaces places, FunctionModel model) {
    this._scope = model;
    if (model == this.Initializers) {
      foreach (var global in this._globals.Values.Where(global => global.Initializer is not null))
        Union(this.PlaceOf(places, global), this.FrozenValue(places, model, global.Initializer!));

      return;
    }

    if (model.Problem is not null || model.Candidate.Function is not { } function)
      return;

    var parameters = function.Params.ToList();
    for (var index = 0; index < parameters.Count; ++index)
      if (parameters[index] is AssignmentPattern { Right: { } given } && model.Parameters.ElementAtOrDefault(index) is { } parameter)
        Union(this.PlaceOf(places, parameter), this.FrozenValue(places, model, given));

    if (function.Body is FunctionBody body)
      foreach (var statement in body.Body)
        this.FreezeStatement(places, model, statement);
    else if (function.Body is Expression result)
      Union(this.PlaceOf(places, model), this.FrozenValue(places, model, result));
  }

  private Cell PlaceOf(FrozenPlaces places, object place) {
    if (!places.Places.TryGetValue(place, out var cell))
      places.Places[place] = cell = new Cell();

    return cell;
  }

  private static Cell Find(Cell cell) {
    var root = cell;
    while (root.Parent is { } parent)
      root = parent;

    while (cell.Parent is { } next && next != root) {
      cell.Parent = root;
      cell = next;
    }

    return root;
  }

  private static Cell Union(Cell first, Cell second) {
    var one = Find(first);
    var other = Find(second);
    if (one == other)
      return one;

    other.Parent = one;
    one.Freezes.AddRange(other.Freezes);
    if (one.Element is null)
      one.Element = other.Element;
    else if (other.Element is not null)
      Union(one.Element, other.Element);

    return Find(one);
  }

  private static Cell ElementOf(Cell cell) {
    var root = Find(cell);
    return root.Element ??= new Cell();
  }

  private static Cell Fresh(Cell? element = null) => new() { Element = element };

  private void FreezeStatement(FrozenPlaces places, FunctionModel model, Node? statement) {
    switch (statement) {
      case null or FunctionDeclaration or ClassDeclaration or EmptyStatement or Directive or BreakStatement or ContinueStatement or DebuggerStatement:
        return;
      case VariableDeclaration declaration:
        foreach (var declarator in declaration.Declarations)
          if (declarator.Init is { } init)
            this.Destructure(places, model, declarator.Id, this.FrozenValue(places, model, init), true);

        return;
      case ExpressionStatement expression:
        // A yielded value is an element of what the generator gives, and so is every element of what yield* goes over (#3477).
        if (expression.Expression is YieldExpression { Argument: { } produced } yielding) {
          var given = this.FrozenValue(places, model, produced);
          places.Flows.Add((yielding.Delegate ? ElementOf(given) : given, ElementOf(this.PlaceOf(places, model))));
          return;
        }

        this.FrozenValue(places, model, expression.Expression);
        return;
      case ReturnStatement { Argument: { } returned }:
        Union(this.PlaceOf(places, model), this.FrozenValue(places, model, returned));
        return;
      case ThrowStatement thrown:
        Escape(places, this.FrozenValue(places, model, thrown.Argument));
        return;
      case ForOfStatement loop:
        var iterated = ElementOf(this.FrozenValue(places, model, loop.Right));
        if (loop.Left is VariableDeclaration { Declarations: [var each] })
          this.Destructure(places, model, each.Id, iterated, true);
        else
          this.Destructure(places, model, loop.Left, iterated, false);

        this.FreezeStatement(places, model, loop.Body);
        return;
      case ForInStatement keys:
        this.FrozenValue(places, model, keys.Right);
        if (keys.Left is not VariableDeclaration)
          this.Destructure(places, model, keys.Left, Fresh(), false);

        this.FreezeStatement(places, model, keys.Body);
        return;
      case TryStatement attempt:
        this.FreezeStatement(places, model, attempt.Block);
        if (attempt.Handler is { } handler) {
          if (handler.Param is { } caught)
            this.Destructure(places, model, caught, Source(places), true);

          this.FreezeStatement(places, model, handler.Body);
        }

        this.FreezeStatement(places, model, attempt.Finalizer);
        return;
      default:
        foreach (var child in statement.ChildNodes)
          if (child is Statement or SwitchCase or VariableDeclaration)
            this.FreezeStatement(places, model, child);
          else if (child is Expression value)
            this.FrozenValue(places, model, value);

        return;
    }
  }

  /// <summary>Joins what a pattern binds or assigns with the parts of the value it takes apart.</summary>
  private void Destructure(FrozenPlaces places, FunctionModel model, Node target, Cell value, bool declaring) {
    switch (target) {
      case Identifier name:
        if (model.Bindings.GetValueOrDefault(name) is Variable variable) {
          if (!declaring)
            places.Reassigned.Add(variable);

          Union(this.PlaceOf(places, variable), value);
        }

        return;
      case MemberExpression member:
        Union(this.Stored(places, model, member), value);
        return;
      case ArrayPattern pattern:
        foreach (var element in pattern.Elements)
          if (element is RestElement rest)
            this.Destructure(places, model, rest.Argument, Fresh(ElementOf(value)), declaring);
          else if (element is not null)
            this.Destructure(places, model, element, ElementOf(value), declaring);

        return;
      case AssignmentPattern defaulted:
        this.Destructure(places, model, defaulted.Left, Union(value, this.FrozenValue(places, model, defaulted.Right)), declaring);
        return;
      case ObjectPattern objects:
        foreach (var property in objects.Properties)
          if (property is AssignmentProperty { Value: { } part })
            this.Destructure(places, model, part, Source(places), declaring);
          else if (property is RestElement rest)
            this.Destructure(places, model, rest.Argument, Source(places), declaring);

        return;
      default:
        return;
    }
  }

  /// <summary>The place a store into a member writes: a field, the parameter of a setter, an element.</summary>
  private Cell Stored(FrozenPlaces places, FunctionModel model, MemberExpression member, bool reading = false) {
    // A member the file does not follow takes what is stored into it, and gives what it may hold to a read.
    Cell Unfollowed() => reading ? Source(places) : Sink(places);
    var holder = this.FrozenValue(places, model, member.Object);
    if (member.Computed) {
      this.FrozenValue(places, model, member.Property);
      if (this.Of(member.Object).Kind == JsKind.Array)
        return ElementOf(holder);

      // A field by a key: the one a copy by key or a literal names, else any of them, as well as what the file does not follow (#2955).
      var place = Unfollowed();
      foreach (var field in this.KeyedFields(member))
        places.Flows.Add(reading ? (this.PlaceOf(places, field.Variable), place) : (place, this.PlaceOf(places, field.Variable)));

      return place;
    }

    if (Binder.KeyOf(member) is not { } key)
      return Unfollowed();

    if (this.Names.ClassNamed(member.Object) is { } owner)
      return owner.Statics.TryGetValue(key, out var held) ? this.PlaceOf(places, held) : Unfollowed();

    if (this.Of(member.Object).Class is { } type) {
      if (type.Field(key) is { } field)
        return this.PlaceOf(places, field.Variable);

      if (type.Lineage.Select(each => each.OwnMember(MemberKind.Setter, key)).FirstOrDefault(setter => setter is not null) is { } setter
          && this.ModelOf(setter).Parameters.FirstOrDefault() is { } parameter)
        return this.PlaceOf(places, parameter);
    }

    return Unfollowed();
  }

  /// <summary>
  /// The fields <c>o[key]</c> may name: of the class of the object, those above it and those below it, which the object may be of; only
  /// the one of the key where a copy by key or a literal says it.
  /// </summary>
  private IEnumerable<ClassField> KeyedFields(MemberExpression member) {
    if (this.Of(member.Object).Class is not { } type)
      return [];

    var key = member.Property is StringLiteral { Value: var literal } ? literal : this.BoundKey(member);
    return this.Classes.Values.Append(type).Where(other => other.Lineage.Contains(type) || type.Lineage.Contains(other))
      .SelectMany(other => other.Fields).Where(field => key is null || field.Key == key).Distinct();
  }

  /// <summary>
  /// <c>a[key] = b[key]</c> of objects and one variable <c>key</c>, the copy a loop over the keys makes: each field of <c>b</c> flows into
  /// the field of <c>a</c> of the same key only, or to where the file does not follow where <c>a</c> has none.
  /// </summary>
  private bool CopiedByKey(FrozenPlaces places, FunctionModel model, AssignmentExpression assignment) {
    if (assignment is not {
      Operator: Operator.Assignment,
      Left: MemberExpression { Computed: true, Property: Identifier into } target,
      Right: MemberExpression { Computed: true, Property: Identifier from } source
    } || model.Bindings.GetValueOrDefault(into) is not Variable key || model.Bindings.GetValueOrDefault(from) != key
        || this.Of(target.Object).Class is null || this.Of(source.Object).Class is null)
      return false;

    this.FrozenValue(places, model, target.Object);
    this.FrozenValue(places, model, source);
    var taking = this.KeyedFields(target).ToLookup(field => field.Key);
    foreach (var field in this.KeyedFields(source)) {
      var held = this.PlaceOf(places, field.Variable);
      if (!taking.Contains(field.Key))
        Escape(places, held);

      foreach (var taken in taking[field.Key])
        places.Flows.Add((held, this.PlaceOf(places, taken.Variable)));
    }

    return true;
  }

  /// <summary>The class of places the value of an expression is in; visits what it holds on the way.</summary>
  private Cell FrozenValue(FrozenPlaces places, FunctionModel model, Node node) {
    if (places.Values.TryGetValue((model, node), out var known))
      return known;

    var cell = this.FrozenValueOf(places, model, node);
    places.Values[(model, node)] = cell;
    places.ByNode[node] = places.ByNode.TryGetValue(node, out var other) ? Either(places, other, cell) : cell;
    return cell;
  }

  /// <summary>
  /// What a node that several copies of a function share may hold: the places of each flow into it, which joins none of them, so that
  /// the copy of <c>o[key]</c> for one key is not the copy for another.
  /// </summary>
  private static Cell Either(FrozenPlaces places, Cell first, Cell second) {
    if (Find(first) == Find(second))
      return first;

    var either = new Cell();
    places.Flows.Add((first, either));
    places.Flows.Add((second, either));
    return either;
  }

  private Cell FrozenValueOf(FrozenPlaces places, FunctionModel model, Node node) {
    switch (node) {
      case Identifier name:
        if (model.Bindings.GetValueOrDefault(name) is { } bound)
          return this.PlaceOf(places, bound);

        if (model.FunctionValues.TryGetValue(name, out var named))
          places.Escaping.Add(named);

        return name.Name is "undefined" or "NaN" or "Infinity" ? Fresh() : Source(places);
      case Acornima.Ast.Literal or ThisExpression or TemplateLiteral or Super or ClassExpression:
        foreach (var child in node.ChildNodes.OfType<Expression>())
          this.FrozenValue(places, model, child);

        return Fresh();
      case ArrowFunctionExpression or FunctionExpression:
        if (model.Nested.TryGetValue(node, out var nested))
          places.Escaping.Add(nested);

        return Fresh();
      case UpdateExpression step:
        if (step.Argument is Identifier stepped && model.Bindings.GetValueOrDefault(stepped) is Variable variable)
          places.Reassigned.Add(variable);

        this.FrozenValue(places, model, step.Argument);
        return Fresh();
      case UnaryExpression unary:
        this.FrozenValue(places, model, unary.Argument);
        return Fresh();
      case ArrayExpression literal:
        var made = Fresh();
        // Each element flows into the elements of the new Array, which joins it to none of the other elements (#3477).
        foreach (var element in literal.Elements)
          if (element is SpreadElement spread)
            places.Flows.Add((ElementOf(this.FrozenValue(places, model, spread.Argument)), ElementOf(made)));
          else if (element is not null)
            places.Flows.Add((this.FrozenValue(places, model, element), ElementOf(made)));

        return made;
      case ObjectExpression literal:
        var type = this.Of(literal).Class;
        foreach (var property in literal.Properties)
          if (property is Property { Value: Expression value } entry) {
            var held = type is not null && !entry.Computed && entry.Key is Identifier { Name: var key } && type.Field(key) is { } field
              ? this.PlaceOf(places, field.Variable)
              : Sink(places);
            Union(held, this.FrozenValue(places, model, value));
          } else if (property is SpreadElement spread) {
            Escape(places, this.FrozenValue(places, model, spread.Argument));
          }

        return Fresh();
      case MemberExpression member:
        return this.Read(places, model, member);
      case CallExpression call:
        return this.Called(places, model, call);
      case NewExpression creation:
        return this.Created(places, model, creation);
      case ConditionalExpression choice:
        this.FrozenValue(places, model, choice.Test);
        return Union(this.FrozenValue(places, model, choice.Consequent), this.FrozenValue(places, model, choice.Alternate));
      case LogicalExpression either:
        return Union(this.FrozenValue(places, model, either.Left), this.FrozenValue(places, model, either.Right));
      case BinaryExpression binary:
        this.FrozenValue(places, model, binary.Left);
        this.FrozenValue(places, model, binary.Right);
        return Fresh();
      case SequenceExpression sequence:
        foreach (var part in sequence.Expressions.Take(sequence.Expressions.Count - 1))
          this.FrozenValue(places, model, part);

        return this.FrozenValue(places, model, sequence.Expressions[^1]);
      case AssignmentExpression copy when this.CopiedByKey(places, model, copy):
        return this.FrozenValue(places, model, copy.Right);
      case AssignmentExpression assignment:
        var assigned = this.FrozenValue(places, model, assignment.Right);
        if (assignment.Operator is Operator.Assignment or Operator.LogicalAndAssignment or Operator.LogicalOrAssignment or Operator.NullishCoalescingAssignment) {
          this.Destructure(places, model, assignment.Left, assigned, false);
          return assigned;
        }

        this.Destructure(places, model, assignment.Left, Fresh(), false);
        return Fresh();
      case ChainExpression chain:
        return this.FrozenValue(places, model, chain.Expression);
      default:
        foreach (var child in node.ChildNodes.OfType<Expression>())
          Escape(places, this.FrozenValue(places, model, child));

        return Source(places);
    }
  }

  private Cell Read(FrozenPlaces places, FunctionModel model, MemberExpression member) {
    if (member.Computed || Binder.KeyOf(member) is not { } key || key == "length")
      return member.Computed ? this.Stored(places, model, member, true) : this.ReadObject(places, model, member);

    if (this.Names.ClassNamed(member.Object) is { } owner) {
      if (owner.Statics.TryGetValue(key, out var held))
        return this.PlaceOf(places, held);

      if (this.Names.StaticGetter(member) is { } getter)
        return this.PlaceOf(places, this.ModelOf(getter));

      if (owner.Member(MemberKind.Method, key, true) is { } method)
        places.Escaping.Add(method);

      return Source(places);
    }

    this.FrozenValue(places, model, member.Object);
    if (this.Of(member.Object).Class is { } type) {
      if (type.Field(key) is { } field)
        return this.PlaceOf(places, field.Variable);

      if (type.Lineage.Select(each => each.OwnMember(MemberKind.Getter, key)).FirstOrDefault(getter => getter is not null) is { } getter)
        return this.PlaceOf(places, this.ModelOf(getter));

      if (this.MethodOf(type, key) is { } method)
        places.Escaping.Add(method);
    }

    return Source(places);
  }

  private Cell ReadObject(FrozenPlaces places, FunctionModel model, MemberExpression member) {
    this.FrozenValue(places, model, member.Object);
    return Fresh();
  }

  private void Passed(FrozenPlaces places, FunctionModel model, IEnumerable<Node> arguments, FunctionModel callee) {
    var given = arguments.ToList();
    var declared = callee.Candidate.Function?.Params.ToList() ?? [];
    for (var index = 0; index < given.Count; ++index) {
      if (given[index] is SpreadElement spread) {
        Escape(places, ElementOf(this.FrozenValue(places, model, spread.Argument)));
        foreach (var parameter in callee.Parameters.Skip(index))
          places.Flows.Add((places.Unknown, this.PlaceOf(places, parameter)));

        continue;
      }

      var value = this.FrozenValue(places, model, given[index]);
      var rest = declared.FindIndex(parameter => parameter is RestElement);
      // An argument flows into its parameter, which joins it to no other argument of the function.
      if (rest >= 0 && index >= rest && callee.Parameters.ElementAtOrDefault(rest) is { } collected)
        places.Flows.Add((value, ElementOf(this.PlaceOf(places, collected))));
      else if (callee.Parameters.ElementAtOrDefault(index) is { } parameter)
        places.Flows.Add((value, this.PlaceOf(places, parameter)));
      else
        Escape(places, value);
    }
  }

  /// <summary>
  /// Whether each call of a function returns an Array it makes in that call and keeps nowhere: every <c>return</c> gives an Array literal,
  /// a <c>new Array</c>, or a local of its own that one of those initializes, that is never assigned again and that the function only
  /// indexes, measures, calls the methods of, loops over and returns - no store of it, no argument, no closure that sees it.
  /// </summary>
  private bool ReturnsFresh(FrozenPlaces places, FunctionModel called) {
    if (places.Fresh.TryGetValue(called, out var known))
      return known;

    places.Fresh[called] = false;
    var fresh = called.Problem is null && called.Candidate.Function is { } function && this.FreshFrom(places, function, called.Bindings);
    places.Fresh[called] = fresh;
    return fresh;
  }

  private static bool Made(Node? value) => value is ArrayExpression || value is NewExpression { Callee: Identifier { Name: "Array" } };

  private bool FreshFrom(FrozenPlaces places, IFunction function, Dictionary<Node, object> bindings) {
    // An Array the function makes, or one a function it calls makes on each call, as OpCodes.CreateArray does.
    bool Making(Node? value) => Made(value) || value is CallExpression call && this.Names.Callee(call.Callee) is { } callee && this.ReturnsFresh(places, this.ModelOf(callee));
    if (function.Body is not FunctionBody body)
      return Making(function.Body);

    var returned = new List<Node?>();
    var held = new HashSet<Variable>();
    // The returns of the function itself, not of a closure in it.
    void Visit(Node node) {
      if (node is ReturnStatement statement)
        returned.Add(statement.Argument);

      foreach (var child in node.ChildNodes.Where(child => child is not IFunction))
        Visit(child);
    }

    Visit(body);
    if (returned.Count == 0)
      return false;

    foreach (var value in returned) {
      if (Making(value))
        continue;

      if (value is not Identifier name || bindings.GetValueOrDefault(name) is not Variable { IsParameter: false } local)
        return false;

      held.Add(local);
    }

    // Every use of a returned local is one that keeps it nowhere, and none stands in a closure.
    bool Kept(Node node, Node? parent, bool inner) {
      if (node is Identifier use && bindings.GetValueOrDefault(use) is Variable variable && held.Contains(variable)) {
        var allowed = !inner && parent switch {
          VariableDeclarator declarator => declarator.Id == use && Making(declarator.Init),
          MemberExpression member => member.Object == use,
          ReturnStatement => true,
          ForOfStatement loop => loop.Right == use,
          _ => false
        };
        if (!allowed)
          return true;
      }

      foreach (var child in node.ChildNodes)
        if (Kept(child, node, inner || node is IFunction && parent is not null))
          return true;

      return false;
    }

    if (Kept(body, null, false))
      return false;

    // Each returned local is declared, with an Array it makes, in the function itself.
    return held.All(local => FreshDeclared(body, local, bindings, Making));
  }

  private static bool FreshDeclared(Node node, Variable local, Dictionary<Node, object> bindings, System.Func<Node?, bool> making)
    => node is VariableDeclarator { Id: Identifier id } declarator && bindings.GetValueOrDefault(id) == local && making(declarator.Init)
      || node.ChildNodes.Any(child => child is not IFunction && FreshDeclared(child, local, bindings, making));

  private void Escaped(FrozenPlaces places, FunctionModel model, IEnumerable<Node> arguments) {
    foreach (var argument in arguments)
      Escape(places, this.FrozenValue(places, model, argument is SpreadElement spread ? spread.Argument : argument));
  }

  private void ReadOnly(FrozenPlaces places, FunctionModel model, IEnumerable<Node> arguments) {
    foreach (var argument in arguments)
      this.FrozenValue(places, model, argument is SpreadElement spread ? spread.Argument : argument);
  }

  private Cell Called(FrozenPlaces places, FunctionModel model, CallExpression call) {
    var builtin = this.Names.Builtin(call);
    // A freeze of an object of a class is no freeze of an Array: what writes it once frozen is refused where it is frozen (#2879).
    if (builtin == "Object.freeze" && call.Arguments is [Expression frozen]) {
      var held = this.FrozenValue(places, model, frozen);
      if (this.Of(frozen).Kind == JsKind.Array) {
        Find(held).Freezes.Add(call);
        places.Freezes.Add(call);
        places.Made.Add((call, model, frozen));
      }

      return held;
    }

    // super(…), super.m(…), Base.call(this, …) and C.prototype.m.call(o, …) run a member of the file, whose parameters take what is passed.
    if (Inheritance.Of(call, model.Candidate.Class, this.Names.ClassNamed) is { } inherited) {
      if (inherited.Receiver is { } receiving)
        this.FrozenValue(places, model, receiving);

      if (inherited.Member is not { } member) {
        this.Escaped(places, model, inherited.Arguments);
        return inherited.IsConstructor ? Fresh() : Source(places);
      }

      var run = this.ModelOf(member);
      this.Passed(places, model, inherited.Arguments, run);
      return inherited.IsConstructor ? Fresh() : Returned(places, this.PlaceOf(places, run));
    }

    if (Binder.PushApply(call) is var (pushed, elements)) {
      places.Flows.Add((ElementOf(this.FrozenValue(places, model, elements.Argument)), ElementOf(this.FrozenValue(places, model, pushed))));
      return Fresh();
    }

    if (this.Names.Callee(call.Callee) is { } callee) {
      var called = this.ModelOf(callee);
      this.Passed(places, model, call.Arguments, called);
      // A function that makes a new Array on each call returns one no other call holds: a freeze of what one call returns is no freeze of
      // what the next returns, nor of the Array the function builds before it returns it.
      return this.ReturnsFresh(places, called) ? Fresh(ElementOf(this.PlaceOf(places, called))) : Returned(places, this.PlaceOf(places, called));
    }

    if (call.Callee is (ArrowFunctionExpression or FunctionExpression) && model.Nested.TryGetValue(call.Callee, out var inline)) {
      var ran = this.ModelOf(inline);
      this.Passed(places, model, call.Arguments, ran);
      return Returned(places, this.PlaceOf(places, ran));
    }

    if (call.Callee is MemberExpression { Computed: false } invoked && Binder.KeyOf(invoked) is { } key) {
      var receiver = this.Of(invoked.Object);
      if (receiver.Class is { } type && this.Names.ClassNamed(invoked.Object) is null) {
        var holder = this.FrozenValue(places, model, invoked.Object);
        var methods = this.Classes.Values.Distinct().Where(other => other.Lineage.Contains(type) || type.Lineage.Contains(other))
          .Select(other => other.OwnMember(MemberKind.Method, key)).OfType<Candidate>().ToList();
        if (methods.Count == 0) {
          Escape(places, holder);
          this.Escaped(places, model, call.Arguments);
          return Source(places);
        }

        var result = Fresh();
        foreach (var method in methods) {
          var model2 = this.ModelOf(method);
          this.Passed(places, model, call.Arguments, model2);
          places.Flows.Add((this.PlaceOf(places, model2), result));
        }

        return result;
      }

      if (receiver.Kind == JsKind.Array && builtin is null)
        return this.ArrayMethod(places, model, call, key, this.FrozenValue(places, model, invoked.Object));

      if (builtin is not null) {
        switch (builtin) {
          case "Array.from" when call.Arguments is [Expression source]:
            return Fresh(ElementOf(this.FrozenValue(places, model, source)));
          case "Array.of":
            var listed = Fresh();
            foreach (var argument in call.Arguments)
              places.Flows.Add((this.FrozenValue(places, model, argument), ElementOf(listed)));

            return listed;
          case "crypto.getRandomValues" when call.Arguments is [Expression filled]:
            return this.FrozenValue(places, model, filled);
          case { } pure when pure.StartsWith("Math.", System.StringComparison.Ordinal) || pure.StartsWith("String.", System.StringComparison.Ordinal)
                             || pure.StartsWith("Number.", System.StringComparison.Ordinal) || pure.StartsWith("console.", System.StringComparison.Ordinal)
                             || pure.StartsWith("BigInt", System.StringComparison.Ordinal) || pure is "JSON.stringify" or "Array.isArray" or "ArrayBuffer.isView"
                               or "Object.keys" or "Date.now" or "performance.now" or "parseInt" or "parseFloat" or "isNaN" or "isFinite" or "String" or "Number" or "Boolean":
            this.ReadOnly(places, model, call.Arguments);
            return Fresh();
        }
      }

      if (receiver.Kind is JsKind.String or JsKind.Number or JsKind.BigInt or JsKind.Boolean) {
        this.FrozenValue(places, model, invoked.Object);
        this.ReadOnly(places, model, call.Arguments);
        return Fresh();
      }
    }

    if (builtin is "String" or "Number" or "Boolean" or "BigInt" or "parseInt" or "parseFloat" or "isNaN" or "isFinite") {
      this.ReadOnly(places, model, call.Arguments);
      return Fresh();
    }

    Escape(places, this.FrozenValue(places, model, call.Callee));
    this.Escaped(places, model, call.Arguments);
    return Source(places);
  }

  private Cell ArrayMethod(FrozenPlaces places, FunctionModel model, CallExpression call, string key, Cell array) {
    var arguments = call.Arguments.Cast<Node>().ToList();
    switch (key) {
      case "push" or "unshift":
        foreach (var argument in arguments)
          places.Flows.Add((argument is SpreadElement spread ? ElementOf(this.FrozenValue(places, model, spread.Argument)) : this.FrozenValue(places, model, argument), ElementOf(array)));

        return Fresh();
      case "splice":
        this.ReadOnly(places, model, arguments.Take(2));
        foreach (var inserted in arguments.Skip(2))
          places.Flows.Add((this.FrozenValue(places, model, inserted), ElementOf(array)));

        return Fresh(ElementOf(array));
      case "fill":
        if (arguments.Count > 0)
          places.Flows.Add((this.FrozenValue(places, model, arguments[0]), ElementOf(array)));

        this.ReadOnly(places, model, arguments.Skip(1));
        return array;
      case "copyWithin" or "reverse":
        this.ReadOnly(places, model, arguments);
        return array;
      case "sort" when arguments.Count == 0:
        return array;
      case "pop" or "shift" or "at":
        this.ReadOnly(places, model, arguments);
        return ElementOf(array);
      case "slice" or "toReversed" or "flat" or "concat" or "with":
        var copy = Fresh(ElementOf(array));
        if (key == "flat")
          places.Flows.Add((ElementOf(ElementOf(array)), ElementOf(copy)));

        foreach (var argument in arguments) {
          var given = this.FrozenValue(places, model, argument);
          if (key is "concat" or "with") {
            places.Flows.Add((given, ElementOf(copy)));
            if (key == "concat")
              places.Flows.Add((ElementOf(given), ElementOf(copy)));
          }
        }

        return copy;
      case "indexOf" or "lastIndexOf" or "includes" or "join" or "toString" or "keys":
        this.ReadOnly(places, model, arguments);
        return Fresh();
      case "values":
        return Fresh(ElementOf(array));
      case "entries":
        return Fresh(Fresh(ElementOf(array)));
      case "forEach" or "map" or "filter" or "some" or "every" or "find" or "findIndex" or "findLast" or "findLastIndex" or "flatMap"
        or "reduce" or "reduceRight" or "sort" or "toSorted":
        return this.Iterated(places, model, arguments, key, array);
      default:
        Escape(places, array);
        this.Escaped(places, model, arguments);
        return Source(places);
    }
  }

  /// <summary>An Array method with a callback: the callback's parameters take the elements, the index and the Array itself.</summary>
  private Cell Iterated(FrozenPlaces places, FunctionModel model, List<Node> arguments, string key, Cell array) {
    if (key == "toSorted" && arguments.Count == 0)
      return Fresh(ElementOf(array));

    if (arguments.FirstOrDefault() is not (ArrowFunctionExpression or FunctionExpression) || !model.Nested.TryGetValue(arguments[0], out var candidate)) {
      Escape(places, array);
      this.Escaped(places, model, arguments);
      return Source(places);
    }

    var callback = this.ModelOf(candidate);
    places.Values[(model, arguments[0])] = Fresh();
    Cell Parameter(int index) => callback.Parameters.ElementAtOrDefault(index) is { } parameter ? this.PlaceOf(places, parameter) : Fresh();
    if (key is "reduce" or "reduceRight") {
      var accumulated = Parameter(0);
      Union(accumulated, arguments.Count > 1 ? this.FrozenValue(places, model, arguments[1]) : ElementOf(array));
      Union(accumulated, this.PlaceOf(places, callback));
      Union(Parameter(1), ElementOf(array));
      Union(Parameter(3), array);
      return accumulated;
    }

    if (key is "sort" or "toSorted") {
      Union(Parameter(0), ElementOf(array));
      Union(Parameter(1), ElementOf(array));
      return key == "sort" ? array : Fresh(ElementOf(array));
    }

    Union(Parameter(0), ElementOf(array));
    Union(Parameter(2), array);
    this.Escaped(places, model, arguments.Skip(1));
    return key switch {
      "map" => Fresh(this.PlaceOf(places, callback)),
      "flatMap" => Fresh(Union(this.PlaceOf(places, callback), ElementOf(this.PlaceOf(places, callback)))),
      "filter" => Fresh(ElementOf(array)),
      "find" or "findLast" => ElementOf(array),
      _ => Fresh()
    };
  }

  private Cell Created(FrozenPlaces places, FunctionModel model, NewExpression creation) {
    if (creation.Callee is Identifier { Name: var name }) {
      if (this.Classes.TryGetValue(name, out var type) && type.Initial is { } constructor && type.Path is null) {
        this.Passed(places, model, creation.Arguments, this.ModelOf(constructor));
        var instance = Fresh();
        places.Instances.Add((type, instance));
        return instance;
      }

      if (this.Classes.TryGetValue(name, out var plain) || _typedArrayNames.Contains(name)) {
        this.ReadOnly(places, model, creation.Arguments);
        var instance = Fresh();
        if (plain is not null)
          places.Instances.Add((plain, instance));

        return instance;
      }

      if (name == "Array") {
        var made = Fresh();
        if (creation.Arguments.Count == 1)
          this.ReadOnly(places, model, creation.Arguments);
        else
          foreach (var argument in creation.Arguments)
            places.Flows.Add((this.FrozenValue(places, model, argument), ElementOf(made)));

        return made;
      }
    }

    Escape(places, this.FrozenValue(places, model, creation.Callee));
    this.Escaped(places, model, creation.Arguments);
    return Fresh();
  }

  /// <summary>
  /// Whether the variable a write reads holds a frozen Array there on every path: a <c>const</c> - or a variable never assigned again -
  /// whose declaration freezes its value, or one a statement <c>Object.freeze(v)</c> of a block the write stands later in freezes.
  /// </summary>
  private bool KnownFrozen(FrozenPlaces places, FunctionModel model, Node array, Node write) {
    if (array is not Identifier name || model.Bindings.GetValueOrDefault(name) is not Variable variable || places.Reassigned.Contains(variable))
      return false;

    var initializer = variable.IsGlobal ? variable.Initializer : places.Parents.GetValueOrDefault(variable.Declaration) is VariableDeclarator { Init: var init } ? init : null;
    if (initializer is CallExpression initial && places.Freezes.Contains(initial))
      return true;

    for (Node at = write; places.Parents.GetValueOrDefault(at) is { } parent; at = parent) {
      if (at is IFunction)
        return false;

      if (Statements(parent) is { } statements)
        foreach (var statement in statements.TakeWhile(statement => statement != at))
          if (statement is ExpressionStatement { Expression: CallExpression { Arguments: [Identifier frozen] } freeze } && places.Freezes.Contains(freeze)
              && model.Bindings.GetValueOrDefault(frozen) == variable)
            return true;
    }

    return false;
  }

  /// <summary>
  /// Whether a write comes before every freeze of its Array on every path: it reads a local of its own, never assigned again, whose
  /// declaration makes a new Array, and every freeze of the class is a statement <c>Object.freeze(v)</c> of that local, later in a block
  /// of the write that no loop repeats.
  /// </summary>
  private bool KnownUnfrozen(FrozenPlaces places, Dictionary<Cell, HashSet<CallExpression>> reaching, FunctionModel model, Node array, Node write, Cell root) {
    if (array is not Identifier name || model.Bindings.GetValueOrDefault(name) is not Variable { IsGlobal: false, IsParameter: false } variable || places.Reassigned.Contains(variable)
        || places.Parents.GetValueOrDefault(variable.Declaration) is not VariableDeclarator { Init: ArrayExpression or NewExpression })
      return false;

    // A local declared in a block is a new one each time the block runs, whatever loop repeats it.
    var declared = places.Parents.GetValueOrDefault(places.Parents.GetValueOrDefault(variable.Declaration) ?? variable.Declaration) is { } declaration
      ? places.Parents.GetValueOrDefault(declaration) : null;
    foreach (var freeze in Reach(reaching, root)) {
      if (freeze.Arguments is not [Identifier frozen] || model.Bindings.GetValueOrDefault(frozen) != variable || StatementOf(places, freeze) is not { } statement
          || places.Parents.GetValueOrDefault(statement) is not { } block || Statements(block) is not { } statements)
        return false;

      var before = false;
      for (Node at = write; places.Parents.GetValueOrDefault(at) is { } parent; at = parent) {
        if (at is IFunction)
          return false;

        if (parent == block) {
          before = statements.TakeWhile(each => each != statement).Contains(at);
          break;
        }
      }

      if (!before)
        return false;

      if (declared != block)
        for (Node? at = block; at is not (null or IFunction); at = places.Parents.GetValueOrDefault(at))
          if (at is ForStatement or ForInStatement or ForOfStatement or WhileStatement or DoWhileStatement)
            return false;
    }

    return true;
  }

  /// <summary>
  /// Whether the Array a write reads is made by the very expression that reads it - a literal, a new Array, a copy, the result of a function
  /// that makes one on each call, or what reverse and its kin give back of one: no freeze can have come before, whatever freezes it after.
  /// </summary>
  private bool MadeHere(FrozenPlaces places, Node array) => array switch {
    _ when Made(array) => true,
    CallExpression call when this.Names.Callee(call.Callee) is { } callee => this.ReturnsFresh(places, this.ModelOf(callee)),
    CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: var method }, Object: var receiver } } when this.Of(receiver) is { Kind: JsKind.Array, IsView: false }
      => method is "slice" or "concat" or "map" or "filter" or "toReversed" or "toSorted" || method is "reverse" or "sort" or "fill" or "copyWithin" && this.MadeHere(places, receiver),
    _ => false
  };

  /// <summary>The statement of a block a freeze stands in, with no function between, or <see langword="null"/>.</summary>
  private static Node? StatementOf(FrozenPlaces places, Node freeze) {
    for (var at = freeze; places.Parents.GetValueOrDefault(at) is { } parent; at = parent) {
      if (at is IFunction)
        return null;

      if (Statements(parent) is not null)
        return at;
    }

    return null;
  }

  /// <summary>
  /// Whether a write reads a local that an earlier statement of an enclosing block has just assigned a new Array - <c>v = []</c> - with no
  /// statement between that names it, and that the statement of the write names only to index, measure, push, unshift, pop or shift it:
  /// the Array is the one just made, which nothing could have frozen, whatever the local held before.
  /// </summary>
  private static bool JustMade(FrozenPlaces places, FunctionModel model, Node array, Node write) {
    if (array is not Identifier name || model.Bindings.GetValueOrDefault(name) is not Variable { IsParameter: false } variable)
      return false;

    bool Names(Node node) => node is Identifier use && model.Bindings.GetValueOrDefault(use) == variable || node.ChildNodes.Any(Names);
    bool Safe(Node node, Node? parent, Node? above) {
      if (node is Identifier use && model.Bindings.GetValueOrDefault(use) == variable)
        return parent is MemberExpression member && member.Object == use
          && (above is not CallExpression call || call.Callee != member || Binder.KeyOf(member) is "push" or "unshift" or "pop" or "shift");

      return node is not IFunction && node.ChildNodes.All(child => Safe(child, node, parent));
    }

    for (Node at = write; places.Parents.GetValueOrDefault(at) is { } parent; at = parent) {
      if (at is IFunction)
        return false;

      if (Statements(parent) is not { } statements)
        continue;

      if (!Safe(at, parent, null))
        return false;

      foreach (var earlier in statements.TakeWhile(statement => statement != at).Reverse()) {
        if (!Names(earlier))
          continue;

        return earlier is ExpressionStatement { Expression: AssignmentExpression { Operator: Operator.Assignment, Left: Identifier assigned, Right: ArrayExpression or NewExpression { Callee: Identifier { Name: "Array" } } } }
          && model.Bindings.GetValueOrDefault(assigned) == variable;
      }
    }

    return false;
  }

  private static IReadOnlyList<Node>? Statements(Node block) => block switch {
    BlockStatement statements => [.. statements.Body],
    SwitchCase branch => [.. branch.Consequent],
    Program program => [.. program.Body],
    _ => null
  };
}
