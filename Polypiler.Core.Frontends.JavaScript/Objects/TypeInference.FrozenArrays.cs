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
  Possible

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

    /// <summary>Whether each call of a function returns an Array of its own making, which it keeps nowhere (<see cref="ReturnsFresh"/>).</summary>
    public readonly Dictionary<FunctionModel, bool> Fresh = new(ReferenceEqualityComparer.Instance);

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

    if (!places.ByNode.TryGetValue(array, out var cell))
      return Freezing.Possible;

    var root = Find(cell);
    if (root.Freezes.Count == 0)
      return Freezing.Never;

    if (this.KnownFrozen(places, model, array, write))
      return Freezing.Known;

    return this.KnownUnfrozen(places, model, array, write, root) ? Freezing.Never : Freezing.Possible;
  }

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
          Union(this.PlaceOf(places, parameter), places.Unknown);

        Union(this.PlaceOf(places, model), places.Unknown);
      }

      this.Exposed(places);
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
    var exposed = this._binders.Keys.Where(model => model != this.Initializers && (model.IsPublic || model.Candidate.IsPublic)).ToList();
    foreach (var model in exposed)
      Union(outside, this.PlaceOf(places, model));

    foreach (var type in this.Classes.Values.Distinct().Where(type => type.IsPublic))
      foreach (var field in type.Fields.Where(field => !field.Key.StartsWith('#')))
        Union(outside, this.PlaceOf(places, field.Variable));

    // What reaches a place the file does not follow - a callee it does not know, a function value, a thrown value - outside code may hold.
    Union(outside, places.Unknown);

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
          if (places.ByNode.TryGetValue(id, out var cell))
            Union(outside, cell);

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
            Union(outside, held);

          if (value is CallExpression { Callee: MemberExpression { Object: Identifier { Name: "Object" }, Property: Identifier { Name: "freeze" } }, Arguments: [var frozen] } freeze) {
            if (frozen is ArrayExpression) {
              Find(outside).Freezes.Add(freeze);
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
      if (Visible(global.Declaration, global.Name) || this.Classes.Values.Any(type => type.IsPublic && type.Statics.ContainsValue(global)))
        Union(outside, this.PlaceOf(places, global));

    // A variable the file exports holds what its declaration gives it, whether the file reads it as a constant or not at all.
    foreach (var declarator in places.Parents.Keys.OfType<VariableDeclarator>())
      if (declarator.Id is Identifier { Name: var name } id && Visible(id, name)) {
        if (constants.TryGetValue(name, out var constant))
          Union(outside, this.PlaceOf(places, constant));

        if (declarator.Init is CallExpression { Callee: MemberExpression { Object: Identifier { Name: "Object" }, Property: Identifier { Name: "freeze" } }, Arguments: [ArrayExpression] } freeze) {
          Find(outside).Freezes.Add(freeze);
          places.Freezes.Add(freeze);
        }
      }

    if (Find(outside).Freezes.Count == 0)
      return;

    foreach (var model in exposed)
      foreach (var parameter in model.Parameters)
        Union(this.PlaceOf(places, parameter), outside);
  }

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
        this.FrozenValue(places, model, expression.Expression);
        return;
      case ReturnStatement { Argument: { } returned }:
        Union(this.PlaceOf(places, model), this.FrozenValue(places, model, returned));
        return;
      case ThrowStatement thrown:
        Union(places.Unknown, this.FrozenValue(places, model, thrown.Argument));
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
            this.Destructure(places, model, caught, places.Unknown, true);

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
            this.Destructure(places, model, part, places.Unknown, declaring);
          else if (property is RestElement rest)
            this.Destructure(places, model, rest.Argument, places.Unknown, declaring);

        return;
      default:
        return;
    }
  }

  /// <summary>The place a store into a member writes: a field, the parameter of a setter, an element.</summary>
  private Cell Stored(FrozenPlaces places, FunctionModel model, MemberExpression member) {
    var holder = this.FrozenValue(places, model, member.Object);
    if (member.Computed) {
      this.FrozenValue(places, model, member.Property);
      return this.Of(member.Object).Kind == JsKind.Array ? ElementOf(holder) : places.Unknown;
    }

    if (Binder.KeyOf(member) is not { } key)
      return places.Unknown;

    if (this.Names.ClassNamed(member.Object) is { } owner)
      return owner.Statics.TryGetValue(key, out var held) ? this.PlaceOf(places, held) : places.Unknown;

    if (this.Of(member.Object).Class is { } type) {
      if (type.Field(key) is { } field)
        return this.PlaceOf(places, field.Variable);

      if (type.Lineage.Select(each => each.OwnMember(MemberKind.Setter, key)).FirstOrDefault(setter => setter is not null) is { } setter
          && this.ModelOf(setter).Parameters.FirstOrDefault() is { } parameter)
        return this.PlaceOf(places, parameter);
    }

    return places.Unknown;
  }

  /// <summary>The class of places the value of an expression is in; visits what it holds on the way.</summary>
  private Cell FrozenValue(FrozenPlaces places, FunctionModel model, Node node) {
    if (places.Values.TryGetValue((model, node), out var known))
      return known;

    var cell = this.FrozenValueOf(places, model, node);
    places.Values[(model, node)] = cell;
    places.ByNode[node] = places.ByNode.TryGetValue(node, out var other) ? Union(other, cell) : cell;
    return cell;
  }

  private Cell FrozenValueOf(FrozenPlaces places, FunctionModel model, Node node) {
    switch (node) {
      case Identifier name:
        if (model.Bindings.GetValueOrDefault(name) is { } bound)
          return this.PlaceOf(places, bound);

        if (model.FunctionValues.TryGetValue(name, out var named))
          places.Escaping.Add(named);

        return name.Name is "undefined" or "NaN" or "Infinity" ? Fresh() : places.Unknown;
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
        foreach (var element in literal.Elements)
          if (element is SpreadElement spread)
            Union(ElementOf(made), ElementOf(this.FrozenValue(places, model, spread.Argument)));
          else if (element is not null)
            Union(ElementOf(made), this.FrozenValue(places, model, element));

        return made;
      case ObjectExpression literal:
        var type = this.Of(literal).Class;
        foreach (var property in literal.Properties)
          if (property is Property { Value: Expression value } entry) {
            var held = type is not null && !entry.Computed && entry.Key is Identifier { Name: var key } && type.Field(key) is { } field
              ? this.PlaceOf(places, field.Variable)
              : places.Unknown;
            Union(held, this.FrozenValue(places, model, value));
          } else if (property is SpreadElement spread) {
            Union(places.Unknown, this.FrozenValue(places, model, spread.Argument));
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
          Union(places.Unknown, this.FrozenValue(places, model, child));

        return places.Unknown;
    }
  }

  private Cell Read(FrozenPlaces places, FunctionModel model, MemberExpression member) {
    if (member.Computed || Binder.KeyOf(member) is not { } key || key == "length")
      return member.Computed ? this.Stored(places, model, member) : this.ReadObject(places, model, member);

    if (this.Names.ClassNamed(member.Object) is { } owner) {
      if (owner.Statics.TryGetValue(key, out var held))
        return this.PlaceOf(places, held);

      if (this.Names.StaticGetter(member) is { } getter)
        return this.PlaceOf(places, this.ModelOf(getter));

      if (owner.Member(MemberKind.Method, key, true) is { } method)
        places.Escaping.Add(method);

      return places.Unknown;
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

    return places.Unknown;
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
        Union(places.Unknown, ElementOf(this.FrozenValue(places, model, spread.Argument)));
        foreach (var parameter in callee.Parameters.Skip(index))
          Union(this.PlaceOf(places, parameter), places.Unknown);

        continue;
      }

      var value = this.FrozenValue(places, model, given[index]);
      var rest = declared.FindIndex(parameter => parameter is RestElement);
      if (rest >= 0 && index >= rest && callee.Parameters.ElementAtOrDefault(rest) is { } collected)
        Union(ElementOf(this.PlaceOf(places, collected)), value);
      else if (callee.Parameters.ElementAtOrDefault(index) is { } parameter)
        Union(this.PlaceOf(places, parameter), value);
      else
        Union(places.Unknown, value);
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
    var fresh = called.Problem is null && called.Candidate.Function is { } function && FreshFrom(function, called.Bindings);
    places.Fresh[called] = fresh;
    return fresh;
  }

  private static bool Made(Node? value) => value is ArrayExpression || value is NewExpression { Callee: Identifier { Name: "Array" } };

  private static bool FreshFrom(IFunction function, Dictionary<Node, object> bindings) {
    if (function.Body is not FunctionBody body)
      return Made(function.Body);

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
      if (Made(value))
        continue;

      if (value is not Identifier name || bindings.GetValueOrDefault(name) is not Variable { IsParameter: false } local)
        return false;

      held.Add(local);
    }

    // Every use of a returned local is one that keeps it nowhere, and none stands in a closure.
    bool Kept(Node node, Node? parent, bool inner) {
      if (node is Identifier use && bindings.GetValueOrDefault(use) is Variable variable && held.Contains(variable)) {
        var allowed = !inner && parent switch {
          VariableDeclarator declarator => declarator.Id == use && Made(declarator.Init),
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
    return held.All(local => FreshDeclared(body, local, bindings));
  }

  private static bool FreshDeclared(Node node, Variable local, Dictionary<Node, object> bindings)
    => node is VariableDeclarator { Id: Identifier id } declarator && bindings.GetValueOrDefault(id) == local && Made(declarator.Init)
      || node.ChildNodes.Any(child => child is not IFunction && FreshDeclared(child, local, bindings));

  private void Escaped(FrozenPlaces places, FunctionModel model, IEnumerable<Node> arguments) {
    foreach (var argument in arguments)
      Union(places.Unknown, this.FrozenValue(places, model, argument is SpreadElement spread ? spread.Argument : argument));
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
      }

      return held;
    }

    if (call.Callee is Super) {
      if (model.Candidate.Class?.Base?.Initial is { } initial)
        this.Passed(places, model, call.Arguments, this.ModelOf(initial));
      else
        this.Escaped(places, model, call.Arguments);

      return Fresh();
    }

    if (this.Names.Callee(call.Callee) is { } callee) {
      var called = this.ModelOf(callee);
      this.Passed(places, model, call.Arguments, called);
      // A function that makes a new Array on each call returns one no other call holds: a freeze of what one call returns is no freeze of
      // what the next returns, nor of the Array the function builds before it returns it.
      return this.ReturnsFresh(places, called) ? Fresh(ElementOf(this.PlaceOf(places, called))) : this.PlaceOf(places, called);
    }

    if (call.Callee is (ArrowFunctionExpression or FunctionExpression) && model.Nested.TryGetValue(call.Callee, out var inline)) {
      var run = this.ModelOf(inline);
      this.Passed(places, model, call.Arguments, run);
      return this.PlaceOf(places, run);
    }

    if (call.Callee is MemberExpression { Computed: false } invoked && Binder.KeyOf(invoked) is { } key) {
      var receiver = this.Of(invoked.Object);
      if (receiver.Class is { } type && this.Names.ClassNamed(invoked.Object) is null) {
        var holder = this.FrozenValue(places, model, invoked.Object);
        var methods = this.Classes.Values.Distinct().Where(other => other.Lineage.Contains(type) || type.Lineage.Contains(other))
          .Select(other => other.OwnMember(MemberKind.Method, key)).OfType<Candidate>().ToList();
        if (methods.Count == 0) {
          Union(places.Unknown, holder);
          this.Escaped(places, model, call.Arguments);
          return places.Unknown;
        }

        var result = Fresh();
        foreach (var method in methods) {
          var model2 = this.ModelOf(method);
          this.Passed(places, model, call.Arguments, model2);
          result = Union(result, this.PlaceOf(places, model2));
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
              Union(ElementOf(listed), this.FrozenValue(places, model, argument));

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

    Union(places.Unknown, this.FrozenValue(places, model, call.Callee));
    this.Escaped(places, model, call.Arguments);
    return places.Unknown;
  }

  private Cell ArrayMethod(FrozenPlaces places, FunctionModel model, CallExpression call, string key, Cell array) {
    var arguments = call.Arguments.Cast<Node>().ToList();
    switch (key) {
      case "push" or "unshift":
        foreach (var argument in arguments)
          Union(ElementOf(array), argument is SpreadElement spread ? ElementOf(this.FrozenValue(places, model, spread.Argument)) : this.FrozenValue(places, model, argument));

        return Fresh();
      case "splice":
        this.ReadOnly(places, model, arguments.Take(2));
        foreach (var inserted in arguments.Skip(2))
          Union(ElementOf(array), this.FrozenValue(places, model, inserted));

        return Fresh(ElementOf(array));
      case "fill":
        if (arguments.Count > 0)
          Union(ElementOf(array), this.FrozenValue(places, model, arguments[0]));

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
          Union(ElementOf(copy), ElementOf(ElementOf(array)));

        foreach (var argument in arguments) {
          var given = this.FrozenValue(places, model, argument);
          if (key is "concat" or "with") {
            Union(ElementOf(copy), given);
            if (key == "concat")
              Union(ElementOf(copy), ElementOf(given));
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
        Union(places.Unknown, array);
        this.Escaped(places, model, arguments);
        return places.Unknown;
    }
  }

  /// <summary>An Array method with a callback: the callback's parameters take the elements, the index and the Array itself.</summary>
  private Cell Iterated(FrozenPlaces places, FunctionModel model, List<Node> arguments, string key, Cell array) {
    if (key == "toSorted" && arguments.Count == 0)
      return Fresh(ElementOf(array));

    if (arguments.FirstOrDefault() is not (ArrowFunctionExpression or FunctionExpression) || !model.Nested.TryGetValue(arguments[0], out var candidate)) {
      Union(places.Unknown, array);
      this.Escaped(places, model, arguments);
      return places.Unknown;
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
        return Fresh();
      }

      if (this.Classes.ContainsKey(name) || _typedArrayNames.Contains(name)) {
        this.ReadOnly(places, model, creation.Arguments);
        return Fresh();
      }

      if (name == "Array") {
        var made = Fresh();
        if (creation.Arguments.Count == 1)
          this.ReadOnly(places, model, creation.Arguments);
        else
          foreach (var argument in creation.Arguments)
            Union(ElementOf(made), this.FrozenValue(places, model, argument));

        return made;
      }
    }

    Union(places.Unknown, this.FrozenValue(places, model, creation.Callee));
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
  private bool KnownUnfrozen(FrozenPlaces places, FunctionModel model, Node array, Node write, Cell root) {
    if (array is not Identifier name || model.Bindings.GetValueOrDefault(name) is not Variable { IsGlobal: false, IsParameter: false } variable || places.Reassigned.Contains(variable)
        || places.Parents.GetValueOrDefault(variable.Declaration) is not VariableDeclarator { Init: ArrayExpression or NewExpression })
      return false;

    foreach (var freeze in root.Freezes) {
      if (freeze.Arguments is not [Identifier frozen] || model.Bindings.GetValueOrDefault(frozen) != variable
          || places.Parents.GetValueOrDefault(freeze) is not ExpressionStatement statement || places.Parents.GetValueOrDefault(statement) is not { } block
          || Statements(block) is not { } statements)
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

      for (Node? at = block; at is not (null or IFunction); at = places.Parents.GetValueOrDefault(at))
        if (at is ForStatement or ForInStatement or ForOfStatement or WhileStatement or DoWhileStatement)
          return false;
    }

    return true;
  }

  private static IReadOnlyList<Node>? Statements(Node block) => block switch {
    BlockStatement statements => [.. statements.Body],
    SwitchCase branch => [.. branch.Consequent],
    Program program => [.. program.Body],
    _ => null
  };
}
