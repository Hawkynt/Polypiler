using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

internal sealed partial class TypeInference {

  /// <summary>The methods of an Array that write nothing of it: what they return is new, or no array.</summary>
  private static readonly HashSet<string> UnwrittenMethods = ["slice", "concat", "indexOf", "lastIndexOf", "includes", "join", "at", "toString"];

  private readonly Dictionary<FunctionModel, Dictionary<Node, Node>> _parents = [];

  private readonly HashSet<(Variable, int)> _rowsChecked = [];

  private readonly Dictionary<(Variable, int), bool> _rowsRead = [];

  /// <summary>
  /// Whether the function reads a parameter and the rows it holds only (#2759): every use of it is a read of an element or of its
  /// length that nothing writes, and so is every use of each row it takes - the copy of a parameter of arrays as one of lists, or
  /// of lists as one of arrays, is then seen by no one.
  /// </summary>
  public bool OnlyReadsRows(Variable parameter)
    => parameter.IsParameter && this._binders.Keys.FirstOrDefault(model => model.Parameters.Contains(parameter)) is { } owner && this.ReadOnly(parameter, owner, 1);

  /// <summary>
  /// Whether a new list a <c>slice</c> or a <c>concat</c> makes of rows reaches a variable whose rows nobody writes, from rows
  /// nobody writes (#2810): the declaration it initialises names a variable every use of which reads its rows only, or adds
  /// to it, stores into it or sets its length, and each list it copies is a variable of the function every other use of
  /// which reads its rows only. No row is written under another name either, from the copy to the last use of it
  /// (<see cref="Undisturbed"/>). A copy of the rows is then seen by no one.
  /// </summary>
  public bool OnlyReadsRowsOf(Node value, FunctionModel model) {
    var parents = this.Parents(model);
    if (value is not CallExpression { Callee: MemberExpression { Computed: false, Object: var receiver, Property: Identifier { Name: "slice" or "concat" } method } } call
      || parents.GetValueOrDefault(value) is not VariableDeclarator { Id: Identifier name } declarator || declarator.Init != value
      || this.Bound(model, name, parents) is not { } place)
      return false;

    // The lists copied: every other use of each reads its rows only.
    var sources = method.Name == "concat" ? [receiver, .. call.Arguments] : new List<Node> { receiver };
    return sources.TrueForAll(source => source is Identifier named && this.Bound(model, named, parents) is { } variable
        && this.Uses(variable, model, parents).All(use => call.Callee == parents.GetValueOrDefault(use) || call.Arguments.Contains(use) || !HandsOutRows(use, parents) && this.Read(use, model, parents, 1)))
      && this.Uses(place, model, parents).All(use => Adds(use, parents) || !HandsOutRows(use, parents) && this.Read(use, model, parents, 1))
      && this.Undisturbed(declarator, place, model, parents);
  }

  /// <summary>Whether a use of a list of rows calls a method of it that returns its rows or compares them by identity.</summary>
  private static bool HandsOutRows(Node node, Dictionary<Node, Node> parents)
    => parents.GetValueOrDefault(node) is MemberExpression { Computed: false, Property: Identifier { Name: "slice" or "concat" or "at" or "indexOf" or "lastIndexOf" or "includes" } } called && called.Object == node;

