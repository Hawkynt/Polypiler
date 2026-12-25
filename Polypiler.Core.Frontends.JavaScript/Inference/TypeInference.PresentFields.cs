using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>
/// Fields a test proved present (#2995). Behind <c>if (!this.f) throw ...;</c>, <c>if (this.f === null) return ...;</c>,
/// <c>if (this.f == null) ...</c> or an <c>||</c> of such tests, whose branch never reaches its end, a read of <c>this.f</c> in the
/// rest of the statement list reads what the test left: no <c>null</c>, and no <c>undefined</c> where the test excludes it; so does a
/// read in the branch of <c>if (this.f &amp;&amp; ...)</c> or <c>this.f !== null</c>, the right operand of <c>&amp;&amp;</c> or the first arm of <c>?:</c>. That
/// holds only while nothing in the rest can write the field: no store, step or <c>delete</c> of a property of its key, no store of
/// a computed key of <c>this</c>, and no call, <c>new</c>, getter or setter that may reach one, by the names the file gives its
/// functions and members. A call of a function value may reach any function the file takes as a value.
/// </summary>
internal sealed partial class TypeInference {

  private readonly Dictionary<FunctionModel, Dictionary<Node, (bool Null, bool Undefined)>> _presentReads = [];
  private readonly Dictionary<(Candidate, string), bool> _mayWrite = [];
  private readonly Dictionary<string, bool> _valueWrites = [];

  /// <summary>The globals of JavaScript's own library whose calls write no property of an object of the file.</summary>
  private static readonly HashSet<string> _pureGlobals = [
    "Math", "Number", "String", "BigInt", "Boolean", "Array", "JSON", "console", "Error", "TypeError", "RangeError", "Symbol", "Date",
    "parseInt", "parseFloat", "isNaN", "isFinite", "require", "Map", "Set", "ArrayBuffer", "DataView", "Uint8Array", "Int8Array", "Uint8ClampedArray",
    "Uint16Array", "Int16Array", "Uint32Array", "Int32Array", "Float32Array", "Float64Array", "BigUint64Array", "BigInt64Array"
  ];

  /// <summary>The functions of <c>Object</c> and <c>Reflect</c> that write a property of an object they are given.</summary>
  private static readonly HashSet<string> _writingStatics = ["assign", "defineProperty", "defineProperties", "setPrototypeOf", "set", "deleteProperty"];

  /// <summary>
  /// The type a read of a field has where a test proved it present (#2995): the field's type without the absent values the test
  /// excludes; <see langword="null"/> where no test proved the read, or the test leaves an absent value the field may hold.
  /// </summary>
  internal JsType? PresentRead(FunctionModel model, Node member, JsType field) {
    if (!field.IsAbsent || !this.PresentReads(model).TryGetValue(member, out var excluded))
      return null;

    return (!field.MayBeNull || excluded.Null) && (!field.MayBeUndefined || excluded.Undefined) ? field.Present : null;
  }

  /// <summary>Whether a read of a field of <c>this</c> is one a test proved present, in the function whose expressions are typed (#2995).</summary>
  public bool IsPresentRead(MemberExpression member) => this._scope is { } model && this.PresentReads(model).ContainsKey(member) && !this.Of(member).IsAbsent;

  private Dictionary<Node, (bool Null, bool Undefined)> PresentReads(FunctionModel model) {
    if (this._presentReads.TryGetValue(model, out var known))
      return known;

    var reads = new Dictionary<Node, (bool Null, bool Undefined)>();
    this._presentReads[model] = reads;
    if (model.Candidate.Function.Body is Node body)
      this.Guards(body, reads);
    return reads;
  }

  /// <summary>Finds the guards of every statement list inside a node, nested functions left out, and the reads behind them.</summary>
  private void Guards(Node node, Dictionary<Node, (bool Null, bool Undefined)> reads) {
    IReadOnlyList<Statement>? list = node switch {
      BlockStatement block => block.Body,
      SwitchCase choice => choice.Consequent,
      _ => null
    };
    if (list is not null)
      for (var index = 0; index < list.Count; ++index) {
        if (list[index] is not IfStatement { Alternate: null } guard || Completes.MayComplete([guard.Consequent]))
          continue;

        var rest = list.Skip(index + 1).ToList();
        foreach (var (key, excluded) in Tested(guard.Test))
          if (!rest.Exists(statement => this.MayWrite(statement, key, null)))
            foreach (var statement in rest)
              foreach (var read in Reads(statement, key))
                Add(reads, read, excluded);
      }

    // Inside a branch, or the right operand of &&, that runs only where a test proved the fields present.
    var (proved, scope) = node switch {
      IfStatement choice => (Proved(choice.Test), (Node)choice.Consequent),
      LogicalExpression { Operator: Operator.LogicalAnd } both => (Proved(both.Left), both.Right),
      ConditionalExpression choice => (Proved(choice.Test), choice.Consequent),
      _ => ([], node)
    };
    foreach (var (key, excluded) in proved)
      if (!this.MayWrite(scope, key, null))
        foreach (var read in Reads(scope, key))
          Add(reads, read, excluded);

    foreach (var child in node.ChildNodes)
      if (child is not IFunction)
        this.Guards(child, reads);
  }

