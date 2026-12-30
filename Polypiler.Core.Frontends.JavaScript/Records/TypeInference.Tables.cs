using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>
/// A const object literal of strings that is only read with a computed key (#2825), as <c>crypto/rfc3211wrap.js</c> looks a
/// cipher's file up by its name in <c>{ 'DES': '../block/des.js', 'Triple DES': '../block/3des.js' }</c>: a read-only map of
/// strings to strings, which the lowering makes a lookup and no object at all. A key the literal does not name reads
/// <c>undefined</c>; a name of <c>Object.prototype</c>, which JavaScript reads as the prototype's function, is a TypeError there,
/// and a literal naming one, or <c>__proto__</c>, which sets the prototype, is none such table.
/// </summary>
internal sealed partial class TypeInference {

  private readonly Dictionary<ObjectExpression, bool> _tables = [];

  /// <summary>The variables that hold such a table, with the literal.</summary>
  private readonly Dictionary<Variable, ObjectExpression> _tableVariables = [];

  /// <summary>Whether a variable holds a table of strings, whose computed reads the lowering looks up.</summary>
  public bool IsTable(Node node) => this.TableOf(node) is not null;

  /// <summary>The literal of the table of strings a variable holds, or <see langword="null"/>.</summary>
  public ObjectExpression? TableOf(Node node)
    => node is Identifier && this._scope?.Bindings.GetValueOrDefault(node) is Variable variable ? this._tableVariables.GetValueOrDefault(variable) : null;

  /// <summary>Whether a literal is such a table: every value a string literal, every key a name or a string, read nowhere but at a computed key.</summary>
  private bool StringTable(ObjectExpression literal) {
    if (this._tables.TryGetValue(literal, out var known))
      return known;

    var table = this.Table(literal);
    this._tables[literal] = table;
    return table;
  }

  private bool Table(ObjectExpression literal) {
    if (literal.Properties.Count == 0 || this._scope?.Candidate.Function is not { Body: { } body })
      return false;

    foreach (var node in literal.Properties) {
      if (node is not Property { Kind: PropertyKind.Init, Computed: false, Method: false, Shorthand: false, Value: StringLiteral } property)
        return false;

      var key = property.Key switch { Identifier name => name.Name, StringLiteral text => text.Value, _ => null };
      if (key is null or "__proto__" or "constructor" or "toString" or "valueOf" or "hasOwnProperty" or "isPrototypeOf"
          or "propertyIsEnumerable" or "toLocaleString" or "__defineGetter__" or "__defineSetter__" or "__lookupGetter__" or "__lookupSetter__")
        return false;
    }

    VariableDeclarator? declarator = null;
    VariableDeclarationKind? kind = null;
    void Find(Node node) {
      if (node is VariableDeclaration declaration)
        foreach (var each in declaration.Declarations)
          if (each.Init == literal) {
            declarator = each;
            kind = declaration.Kind;
          }

      foreach (var child in node.ChildNodes)
        Find(child);
    }

    Find(body);
    if (declarator is not { Id: Identifier id } || kind != VariableDeclarationKind.Const || this._scope.Bindings.GetValueOrDefault(id) is not Variable variable)
      return false;

    // Every other reference is the object of a computed read: no store, no call, no other use, and none from a function within.
    var only = true;
    void Uses(Node node, Node? parent, Node? grand) {
      if (node is Identifier { Name: var named } other && other != id && named == id.Name && this._scope.Bindings.GetValueOrDefault(other) != variable)
        only = false;

      if (node is Identifier reference && reference != id && this._scope.Bindings.GetValueOrDefault(reference) == variable) {
        var read = parent is MemberExpression { Computed: true } member && member.Object == reference
          && !(grand is AssignmentExpression assigned && assigned.Left == parent) && grand is not UpdateExpression
          && !(grand is CallExpression called && called.Callee == parent) && grand is not UnaryExpression { Operator: Operator.Delete };
        only &= read;
      }

      foreach (var child in node.ChildNodes)
        Uses(child, node, parent);
    }

    Uses(body, null, null);
    if (only)
      this._tableVariables[variable] = literal;

    return only;
  }
}
