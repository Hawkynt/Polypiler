using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The fields of both Arrays and typed arrays that <c>Array.isArray</c> tells apart (#2792), as the Cipher framework's
/// <c>_processTestVector</c> asks of <c>TestCase.input</c>, which the vectors fill with Arrays and typed arrays alike. Such a
/// field holds a list as any field of both does (#2688), and beside it a field of its own, <c>F$isArray</c>, that says which
/// kind was stored: <c>Array.isArray(o.F)</c> reads it.
/// <para>
/// Every store sets it: a store of a value of one kind sets that kind, a store of such a field's value copies its kind. A
/// constructor that stores a parameter into the field unconditionally, <c>this.input = input</c>, is given the kind by every
/// <c>new</c> of its class, after the object is made, from the argument it passes; so is a literal of a class made for its keys
/// (#1388). A field that no <c>Array.isArray</c> asks of is joined into a list as before: nothing sees which kind it was.
/// </para>
/// </summary>
internal sealed class KindTags {

  private readonly HashSet<ClassField> _fields = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<Candidate, Dictionary<ClassField, int>> _sources = [];
  private readonly HashSet<Node> _given = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// The calls of a base class's constructor that pass a value other than a parameter where the base class stores a parameter
  /// into a tagged field: no <c>new</c> gives that kind, so they are refused by name.
  /// </summary>
  public List<(Node Node, string What)> Refused { get; } = [];

  /// <summary>Whether a field carries the kind of its value.</summary>
  public bool IsTagged(ClassField field) => this._fields.Contains(field);

  /// <summary>Whether a store is the one of a constructor whose kind every <c>new</c> gives, so that the store itself sets none.</summary>
  public bool IsGiven(Node store) => this._given.Contains(store);

  /// <summary>
  /// The tagged fields a constructor stores a parameter into unconditionally, with the index of the parameter; through the
  /// constructors of its base classes it calls with its own parameters as well.
  /// </summary>
  public IReadOnlyDictionary<ClassField, int> SourcesOf(Candidate? constructor)
    => constructor is not null && this._sources.TryGetValue(constructor, out var sources) ? sources : new Dictionary<ClassField, int>();

  /// <summary>The field a member expression reads, or <see langword="null"/>; the scope of the expression is entered.</summary>
  public static ClassField? FieldOf(TypeInference inference, Node node)
    => node is MemberExpression { Computed: false } member && Binder.KeyOf(member) is { } key ? inference.Of(member.Object).Class?.Field(key) : null;

  /// <summary>Finds the fields that carry the kind of their value, and the constructors that take it from their parameters.</summary>
  public void Mark(IReadOnlyList<FunctionModel> models, TypeInference inference) {
    var sites = models.SelectMany(model => Nodes(model.Candidate.Function.Body).Select(node => (Model: model, Node: node))).ToList();
    foreach (var (model, node) in sites)
      if (node is CallExpression { Callee: MemberExpression { Computed: false, Object: Identifier { Name: "Array" } holder, Property: Identifier { Name: "isArray" } }, Arguments: [var tested] }
          && !model.Bindings.ContainsKey(holder)) {
        inference.Enter(model);
        if (inference.Of(tested).IsMixed && FieldOf(inference, tested) is { } field)
          this._fields.Add(field);
      }

    if (this._fields.Count == 0)
      return;

    // A field whose value is stored into a tagged one carries its kind as well.
    for (var changed = true; changed;) {
      changed = false;
      foreach (var constructor in models.Where(model => model.Candidate.Member == MemberKind.Constructor))
        this._sources[constructor.Candidate] = this.Sources(constructor, inference, models);

      foreach (var (model, value, field) in this.Stores(sites, inference))
        if (this._fields.Contains(field)) {
          inference.Enter(model);
          if (inference.Of(value).IsMixed && FieldOf(inference, value) is { } source)
            changed |= this._fields.Add(source);
        }
    }
  }

  /// <summary>Every value stored into a field: by an assignment, a literal of a class made for its keys or a <c>new</c>.</summary>
  private IEnumerable<(FunctionModel Model, Node Value, ClassField Field)> Stores(List<(FunctionModel Model, Node Node)> sites, TypeInference inference) {
    foreach (var (model, node) in sites) {
      inference.Enter(model);
      switch (node) {
        case AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression target } store when FieldOf(inference, target) is { } field:
          yield return (model, store.Right, field);
          break;
        case ObjectExpression literal when inference.Of(literal) is { Kind: JsKind.Object, Class: { RecordKeys: not null } made }:
          foreach (var (key, value) in literal.Properties.Select(TypeInference.Plain).OfType<(string Key, Node Value)>())
            if (made.Field(key) is { } stored)
              yield return (model, value, stored);
          break;
        case NewExpression creation when inference.Names.ClassNamed(creation.Callee) is { } created:
          foreach (var (field, index) in this.SourcesOf(created.Initial))
            if (index < creation.Arguments.Count)
              yield return (model, creation.Arguments[index], field);
          break;
      }
    }
  }

  /// <summary>The tagged fields a constructor stores a parameter it never assigns into, as a statement of its body.</summary>
  private Dictionary<ClassField, int> Sources(FunctionModel constructor, TypeInference inference, IReadOnlyList<FunctionModel> models) {
    var sources = new Dictionary<ClassField, int>(ReferenceEqualityComparer.Instance);
    if (constructor.Candidate.Function.Body is not FunctionBody body)
      return sources;

    int? Parameter(Node value) => value is Identifier name && constructor.Bindings.GetValueOrDefault(name) is Variable { IsParameter: true } parameter
      && !constructor.Flows.Any(flow => flow.Target == parameter && flow.Kind is FlowKind.Assign or FlowKind.Compound or FlowKind.Step)
      ? constructor.Parameters.IndexOf(parameter) : null;

    foreach (var statement in body.Body) {
      inference.Enter(constructor);
      switch (statement) {
        case ExpressionStatement { Expression: AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression { Object: ThisExpression } target } store }
            when FieldOf(inference, target) is { } field && this._fields.Contains(field) && Parameter(store.Right) is { } index:
          sources[field] = index;
          this._given.Add(store);
          break;
        case ExpressionStatement { Expression: CallExpression { Callee: Super } call } when constructor.Candidate.Class?.Base?.Initial is { } inherited:
          var known = this._sources.GetValueOrDefault(inherited) ?? (models.FirstOrDefault(model => model.Candidate == inherited) is { } model ? this.Sources(model, inference, models) : []);
          foreach (var (field, at) in known)
            if (at < call.Arguments.Count && Parameter(call.Arguments[at]) is { } index)
              sources[field] = index;
            else if (!this.Refused.Exists(refused => refused.Node == call))
              this.Refused.Add((call, $"a call of the constructor of the base class that passes {field.Key}, which Array.isArray tests, other than a parameter"));
          break;
      }
    }

    return sources;
  }

  /// <summary>The nodes of a function body, without those of the functions it declares, which are functions of their own.</summary>
  private static IEnumerable<Node> Nodes(Node? root) {
    if (root is null)
      yield break;

    var pending = new Stack<Node>();
    pending.Push(root);
    while (pending.Count > 0) {
      var node = pending.Pop();
      yield return node;
      foreach (var child in node.ChildNodes)
        if (child is not IFunction)
          pending.Push(child);
    }
  }

}
