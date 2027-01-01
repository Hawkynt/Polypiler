using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>
/// Which properties a node of the file may write, directly or through what it runs (#2995): the keys it stores, steps or deletes,
/// and those of every function, constructor, field initializer, getter, setter or generator it may reach. Functions and members are
/// found by the names the file gives them, without regard to the object they are called on, and a call of a function value may reach
/// every function the file takes as a value - all of which only ever finds more writes than there are.
/// </summary>
internal sealed class FieldWrites {

  /// <summary>The globals of JavaScript's own library whose calls write no property of an object of the file.</summary>
  private static readonly HashSet<string> _pureGlobals = [
    "Math", "Number", "String", "BigInt", "Boolean", "Array", "JSON", "console", "Error", "TypeError", "RangeError", "Symbol", "Date",
    "parseInt", "parseFloat", "isNaN", "isFinite", "require", "Map", "Set", "ArrayBuffer", "DataView", "Uint8Array", "Int8Array", "Uint8ClampedArray",
    "Uint16Array", "Int16Array", "Uint32Array", "Int32Array", "Float32Array", "Float64Array", "BigUint64Array", "BigInt64Array"
  ];

  /// <summary>The functions of <c>Object</c> and <c>Reflect</c> that write a property of an object they are given.</summary>
  private static readonly HashSet<string> _writingStatics = ["assign", "defineProperty", "defineProperties", "setPrototypeOf", "set", "deleteProperty"];

  /// <summary>What a node does itself, and what it may run.</summary>
  private sealed class Effects {

    /// <summary>The keys it writes.</summary>
    public HashSet<string> Keys { get; } = [];

    /// <summary>Whether it may write a property of any key.</summary>
    public bool Any { get; set; }

    /// <summary>The functions it may call.</summary>
    public HashSet<Candidate> Calls { get; } = [];

    /// <summary>The classes it may make an object of.</summary>
    public HashSet<ClassModel> Creates { get; } = [];

    /// <summary>Whether it may call a function the file takes as a value.</summary>
    public bool CallsValues { get; set; }

    /// <summary>Whether any function of the file may run: at an <c>await</c>, a <c>yield</c> or a call of a computed member.</summary>
    public bool CallsAll { get; set; }

  }

  private readonly List<Candidate> _candidates;
  private readonly IReadOnlyCollection<ClassModel> _classes;
  private readonly ILookup<string, Candidate> _functions;
  private readonly ILookup<string, Candidate> _members;
  private readonly ILookup<string, Candidate> _getters;
  private readonly ILookup<string, Candidate> _setters;
  private readonly HashSet<Node> _collected;
  private readonly HashSet<string> _bound = [];
  private readonly HashSet<string> _looped = [];
  private readonly Dictionary<Candidate, Effects> _ofFunctions = [];
  private readonly Dictionary<ClassModel, Effects> _ofClasses = [];
  private readonly Dictionary<Node, (bool Any, HashSet<string> Keys)> _closed = [];
  private readonly Effects _ofValues = new();

  /// <summary>Reads the names a file gives its functions, and the functions it takes as values.</summary>
  /// <param name="program">The file.</param>
  /// <param name="candidates">Its functions and the members of its classes.</param>
  /// <param name="classes">Its classes.</param>
  public FieldWrites(Node program, List<Candidate> candidates, IReadOnlyCollection<ClassModel> classes) {
    this._candidates = candidates;
    this._classes = classes;
    this._functions = candidates.Where(candidate => candidate is { Member: MemberKind.None, IsProperty: false } or { Member: MemberKind.Constructor, Class: not null })
      .ToLookup(candidate => candidate.Member == MemberKind.None ? candidate.Name : candidate.Class!.Name);
    this._members = candidates.Where(candidate => candidate.Member == MemberKind.Method || candidate.IsProperty)
      .ToLookup(candidate => candidate.Member == MemberKind.Method ? candidate.Key! : candidate.Name);
    this._getters = candidates.Where(candidate => candidate.Member == MemberKind.Getter).ToLookup(candidate => candidate.Key!);
    this._setters = candidates.Where(candidate => candidate.Member == MemberKind.Setter).ToLookup(candidate => candidate.Key!);
    this._collected = [.. candidates.Select(candidate => (Node)candidate.Function)];
    this.Names(program);
    this.Values(program, null);
  }

  /// <summary>Whether a node may write a property of a key, on whatever object.</summary>
  /// <param name="node">The node.</param>
  /// <param name="key">The key.</param>
  /// <param name="owner">The class of the member the node stands in, whose base class its <c>super(...)</c> makes.</param>
  public bool MayWrite(Node node, string key, ClassModel? owner) {
    if (!this._closed.TryGetValue(node, out var written)) {
      var effects = new Effects();
      this.Walk(node, null, owner, false, effects);
      this._closed[node] = written = this.Close(effects);
    }

    return written.Any || written.Keys.Contains(key);
  }

