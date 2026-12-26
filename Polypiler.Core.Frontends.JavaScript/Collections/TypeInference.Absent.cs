using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>
/// Where the module tells <c>null</c> from <c>undefined</c> at the element of a list of objects (#3372). JavaScript reads
/// <c>undefined</c> outside an Array and in its holes, and the import reads the null reference there, which the type of the elements
/// holds: the two are one where the value is only tested for truth, compared loosely with <c>null</c>, returned or stored. A strict
/// comparison with <c>null</c> and <c>typeof</c> tell them apart, and so does a strict comparison with <c>undefined</c> of a value
/// that may be <c>null</c> itself. Such a read is told: the read itself, or a read a variable is declared or assigned with, where
/// the variable is the one tested. The holders a told read reads from are told as well - a variable, or a field by its name -, whose
/// stores past the end leave holes the module would tell from null.
/// </summary>
internal sealed partial class TypeInference {

  /// <summary>The element reads at which the module tells null from undefined; built at the first question.</summary>
  private HashSet<Node>? _told;

  /// <summary>The holders of the told reads: a <see cref="Variable"/>, or the name of a field.</summary>
  private HashSet<object>? _toldHolders;

  /// <summary>Whether the module tells null from undefined at the value of an element read (#3372).</summary>
  public bool Told(MemberExpression read) {
    this.Tell();
    return this._told!.Contains(read);
  }

  /// <summary>Whether the module tells null from undefined at an element read of the list an expression holds (#3372).</summary>
  public bool ToldHolder(Expression holder) {
    this.Tell();
    return this.HolderKey(holder) is { } key && this._toldHolders!.Contains(key);
  }

  /// <summary>The variable or the field name an expression holding a list is, or <see langword="null"/>.</summary>
  private object? HolderKey(Expression holder) => holder switch {
    Identifier name => this._models.Values.Select(model => model.Bindings.GetValueOrDefault(name)).FirstOrDefault(binding => binding is Variable),
    MemberExpression { Computed: false } field => Binder.KeyOf(field) is { } key ? "." + key : null,
    _ => null
  };

  /// <summary>Finds the told reads and their holders.</summary>
  private void Tell() {
    if (this._told is not null)
      return;

    var told = new HashSet<Node>(ReferenceEqualityComparer.Instance);
    var variables = new HashSet<Variable>(ReferenceEqualityComparer.Instance);
    void Tested(FunctionModel model, Expression value) {
      if (value is MemberExpression { Computed: true })
        told.Add(value);
      else if (value is Identifier name && model.Bindings.GetValueOrDefault(name) is Variable variable)
        variables.Add(variable);
    }

    var models = this._models.Values.ToList();
    foreach (var model in models)
      foreach (var node in Nodes(model.Candidate.Function.Body))
        switch (node) {
          case UnaryExpression { Operator: Operator.TypeOf, Argument: var argument }:
            Tested(model, argument);
            break;
          case BinaryExpression { Operator: Operator.StrictEquality or Operator.StrictInequality, Left: var left, Right: var right } compared:
            foreach (var (absent, value) in new[] { (left, right), (right, left) })
              if (absent is NullLiteral || (Undefined(model, absent) && this.Of(value).MayBeNull))
                Tested(model, value);
            break;
        }

    foreach (var model in models)
      foreach (var node in Nodes(model.Candidate.Function.Body))
        switch (node) {
          case VariableDeclarator { Id: Identifier declared, Init: MemberExpression { Computed: true } read }
              when model.Bindings.GetValueOrDefault(declared) is Variable variable && variables.Contains(variable):
            told.Add(read);
            break;
          case AssignmentExpression { Operator: Operator.Assignment, Left: Identifier assigned, Right: MemberExpression { Computed: true } read }
              when model.Bindings.GetValueOrDefault(assigned) is Variable variable && variables.Contains(variable):
            told.Add(read);
            break;
        }

    this._toldHolders = [.. told.OfType<MemberExpression>().Select(read => this.HolderKey(read.Object)).OfType<object>()];
    this._told = told;
  }

  /// <summary>Whether an expression is <c>undefined</c>: the name no binding shadows, or <c>void</c> of a literal.</summary>
  private static bool Undefined(FunctionModel model, Expression expression)
    => expression is Identifier { Name: "undefined" } name ? !model.Bindings.ContainsKey(name) : expression is UnaryExpression { Operator: Operator.Void, Argument: Literal };

}