  /// <summary>
  /// Whether nothing between the declaration of a copy of rows and the last statement of its block that uses it can write a row
  /// under another name - a variable or a field that holds the same row: no member is written there but the copy's own, and nothing
  /// is called but its own methods, methods that write nothing, those of Math, and what takes the copy or a row of it. Where a
  /// variable takes a row of the copy, the last statement is that of the block. A <c>var</c>, whose uses may lie before the
  /// declaration or outside the block, and a use in a nested function, which may run later, do not count as such.
  /// </summary>
  private bool Undisturbed(VariableDeclarator declarator, Variable place, FunctionModel model, Dictionary<Node, Node> parents) {
    if (parents.GetValueOrDefault(declarator) is not VariableDeclaration { Declarations.Count: 1, Kind: not VariableDeclarationKind.Var } declaration
      || parents.GetValueOrDefault(declaration) is not BlockStatement around)
      return false;

    List<Node> block = [.. around.Body];
    var first = block.IndexOf(declaration) + 1;
    var last = first - 1;
    foreach (var use in this.Uses(place, model, parents)) {
      Node at = use;
      while (parents[at] != around) {
        at = parents[at];
        if (at is IFunction)
          return false;
      }

      var taken = parents.GetValueOrDefault(use) is MemberExpression { Computed: true } row && row.Object == use ? row : (Node)use;
      if (parents.GetValueOrDefault(taken) is VariableDeclarator named) {
        if (parents.GetValueOrDefault(named) is not VariableDeclaration { Kind: not VariableDeclarationKind.Var })
          return false;

        last = block.Count - 1;
      }

      last = int.Max(last, block.IndexOf(at));
    }

    return block.Skip(first).Take(last - first + 1).SelectMany(statement => statement.DescendantNodesAndSelf()).All(node => node switch {
      AssignmentExpression { Left: Identifier } => true,
      AssignmentExpression { Left: MemberExpression written } => Own(written.Object) && Adds(written.Object, parents),
      AssignmentExpression => false,
      UpdateExpression step => step.Argument is Identifier,
      ForInStatement each => each.Left is VariableDeclaration,
      ForOfStatement each => each.Left is VariableDeclaration,
      UnaryExpression { Operator: Acornima.Operator.Delete } or NewExpression or AwaitExpression or YieldExpression or TaggedTemplateExpression => false,
      CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: var method } } callee } invoked
        => Own(callee.Object) && Adds(callee.Object, parents) || UnwrittenMethods.Contains(method) || callee.Object is Identifier { Name: "Math" } || invoked.Arguments.Any(Takes),
      CallExpression invoked => invoked.Arguments.Any(Takes),
      _ => true
    });

    bool Own(Node node) => node is Identifier name && this.Bound(model, name, parents) == place;
    bool Takes(Node argument) => Own(argument) || argument is MemberExpression { Computed: true } row && Own(row.Object);
  }

  /// <summary>The names of the function that stand for a variable and do not declare it.</summary>
  private IEnumerable<Identifier> Uses(Variable variable, FunctionModel model, Dictionary<Node, Node> parents)
    => parents.Keys.OfType<Identifier>().Where(node => node.Name == variable.Name && this.Bound(model, node, parents) == variable && !Declares(node, parents));

  /// <summary>Whether a use of a list changes the list and none of its rows: a <c>push</c> or an <c>unshift</c> of rows, a store of one, a new length.</summary>
  private static bool Adds(Node node, Dictionary<Node, Node> parents) {
    var parent = parents.GetValueOrDefault(node);
    var above = parent is null ? null : parents.GetValueOrDefault(parent);
    return parent switch {
      MemberExpression { Computed: false, Property: Identifier { Name: "push" or "unshift" } } added when added.Object == node => above is CallExpression invoked && invoked.Callee == added,
      MemberExpression { Computed: false, Property: Identifier { Name: "length" } } length when length.Object == node => above is AssignmentExpression { Operator: Acornima.Operator.Assignment } set && set.Left == length,
      MemberExpression { Computed: true } element when element.Object == node => above is AssignmentExpression { Operator: Acornima.Operator.Assignment } stored && stored.Left == element,
      _ => false
    };
  }

  /// <summary>
  /// Whether every use of a variable reads it, and below <paramref name="depth"/> levels of rows reads them, only. A use under
  /// way is taken as one, so that a function calling itself reads what it reads elsewhere.
  /// </summary>
  private bool ReadOnly(Variable variable, FunctionModel model, int depth) {
    if (this._rowsRead.TryGetValue((variable, depth), out var known))
      return known;
    if (!this._rowsChecked.Add((variable, depth)))
      return true;

    var parents = this.Parents(model);
    var read = this.Uses(variable, model, parents).All(node => this.Read(node, model, parents, depth));
    this._rowsChecked.Remove((variable, depth));
    // An answer that took a use under way as a read holds once that use is decided: only one with none under way is kept.
    if (this._rowsChecked.Count == 0)
      this._rowsRead[(variable, depth)] = read;

    return read;
  }

  /// <summary>The variable a name of the function stands for, or <see langword="null"/> where a nested function binds another.</summary>
  private Variable? Bound(FunctionModel model, Identifier node, Dictionary<Node, Node> parents) {
    for (Node? at = node; at is not null; at = parents.GetValueOrDefault(at))
      if (at is IFunction nested && this._binders.Keys.FirstOrDefault(inner => inner.Candidate.Function == nested) is { } scope && scope.Bindings.GetValueOrDefault(node) is { } bound)
        return bound as Variable;

    return model.Bindings.GetValueOrDefault(node) as Variable;
  }

  /// <summary>Whether a name is the one a declaration or a parameter list introduces, or the key of a property: no use of the variable.</summary>
  private static bool Declares(Identifier node, Dictionary<Node, Node> parents)
    => parents.GetValueOrDefault(node) switch {
      VariableDeclarator declarator => declarator.Id == node,
      IFunction function => function.Params.Contains(node),
      MemberExpression { Computed: false } member => member.Property == node,
      Property { Computed: false, Shorthand: false } property => property.Key == node,
      _ => false
    };

  /// <summary>
  /// Whether a use of an array, or of a row of it below <paramref name="depth"/> levels, only reads it: an element or the length
  /// that nothing writes, a test of it, a method that writes nothing, a spread or a <c>for…of</c> of what it holds, a variable it
  /// initialises that is read so, or an argument of a function of the file whose parameter is.
  /// </summary>
  private bool Read(Node node, FunctionModel model, Dictionary<Node, Node> parents, int depth) {
    var parent = parents.GetValueOrDefault(node);
    var above = parent is null ? null : parents.GetValueOrDefault(parent);
    switch (parent) {
      case MemberExpression { Computed: false, Property: Identifier { Name: "length" } } length when length.Object == node:
        return Unwritten(length, above);
      case MemberExpression { Computed: false, Property: Identifier { Name: var method } } called when called.Object == node && UnwrittenMethods.Contains(method):
        return above is CallExpression invoked && invoked.Callee == called;
      case MemberExpression { Computed: true } element when element.Object == node:
        return Unwritten(element, above) && (depth == 0 || this.Read(element, model, parents, depth - 1));
      case UnaryExpression { Operator: Acornima.Operator.LogicalNot }:
        return true;
      case BinaryExpression { Operator: Acornima.Operator.Equality or Acornima.Operator.Inequality or Acornima.Operator.StrictEquality or Acornima.Operator.StrictInequality } compared:
        return (compared.Left == node ? compared.Right : compared.Left) is Literal { Value: null } or Identifier { Name: "undefined" };
      case SpreadElement when above is ArrayExpression:
        return depth == 0;
      case ForOfStatement each when each.Right == node:
        return depth == 0 || each.Left is VariableDeclaration { Declarations: [{ Id: Identifier row }] } && this.Bound(model, row, parents) is { } variable && this.ReadOnly(variable, model, depth - 1);
      case VariableDeclarator { Id: Identifier name } declarator when declarator.Init == node:
        return this.Bound(model, name, parents) is { } local && this.ReadOnly(local, model, depth);
      case CallExpression call when call.Arguments.Contains(node):
        return this.Receiving(model, call, node) is { } target && this.ReadOnly(target.Parameter, target.Model, depth);
      default:
        return false;
    }
  }

  /// <summary>
  /// The parameter of a function or a method of the file an argument reaches, and the function's model; <see langword="null"/>
  /// for a function of no file, and for a method a class below may replace, whose replacement may write.
  /// </summary>
  private (Variable Parameter, FunctionModel Model)? Receiving(FunctionModel model, CallExpression call, Node argument) {
    var index = call.Arguments.TakeWhile(item => item != argument).Count();
    var callee = model.Flows.FirstOrDefault(flow => flow.Kind == FlowKind.Argument && flow.Node == argument)?.Callee ?? this.MethodCalled(model, call);
    if (callee is null or { IsOverridden: true })
      return null;

    var target = this.ModelOf(callee);
    return index < target.Parameters.Count ? (target.Parameters[index], target) : null;
  }

  /// <summary>
  /// The method of a class of the file a call names on a receiver, typed in the function that makes the call, whichever function
  /// asks (#3827): <c>sc.Inject(parts[i])</c> asked about from a caller of the function that holds <c>sc</c>.
  /// </summary>
  private Candidate? MethodCalled(FunctionModel model, CallExpression call) {
    if (call.Callee is not MemberExpression invoked || Binder.KeyOf(invoked) is not { } key)
      return null;

    var asking = this._scope;
    this.Enter(model);
    try {
      return this.Of(invoked.Object).Class is { } owner ? this.MethodOf(owner, key) : null;
    } finally {
      this._scope = asking;
    }
  }

  /// <summary>Whether a member is read rather than written, stepped, deleted, called or destructured into.</summary>
  private static bool Unwritten(MemberExpression member, Node? above)
    => above switch {
      AssignmentExpression assignment => assignment.Left != member,
      UpdateExpression step => step.Argument != member,
      CallExpression call => call.Callee != member,
      UnaryExpression { Operator: Acornima.Operator.Delete } => false,
      ForInStatement each => each.Left != member,
      ForOfStatement each => each.Left != member,
      ArrayPattern or ObjectPattern or Property or AssignmentPattern or RestElement => false,
      _ => true
    };

  /// <summary>The node each node of the function lies in.</summary>
  private Dictionary<Node, Node> Parents(FunctionModel model) {
    if (this._parents.TryGetValue(model, out var known))
      return known;

    var parents = new Dictionary<Node, Node>(ReferenceEqualityComparer.Instance);
    var pending = new Stack<Node>();
    pending.Push(model.Candidate.Function.Body);
    while (pending.Count > 0) {
      var node = pending.Pop();
      foreach (var child in node.ChildNodes) {
        parents[child] = node;
        pending.Push(child);
      }
    }

    this._parents[model] = parents;
    return parents;
  }

}