  /// <summary>The keys written by what runs, and by everything that may run from there.</summary>
  private (bool Any, HashSet<string> Keys) Close(Effects start) {
    var seen = new HashSet<Effects>();
    var pending = new Stack<Effects>([start]);
    var keys = new HashSet<string>();
    while (pending.TryPop(out var effects)) {
      if (!seen.Add(effects))
        continue;

      if (effects.Any)
        return (true, keys);

      keys.UnionWith(effects.Keys);
      foreach (var called in effects.CallsAll ? this._candidates : (IEnumerable<Candidate>)effects.Calls)
        pending.Push(this.Of(called));
      foreach (var created in effects.Creates)
        pending.Push(this.Of(created));
      if (effects.CallsValues || effects.CallsAll)
        pending.Push(this._ofValues);
    }

    return (false, keys);
  }

  /// <summary>The effects of a call of a function, which may be given any object as <c>this</c>.</summary>
  private Effects Of(Candidate candidate) {
    if (!this._ofFunctions.TryGetValue(candidate, out var effects)) {
      this._ofFunctions[candidate] = effects = new();
      this.Walk((Node)candidate.Function, null, candidate.Class, false, effects);
    }

    return effects;
  }

  /// <summary>
  /// The effects of making an object of a class: its field initializers and its constructor, or the base class where it has none. A
  /// store into <c>this</c> there writes the new object, which nothing else holds yet.
  /// </summary>
  private Effects Of(ClassModel created) {
    if (!this._ofClasses.TryGetValue(created, out var effects)) {
      this._ofClasses[created] = effects = new();
      foreach (var field in created.Fields)
        if (field.Initializer is { } initializer)
          this.Walk(initializer, null, created, true, effects);

      if (created.Constructor is { } constructor)
        this.Walk((Node)constructor.Function, null, created, true, effects);
      else if (created.Base is { } basis)
        effects.Creates.Add(basis);
    }

    return effects;
  }

  /// <summary>Adds what a node does and may run.</summary>
  /// <param name="node">The node.</param>
  /// <param name="parent">The node it stands in, or <see langword="null"/>.</param>
  /// <param name="owner">The class whose member it stands in.</param>
  /// <param name="isNew">Whether <c>this</c> is an object being made.</param>
  /// <param name="effects">What to add to.</param>
  private void Walk(Node node, Node? parent, ClassModel? owner, bool isNew, Effects effects) {
    switch (node) {
      case AssignmentExpression store:
        this.Store(store.Left, isNew, effects);
        break;
      case UpdateExpression step:
        this.Store(step.Argument, isNew, effects);
        break;
      case UnaryExpression { Operator: Operator.Delete } removed:
        this.Store(removed.Argument, false, effects);
        break;
      case ForInStatement each:
        this.Store(each.Left, isNew, effects);
        break;
      case ForOfStatement each:
        // The body of a generator runs where it is iterated, not where it is called.
        this.Store(each.Left, isNew, effects);
        effects.CallsAll |= each.Await;
        effects.Calls.UnionWith(this._candidates.Where(candidate => candidate.Function.Generator));
        break;
      case CallExpression { Callee: Super }:
        if (owner?.Base is { } basis)
          effects.Creates.Add(basis);
        else
          effects.CallsAll = true;
        break;
      case CallExpression call:
        this.Call(call.Callee, effects);
        break;
      case NewExpression creation:
        this.Create(creation.Callee, effects);
        break;
      // At an await or a yield any other code may run.
      case AwaitExpression or YieldExpression:
        effects.CallsAll = true;
        break;
      case MemberExpression { Computed: false } read when Binder.KeyOf(read) is { } key:
        effects.Calls.UnionWith(this._getters[key]);
        break;
    }

    effects.Calls.UnionWith(this.Taken(node, parent));
    foreach (var child in node.ChildNodes)
      this.Walk(child, node, owner, isNew && child is not (FunctionExpression or FunctionDeclaration), effects);
  }