  private static void Add(Dictionary<Node, (bool Null, bool Undefined)> reads, Node read, (bool Null, bool Undefined) excluded)
    => reads[read] = reads.TryGetValue(read, out var before) ? (before.Null || excluded.Null, before.Undefined || excluded.Undefined) : excluded;

  /// <summary>The keys of <c>this</c> a test proves present where it is true, with the absent values it excludes.</summary>
  private static IEnumerable<(string Key, (bool Null, bool Undefined) Excluded)> Proved(Expression test) {
    switch (test) {
      case LogicalExpression { Operator: Operator.LogicalAnd } both:
        return Proved(both.Left).Concat(Proved(both.Right));
      case UnaryExpression { Operator: Operator.LogicalNot, Argument: var negated }:
        return Tested(negated);
      case var read when OwnKey(read) is { } key:
        return [(key, (true, true))];
      case BinaryExpression { Operator: Operator.StrictInequality or Operator.Inequality } compared
          when (OwnKey(compared.Left) ?? OwnKey(compared.Right)) is { } key && Absent(OwnKey(compared.Left) is null ? compared.Left : compared.Right) is { } absent:
        return [(key, compared.Operator == Operator.Inequality ? (true, true) : absent)];
      default:
        return [];
    }
  }

  /// <summary>The keys of <c>this</c> a test proves present where it is false, with the absent values it excludes.</summary>
  private static IEnumerable<(string Key, (bool Null, bool Undefined) Excluded)> Tested(Expression test) {
    switch (test) {
      case LogicalExpression { Operator: Operator.LogicalOr } either:
        return Tested(either.Left).Concat(Tested(either.Right));
      case UnaryExpression { Operator: Operator.LogicalNot, Argument: var negated }:
        return Proved(negated);
      case BinaryExpression { Operator: Operator.StrictEquality or Operator.Equality } compared
          when (OwnKey(compared.Left) ?? OwnKey(compared.Right)) is { } key && Absent(OwnKey(compared.Left) is null ? compared.Left : compared.Right) is { } absent:
        return [(key, compared.Operator == Operator.Equality ? (true, true) : absent)];
      default:
        return [];
    }
  }

  /// <summary>Which absent value an operand spells: <c>null</c>, or the global <c>undefined</c> or <c>void 0</c>.</summary>
  private static (bool Null, bool Undefined)? Absent(Expression operand) => operand switch {
    NullLiteral => (true, false),
    Identifier { Name: "undefined" } => (false, true),
    UnaryExpression { Operator: Operator.Void, Argument: Literal } => (false, true),
    _ => null
  };

  /// <summary>The key of a plain property of <c>this</c>, or <see langword="null"/>.</summary>
  private static string? OwnKey(Node node) => node is MemberExpression { Object: ThisExpression, Computed: false } member ? Binder.KeyOf(member) : null;

  /// <summary>The reads of <c>this.key</c> inside a node, nested functions left out; the target of a store is no read.</summary>
  private static IEnumerable<Node> Reads(Node node, string key) {
    if (node is IFunction)
      yield break;

    if (OwnKey(node) == key)
      yield return node;

    foreach (var child in node.ChildNodes)
      foreach (var read in Reads(child, key))
        yield return read;
  }

  /// <summary>
  /// Whether a node may write a property of a key: a store, step or <c>delete</c> of one, a store of a computed key of <c>this</c>, a
  /// writing function of <c>Object</c> or <c>Reflect</c>, or a call, <c>new</c>, getter or setter that may reach one. In a constructor,
  /// a store into <c>this</c> writes the new object, which nothing else holds yet.
  /// </summary>
  private bool MayWrite(Node node, string key, Candidate? constructor) {
    switch (node) {
      case AssignmentExpression { Left: MemberExpression target } store when this.Writes(target, key, constructor) || this.Accessor(MemberKind.Setter, target, key):
        return true;
      case UpdateExpression { Argument: MemberExpression target } when this.Writes(target, key, constructor):
        return true;
      case UnaryExpression { Operator: Operator.Delete, Argument: MemberExpression target } when this.Writes(target, key, null):
        return true;
      // super(...) of a constructor runs the constructor of the base class on the new object.
      case CallExpression { Callee: Super } when constructor?.Class is { } own:
        return own.Base is not { } basis ? this.ValueMayWrite(key)
          : candidates.Where(candidate => candidate.Member == MemberKind.Constructor && candidate.Class == basis).Any(candidate => this.MayWrite(candidate, key));
      case CallExpression call when this.CallMayWrite(call.Callee, key):
        return true;
      case NewExpression creation when this.CallMayWrite(creation.Callee, key, true):
        return true;
      case MemberExpression read when this.Accessor(MemberKind.Getter, read, key):
        return true;
      // At an await or a yield any other code may run, and write the field.
      case AwaitExpression or YieldExpression when candidates.Exists(candidate => this.MayWrite(candidate, key)):
        return true;
    }

    return node.ChildNodes.Any(child => this.MayWrite(child, key, constructor));
  }

