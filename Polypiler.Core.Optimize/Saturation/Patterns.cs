using System;
using System.Collections.Generic;

namespace Polypiler.Core.Optimize.Saturation;

/// <summary>A pattern over the nodes of an e-graph: what a <see cref="PatternRewrite"/> matches.</summary>
public abstract record EPattern {

  /// <summary>Any class, bound to a name; a name met again must be the same class.</summary>
  public static EPattern Var(string name) => new EPatternVariable(name);

  /// <summary>A class that holds a constant, its value bound to a name; a name met again must be the same value.</summary>
  public static EPattern Constant(string name) => new EPatternConstant(name);

  /// <summary>A node of a kind and operator, of any type, over patterns of its operands.</summary>
  public static EPatternNode Node(ENodeKind kind, int op, params EPattern[] kids) => new(kind, op, kids);

}

/// <summary>Any class, bound to <see cref="Name"/>.</summary>
public sealed record EPatternVariable(string Name) : EPattern;

/// <summary>A class that holds a constant, its value bound to <see cref="Name"/>.</summary>
public sealed record EPatternConstant(string Name) : EPattern;

/// <summary>A node of a kind and operator over patterns of its operands.</summary>
public sealed record EPatternNode(ENodeKind Kind, int Op, IReadOnlyList<EPattern> Kids) : EPattern;

/// <summary>What a match bound: classes and constants by name.</summary>
public sealed class EMatch {

  private readonly Dictionary<string, int> _classes;
  private readonly Dictionary<string, ENode> _constants;

  /// <summary>An empty match.</summary>
  public EMatch() : this(new(StringComparer.Ordinal), new(StringComparer.Ordinal)) { }

  private EMatch(Dictionary<string, int> classes, Dictionary<string, ENode> constants) {
    this._classes = classes;
    this._constants = constants;
  }

  /// <summary>The class bound to a name.</summary>
  public int Class(string name) => this._classes[name];

  /// <summary>The constant bound to a name.</summary>
  public ENode Constant(string name) => this._constants[name];

  internal bool TryClass(string name, out int cls) => this._classes.TryGetValue(name, out cls);

  internal bool TryConstant(string name, out ENode constant) => this._constants.TryGetValue(name, out constant!);

  internal EMatch With(string name, int cls, ENode? constant = null) {
    var classes = new Dictionary<string, int>(this._classes, StringComparer.Ordinal) { [name] = cls };
    var constants = new Dictionary<string, ENode>(this._constants, StringComparer.Ordinal);
    if (constant is not null)
      constants[name] = constant;
    return new(classes, constants);
  }

}

/// <summary>E-matching: the matches of a pattern in the classes of a graph, egg's backtracking matcher without its compiled form.</summary>
public static class EMatcher {

  /// <summary>The matches of a pattern at one node, in the order of the nodes of the operand classes.</summary>
  public static IEnumerable<EMatch> At(EGraph graph, EPatternNode pattern, ENode node, EMatch? bound = null) {
    ArgumentNullException.ThrowIfNull(graph);
    ArgumentNullException.ThrowIfNull(pattern);
    ArgumentNullException.ThrowIfNull(node);
    ++graph.Work;
    if (node.Kind != pattern.Kind || node.Op != pattern.Op || node.Kids.Count != pattern.Kids.Count)
      yield break;

    foreach (var match in Kids(graph, pattern.Kids, node.Kids, 0, bound ?? new EMatch()))
      yield return match;
  }

  private static IEnumerable<EMatch> Kids(EGraph graph, IReadOnlyList<EPattern> patterns, IReadOnlyList<int> kids, int index, EMatch bound) {
    if (index == patterns.Count) {
      yield return bound;
      yield break;
    }

    foreach (var first in In(graph, patterns[index], kids[index], bound))
      foreach (var rest in Kids(graph, patterns, kids, index + 1, first))
        yield return rest;
  }

  /// <summary>The matches of a pattern in a class.</summary>
  public static IEnumerable<EMatch> In(EGraph graph, EPattern pattern, int cls, EMatch bound) {
    ArgumentNullException.ThrowIfNull(graph);
    switch (pattern) {
      case EPatternVariable variable:
        ++graph.Work;
        if (bound.TryClass(variable.Name, out var earlier)) {
          if (graph.Same(earlier, cls))
            yield return bound;
          yield break;
        }

        yield return bound.With(variable.Name, cls);
        yield break;
      case EPatternConstant constant:
        if (graph.ConstantOf(cls) is not { } value)
          yield break;
        if (bound.TryConstant(constant.Name, out var known)) {
          if (known.Value == value.Value && known.Type == value.Type)
            yield return bound;
          yield break;
        }

        yield return bound.With(constant.Name, cls, value);
        yield break;
      case EPatternNode node:
        foreach (var member in graph.NodesOf(cls))
          foreach (var match in At(graph, node, member, bound))
            yield return match;
        yield break;
    }
  }

}