  /// <summary>Adds the properties a target of a store writes, those inside a pattern included, and the setters it may run.</summary>
  private void Store(Node target, bool isNew, Effects effects) {
    if (target is not MemberExpression member) {
      if (target is not Identifier)
        foreach (var part in target.ChildNodes)
          this.Store(part, isNew, effects);
      return;
    }

    var key = member.Computed ? (member.Property as StringLiteral)?.Value : Binder.KeyOf(member);
    if (key is not null)
      effects.Calls.UnionWith(this._setters[key]);
    if (isNew && member.Object is ThisExpression)
      return;

    if (key is not null)
      effects.Keys.Add(key);
    else
      // A computed key is an index, but for one of this and one a loop goes over, as that of a copy by Object.keys.
      effects.Any |= member.Object is ThisExpression || member.Property is Identifier { Name: var name } && this._looped.Contains(name);
  }

  /// <summary>Adds what a call of a callee may run.</summary>
  private void Call(Expression callee, Effects effects) {
    switch (callee) {
      case Identifier { Name: var name }:
        effects.Calls.UnionWith(this._functions[name]);
        effects.CallsValues |= this._bound.Contains(name) || !this._functions.Contains(name) && !_pureGlobals.Contains(name);
        break;
      case MemberExpression { Computed: false, Object: Identifier { Name: "Object" or "Reflect" }, Property: Identifier { Name: var function } } when _writingStatics.Contains(function):
        effects.Any = true;
        break;
      case MemberExpression member when Binder.KeyOf(member) is { } key:
        // A method of JavaScript's own library may call a function it is given, and a field or a property may hold one.
        effects.Calls.UnionWith(this._members[key]);
        effects.CallsValues = true;
        break;
      case MemberExpression:
        effects.CallsAll = true;
        break;
      default:
        effects.CallsValues = true;
        break;
    }
  }

  /// <summary>Adds what <c>new</c> of a callee may run.</summary>
  private void Create(Expression callee, Effects effects) {
    var name = callee switch {
      Identifier identifier => identifier.Name,
      MemberExpression member => Binder.KeyOf(member),
      _ => null
    };
    var named = this._classes.Where(owner => owner.Name == name || owner.Path is { } path && path.EndsWith("." + name, System.StringComparison.Ordinal)).ToList();
    effects.Creates.UnionWith(named);
    effects.CallsAll |= name is null || this._bound.Contains(name) || named.Count == 0 && !_pureGlobals.Contains(name);
  }

  /// <summary>The functions of the file a node takes as a value, for whoever is given it to call: a name or a member that is no callee.</summary>
  private IEnumerable<Candidate> Taken(Node node, Node? parent) => node switch {
    _ when parent is CallExpression call && call.Callee == node || parent is NewExpression creation && creation.Callee == node => [],
    Identifier { Name: var name } when !Declares(node, parent) => this._functions[name],
    MemberExpression member when Binder.KeyOf(member) is { } key => this._members[key],
    _ => []
  };

  /// <summary>Whether an identifier is the name of a function or a class, or a key, rather than a reference; <c>extends</c> takes no function either.</summary>
  private static bool Declares(Node node, Node? parent) => parent switch {
    MemberExpression { Computed: false } member => member.Property == node,
    IFunction function => function.Id == node,
    IClass => true,
    Property { Computed: false, Shorthand: false } property => property.Key == node,
    MethodDefinition { Computed: false } method => method.Key == node,
    PropertyDefinition { Computed: false } field => field.Key == node,
    _ => false
  };

  /// <summary>
  /// Collects the names a parameter, a variable or a nested function has, which may hide a function of the file, and those a loop
  /// gives the keys it goes over.
  /// </summary>
  private void Names(Node node) {
    switch (node) {
      case IFunction function:
        foreach (var parameter in function.Params)
          Bind(parameter, this._bound);
        if (function.Id is { } id && !this._collected.Contains(node))
          this._bound.Add(id.Name);
        break;
      case VariableDeclarator declarator when declarator.Init is null || !this._collected.Contains(declarator.Init):
        Bind(declarator.Id, this._bound);
        break;
      case ForInStatement each:
        Bind(each.Left, this._looped);
        break;
      case ForOfStatement each:
        Bind(each.Left, this._looped);
        break;
    }

    foreach (var child in node.ChildNodes)
      this.Names(child);
  }

  /// <summary>Adds every name inside a pattern or a declaration.</summary>
  private static void Bind(Node node, HashSet<string> names) {
    if (node is Identifier { Name: var name })
      names.Add(name);
    foreach (var child in node.ChildNodes)
      Bind(child, names);
  }

  /// <summary>Collects what a call of a function value may run: every function no name of the file calls, and those it takes as values.</summary>
  private void Values(Node node, Node? parent) {
    this._ofValues.Calls.UnionWith(this.Taken(node, parent));
    if (node is IFunction && !this._collected.Contains(node))
      this.Walk(node, null, null, false, this._ofValues);
    else
      foreach (var child in node.ChildNodes)
        this.Values(child, node);
  }

}