  /// <summary>Whether the target of a store or a step is a property of the key, or a computed key of <c>this</c> outside a constructor.</summary>
  private bool Writes(MemberExpression target, string key, Candidate? constructor)
    => (target.Computed ? target.Object is ThisExpression : Binder.KeyOf(target) == key) && !(constructor is not null && target.Object is ThisExpression);

  /// <summary>Whether a property access may run a getter or a setter of the file, by its key, that may write the key.</summary>
  private bool Accessor(MemberKind kind, MemberExpression member, string key)
    => !member.Computed && Binder.KeyOf(member) is { } name && candidates.Any(candidate => candidate.Member == kind && candidate.Key == name && this.MayWrite(candidate, key));

  /// <summary>Whether a call of a callee may reach a write of the key.</summary>
  private bool CallMayWrite(Expression callee, string key, bool creates = false) {
    switch (callee) {
      case Identifier { Name: var name }:
        var named = candidates.Where(candidate => creates ? candidate.Member == MemberKind.Constructor && candidate.Class?.Name == name : candidate.Member == MemberKind.None && candidate.Name == name).ToList();
        if (named.Count > 0)
          return named.Exists(candidate => this.MayWrite(candidate, key));

        return !_pureGlobals.Contains(name) && !(creates && candidates.Exists(candidate => candidate.Class?.Name == name)) && this.ValueMayWrite(key);
      case MemberExpression { Computed: false, Object: Identifier { Name: "Object" or "Reflect" }, Property: Identifier { Name: var function } }:
        return _writingStatics.Contains(function);
      case MemberExpression { Computed: false, Object: Identifier { Name: var global } } when _pureGlobals.Contains(global):
        return false;
      case MemberExpression { Computed: false, Property: Identifier { Name: var method } }:
        var members = candidates.Where(candidate => candidate.Member is MemberKind.Method or MemberKind.None && (candidate.Key == method || candidate.IsProperty && candidate.Name == method)).ToList();
        if (members.Count > 0)
          return members.Exists(candidate => this.MayWrite(candidate, key));

        // A field that holds a function may hold any of them; a method of JavaScript's own library writes no field of the file.
        return candidates.Exists(candidate => candidate.Class?.Field(method) is not null) && this.ValueMayWrite(key);
      default:
        return this.ValueMayWrite(key);
    }
  }

  /// <summary>Whether a function of the file may write a property of the key, directly or through what it calls.</summary>
  private bool MayWrite(Candidate candidate, string key) {
    if (this._mayWrite.TryGetValue((candidate, key), out var known))
      return known;

    // A function that calls itself, directly or around, writes what its body writes.
    this._mayWrite[(candidate, key)] = false;
    var writes = candidate.Function.Body is Node body && this.MayWrite(body, key, candidate.Member == MemberKind.Constructor ? candidate : null);
    this._mayWrite[(candidate, key)] = writes;
    return writes;
  }

  /// <summary>
  /// Whether a function the file takes as a value may write a property of the key, for a call of a function value the file cannot
  /// name: a function or arrow expression, a function of the file named other than as a callee, or a method read other than as one.
  /// </summary>
  private bool ValueMayWrite(string key) {
    if (this._valueWrites.TryGetValue(key, out var known))
      return known;

    // Asked again while it is being found, by a call of a function value inside one: the answer so far.
    this._valueWrites[key] = false;
    var values = this._values ??= this.Values();
    return this._valueWrites[key] = values.Expressions.Exists(function => function.Body is Node body && this.MayWrite(body, key, null))
      || candidates.Exists(candidate => (candidate.Member == MemberKind.None && values.Names.Contains(candidate.Name)
        || candidate.Member == MemberKind.Method && values.Keys.Contains(candidate.Key)) && this.MayWrite(candidate, key));
  }

  private (List<IFunction> Expressions, HashSet<string> Names, HashSet<string> Keys)? _values;

  /// <summary>The functions the file takes as values: function and arrow expressions, names and method keys read other than as callees.</summary>
  private (List<IFunction> Expressions, HashSet<string> Names, HashSet<string> Keys) Values() {
    var found = (Expressions: new List<IFunction>(), Names: new HashSet<string>(), Keys: new HashSet<string>());
    var seen = new HashSet<Node>();
    void Visit(Node node, Node? parent) {
      if (!seen.Add(node))
        return;

      switch (node) {
        case ArrowFunctionExpression or FunctionExpression:
          found.Expressions.Add((IFunction)node);
          break;
        case Identifier { Name: var name } when parent switch { CallExpression call => call.Callee != node, NewExpression creation => creation.Callee != node, _ => true }:
          found.Names.Add(name);
          break;
        case MemberExpression { Computed: false } member when (parent is not CallExpression call || call.Callee != node) && Binder.KeyOf(member) is { } key:
          found.Keys.Add(key);
          break;
      }

      foreach (var child in node.ChildNodes)
        Visit(child, node);
    }

    foreach (var candidate in candidates)
      if (candidate.Function.Body is Node body)
        Visit(body, (Node)candidate.Function);
    return found;
  }
}
