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
/// functions and members (<see cref="FieldWrites"/>); the test itself may not write it either.
/// </summary>
internal sealed partial class TypeInference {

  private readonly Dictionary<FunctionModel, Dictionary<Node, (bool Null, bool Undefined)>> _presentReads = [];
  private FieldWrites? _writes;
  private bool _awaitsPresent;
  private bool _presentSettled;

  /// <summary>
  /// The type a read of a field has where a test proved it present (#2995): the field's type without the absent values the test
  /// excludes; <see langword="null"/> where no test proved the read, or the test leaves an absent value the field may hold.
  /// </summary>
  internal JsType? PresentRead(FunctionModel model, Node member, JsType field) {
    if (!field.IsAbsent || !this.PresentReads(model).TryGetValue(member, out var excluded))
      return null;

    if (field.MayBeNull && !excluded.Null || field.MayBeUndefined && !excluded.Undefined)
      return null;

    if (field.Kind != JsKind.Null)
      return field.Present;

    // Only an absent value is known to reach the field so far: nothing is known of the value the test proves, until all is.
    this._awaitsPresent = true;
    return this._presentSettled ? null : JsType.Unknown;
  }

  /// <summary>
  /// Once the types are settled, a read behind a test of a field only absent values reach is the field as it is, for the flows to run
  /// over once more; whether there may be such a read.
  /// </summary>
  private bool SettlePresentReads() {
    if (this._presentSettled || !this._awaitsPresent)
      return false;

    this._known.Clear();
    return this._presentSettled = true;
  }

  /// <summary>Whether a read of a field of <c>this</c> is one a test proved present, in the function whose expressions are typed (#2995).</summary>
  public bool IsPresentRead(MemberExpression member) => this._scope is { } model && this.PresentReads(model).ContainsKey(member) && !this.Of(member).IsAbsent;

  private Dictionary<Node, (bool Null, bool Undefined)> PresentReads(FunctionModel model) {
    if (this._presentReads.TryGetValue(model, out var known))
      return known;

    var reads = new Dictionary<Node, (bool Null, bool Undefined)>();
    this._presentReads[model] = reads;
    if (model.Candidate.Function.Body is Node body)
      this.Guards(body, model.Candidate.Class, reads);
    return reads;
  }

  /// <summary>Finds the guards of every statement list inside a node, nested functions left out, and the reads behind them.</summary>
  private void Guards(Node node, ClassModel? owner, Dictionary<Node, (bool Null, bool Undefined)> reads) {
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
          if (!this.MayWrite(guard.Test, key, owner) && !rest.Exists(statement => this.MayWrite(statement, key, owner)))
            foreach (var statement in rest)
              foreach (var read in Reads(statement, key))
                Add(reads, read, excluded);
      }

    // Inside a branch, or the right operand of &&, that runs only where a test proved the fields present.
    var (test, scope) = node switch {
      IfStatement choice => (choice.Test, (Node)choice.Consequent),
      LogicalExpression { Operator: Operator.LogicalAnd } both => (both.Left, both.Right),
      ConditionalExpression choice => (choice.Test, choice.Consequent),
      _ => (null, node)
    };
    foreach (var (key, excluded) in test is null ? [] : Proved(test))
      if (!this.MayWrite(test!, key, owner) && !this.MayWrite(scope, key, owner))
        foreach (var read in Reads(scope, key))
          Add(reads, read, excluded);

    foreach (var child in node.ChildNodes)
      if (child is not IFunction)
        this.Guards(child, owner, reads);
  }

  /// <summary>Whether a node of a function of the file may write a field of a key.</summary>
  private bool MayWrite(Node node, string key, ClassModel? owner)
    => (this._writes ??= new(this._program!, candidates, [.. this.Classes.Values])).MayWrite(node, key, owner);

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

}
