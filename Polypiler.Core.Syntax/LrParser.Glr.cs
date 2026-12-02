using System;
using System.Collections.Generic;

namespace Polypiler.Core.Syntax;

public abstract partial class LrParser {

  /// <summary>A node of the graph-structured stack: a state, the node below it and the value of the symbol that led to it.</summary>
  private sealed class Node(int state, Node? below, object? value, int location) {

    public int State { get; } = state;

    public Node? Below { get; } = below;

    public object? Value { get; } = value;

    public int Location { get; } = location;

  }

  /// <summary>A reduction made while the stacks are split: its action runs when one stack is left.</summary>
  private sealed class Deferred(int production, object?[] children, int[] locations) {

    public int Production { get; set; } = production;

    public object?[] Children { get; set; } = children;

    public int[] Locations { get; set; } = locations;

    /// <summary>Whether two parses of the span met and no <c>%dprec</c> told them apart.</summary>
    public bool Ambiguous { get; set; }

  }

  /// <summary>
  /// Follows every action of a conflict with a graph-structured stack, a token at a time, until one stack
  /// is left: it then becomes the array stack again, the deferred actions run, and the deterministic loop
  /// goes on. The input is never accepted here: only the shift of the end of the input leads to the final
  /// state, and the stacks that shift it have reduced to one start symbol on the floor's node, so the
  /// reductions have merged them into one.
  /// </summary>
  private void Split(int floor, int terminal, object? value, int location) {
    Node? chain = null;
    for (var i = floor; i <= this._top; i++)
      chain = new Node(this._states[i], chain, this._values[i], this._locations[i]);

    var tops = new List<Node> { chain! };
    while (true) {
      var shifts = new List<Node>();
      var work = new List<Node>(tops);
      for (var k = 0; k < work.Count; k++) {
        var node = work[k];
        var production = this._tables.DefaultReduction[node.State];
        foreach (var action in this.ActionsOf(node.State, production, terminal)) {
          if (action > 0) {
            shifts.Add(new Node(action - 1, node, value, location));
            continue;
          }

          this.Reduce(work, tops.Count, node, -action - 1);
        }
      }

      if (shifts.Count == 0)
        throw this.SyntaxError(work[0].State, terminal, value);

      if (shifts.Count == 1) {
        this.Collapse(floor, shifts[0], value);
        return;
      }

      tops = shifts;
      terminal = this.Lex(tops[0].State, out value);
      location = this.TokenLocation;
    }
  }

  /// <summary>The actions of a state on a terminal: its default reduction, one action, or the actions of its conflict; none for an error.</summary>
  private IEnumerable<int> ActionsOf(int state, int production, int terminal) {
    if (production > 0) {
      yield return -(production + 1);
      yield break;
    }

    var action = this._tables.Action(state, terminal);
    if (action < LrTables.ConflictBase) {
      if (action != 0)
        yield return action;

      yield break;
    }

    var conflict = action - LrTables.ConflictBase;
    for (var i = this._tables.ConflictStart[conflict]; i < this._tables.ConflictStart[conflict + 1]; i++)
      yield return this._tables.ConflictActions[i];
  }

  /// <summary>
  /// Reduces a stack top by a production into a new top; where another top of the same state already
  /// stands on the same node, the two are parses of one span, and the larger <c>%dprec</c> wins. Only the
  /// tops this round's reductions made are compared (from <paramref name="reduced"/> on): a top that a
  /// shift made has a terminal's state, which no reduction leads to.
  /// </summary>
  private void Reduce(List<Node> work, int reduced, Node node, int production) {
    var length = this._tables.RuleLength[production];
    var children = new object?[length];
    var locations = new int[length];
    var below = node;
    for (var i = length - 1; i >= 0; i--) {
      children[i] = below!.Value;
      locations[i] = below.Location;
      below = below.Below;
    }

    var state = this._tables.Goto(below!.State, this._tables.RuleLhs[production]);
    var deferred = new Deferred(production, children, locations);
    for (var i = reduced; i < work.Count; i++) {
      var other = work[i];
      if (other.State != state || other.Below != below)
        continue;

      var kept = (Deferred)other.Value!;
      var precedence = this._tables.RuleDynamicPrecedence;
      if (precedence[production] > precedence[kept.Production]) {
        kept.Production = production;
        kept.Children = children;
        kept.Locations = locations;
        kept.Ambiguous = false;
      } else if (precedence[production] == precedence[kept.Production]) {
        kept.Ambiguous = true;
      }

      return;
    }

    work.Add(new Node(state, below, deferred, length > 0 ? locations[0] : below.Location));
  }

  /// <summary>Puts the one stack left back onto the arrays and runs its deferred actions, bottom up.</summary>
  private void Collapse(int floor, Node top, object? value) {
    var nodes = new List<Node>();
    for (var node = top; node is not null; node = node.Below)
      nodes.Add(node);

    this._top = floor - 1;
    for (var i = nodes.Count - 1; i >= 0; i--)
      this.Push(nodes[i].State, nodes[i].Value is Deferred deferred ? this.Evaluate(deferred, value, nodes[i].Location) : nodes[i].Value, nodes[i].Location);
  }

  /// <summary>Runs a deferred reduction's action over its children, each evaluated first, with the stack below as a deterministic parse would see it.</summary>
  private object? Evaluate(Deferred deferred, object? value, int location) {
    if (deferred.Ambiguous)
      throw this.Ambiguity(value);

    var bottom = this._top + 1;
    for (var i = 0; i < deferred.Children.Length; i++) {
      var child = deferred.Children[i];
      var result = child is Deferred inner ? this.Evaluate(inner, value, deferred.Locations[i]) : child;
      this.Push(0, result, deferred.Locations[i]);
    }

    var reduced = this.Run(deferred.Production, this._values, bottom, location);
    Array.Clear(this._values, bottom, this._top - bottom + 1);
    this._top = bottom - 1;
    return reduced;
  }

}
