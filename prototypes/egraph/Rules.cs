using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Prototypes.EGraph;

/// <summary>What a rule sees of a graph: the alternatives of a class, and a deterministic work counter.</summary>
public interface IGraph {
  IEnumerable<ENode> NodesOf(int cls);
  bool Same(int a, int b);
  long Work { get; set; }
}

/// <summary>A rule offered one node of a class; returns terms equal to it.</summary>
public abstract class Rule(string name, string rule) {
  public string Name { get; } = name;
  /// <summary>The optimization of Polypiler the rule stands for.</summary>
  public string Optimization { get; } = rule;
  public abstract IEnumerable<Term> Apply(IGraph graph, ENode node);
}

public abstract record Pat;
public sealed record PVar(string Name) : Pat;
public sealed record PConst(string Name) : Pat;
public sealed record POp(string Op, params Pat[] Kids) : Pat;
/// <summary>Matches the inner pattern and binds the class it matched to a name, so that a later variable of that name must be the same class.</summary>
public sealed record PAs(string Name, Pat Inner) : Pat;

/// <summary>A binding of pattern variables to classes and constants.</summary>
public sealed class Subst {
  public Dictionary<string, int> Classes { get; } = new(StringComparer.Ordinal);
  public Dictionary<string, (long Value, IrType Type)> Consts { get; } = new(StringComparer.Ordinal);
  public Dictionary<string, IrType> Types { get; } = new(StringComparer.Ordinal);

  public Subst Copy() {
    var s = new Subst();
    foreach (var kv in this.Classes) s.Classes[kv.Key] = kv.Value;
    foreach (var kv in this.Consts) s.Consts[kv.Key] = kv.Value;
    foreach (var kv in this.Types) s.Types[kv.Key] = kv.Value;
    return s;
  }
}

/// <summary>Matching of patterns against the alternatives of classes, egg's e-matching without its compiled VM.</summary>
public static class Matcher {

  public static IEnumerable<Subst> MatchNode(IGraph g, POp p, ENode node, Subst s) {
    ++g.Work;
    if (node.Op != p.Op || node.Kids.Length != p.Kids.Length)
      yield break;
    var root = s.Copy();
    root.Types["$" + p.Op + root.Types.Count] = node.Type;
    foreach (var r in Kids(g, p.Kids, node.Kids, 0, root))
      yield return r;
  }

  private static IEnumerable<Subst> Kids(IGraph g, Pat[] pats, int[] kids, int i, Subst s) {
    if (i == pats.Length) {
      yield return s;
      yield break;
    }
    foreach (var s1 in Match(g, pats[i], kids[i], s))
      foreach (var s2 in Kids(g, pats, kids, i + 1, s1))
        yield return s2;
  }

  public static IEnumerable<Subst> Match(IGraph g, Pat p, int cls, Subst s) {
    switch (p) {
      case PVar v:
        ++g.Work;
        if (s.Classes.TryGetValue(v.Name, out var bound)) {
          if (g.Same(bound, cls))
            yield return s;
          yield break;
        }
        var n = s.Copy();
        n.Classes[v.Name] = cls;
        yield return n;
        yield break;
      case PConst c:
        foreach (var node in g.NodesOf(cls)) {
          ++g.Work;
          if (node.Op != "c")
            continue;
          if (s.Consts.TryGetValue(c.Name, out var have)) {
            if (have.Value == node.Value)
              yield return s;
            continue;
          }
          var n2 = s.Copy();
          n2.Consts[c.Name] = (node.Value, node.Type);
          n2.Classes[c.Name] = cls;
          yield return n2;
        }
        yield break;
      case PAs a:
        foreach (var r in Match(g, a.Inner, cls, s)) {
          var n3 = r.Copy();
          n3.Classes[a.Name] = cls;
          yield return n3;
        }
        yield break;
      case POp o:
        foreach (var node in g.NodesOf(cls))
          foreach (var r in MatchNode(g, o, node, s))
            yield return r;
        yield break;
    }
  }
}

/// <summary>A rule given as a pattern and a builder of its right-hand side; the builder may refuse a match.</summary>
public sealed class PatternRule(string name, string optimization, POp lhs, Func<Subst, ENode, Term?> rhs) : Rule(name, optimization) {
  public override IEnumerable<Term> Apply(IGraph graph, ENode node) {
    foreach (var s in Matcher.MatchNode(graph, lhs, node, new Subst()))
      if (rhs(s, node) is { } t)
        yield return t;
  }
}

/// <summary>Constant folding (O0001): an operation whose operands are all constants is the constant it computes.</summary>
public sealed class FoldRule() : Rule("fold", "O0001") {
  public override IEnumerable<Term> Apply(IGraph graph, ENode node) {
    if (node.IsLeaf)
      yield break;
    var values = new long[node.Kids.Length];
    var types = new IrType[node.Kids.Length];
    for (var i = 0; i < node.Kids.Length; ++i) {
      var c = graph.NodesOf(node.Kids[i]).FirstOrDefault(n => { ++graph.Work; return n.Op == "c"; });
      if (c is null)
        yield break;
      values[i] = c.Value;
      types[i] = c.Type;
    }
    if (Bits.Fold(node.Op, node.Type, types, values) is { } r)
      yield return Term.Const(node.Type, r);
  }
}

/// <summary>The rule set of the spike: O0001, O0100, O0102, O0125, and the algebra that lets them meet.</summary>
public static class RuleSet {

  private static Pat V(string n) => new PVar(n);
  private static Pat C(string n) => new PConst(n);
  private static POp O(string op, params Pat[] kids) => new(op, kids);
  private static Term R(Subst s, string v, IrType t) => Term.Ref(s.Classes[v], t);
  private static bool IsLogicalRight(string op, IrType t) => op == "ShiftRightLogical" || (op == "ShiftRight" && !t.IsSigned);

  public static IReadOnlyList<Rule> All(bool algebra = true) {
    var rules = new List<Rule> { new FoldRule() };
    string[] ac = ["Add", "Multiply", "And", "Or", "Xor"];
    if (algebra) {
      foreach (var op in ac) {
        rules.Add(new PatternRule($"comm-{op}", "algebra", O(op, V("a"), V("b")), (s, n) => Term.Op2(op, n.Type, R(s, "b", n.Type), R(s, "a", n.Type))));
        rules.Add(new PatternRule($"assoc-{op}", "algebra", O(op, O(op, V("a"), V("b")), V("c")),
          (s, n) => Term.Op2(op, n.Type, R(s, "a", n.Type), Term.Op2(op, n.Type, R(s, "b", n.Type), R(s, "c", n.Type)))));
      }
    }

    // O0100: (x << k) | (x >> (w - k)) with | ^ or +, the right shift logical; RotateLeft(x, k) and RotateRight(x, w - k) are one value.
    foreach (var join in new[] { "Or", "Xor", "Add" })
      foreach (var right in new[] { "ShiftRight", "ShiftRightLogical" })
        rules.Add(new PatternRule($"rot-{join}-{right}", "O0100", O(join, O("ShiftLeft", V("x"), C("k")), O(right, V("x"), C("m"))), (s, n) => {
          var w = n.Type.Bits;
          var k = s.Consts["k"].Value;
          var m = s.Consts["m"].Value;
          if (!IsLogicalRight(right, n.Type) || k <= 0 || k >= w || k + m != w)
            return null;
          return Term.Op2("RotateLeft", n.Type, R(s, "x", n.Type), Term.Const(IrType.I32, k));
        }));
    rules.Add(new PatternRule("rotl-rotr", "O0100", O("RotateLeft", V("x"), C("k")), (s, n) => {
      var k = s.Consts["k"].Value & (n.Type.Bits - 1);
      return k == 0 ? null : Term.Op2("RotateRight", n.Type, R(s, "x", n.Type), Term.Const(IrType.I32, n.Type.Bits - k));
    }));

    // O0125: a shift is a multiplication by a power of two and back; sums of multiples of x are one multiple.
    rules.Add(new PatternRule("shl-mul", "O0125", O("ShiftLeft", V("x"), C("k")), (s, n) => {
      var k = s.Consts["k"].Value;
      return k < 0 || k >= n.Type.Bits ? null : Term.Op2("Multiply", n.Type, R(s, "x", n.Type), Term.Const(n.Type, 1L << (int)k));
    }));
    rules.Add(new PatternRule("mul-shl", "O0125", O("Multiply", V("x"), C("p")), (s, n) => {
      var p = (ulong)s.Consts["p"].Value & (n.Type.Bits >= 64 ? ulong.MaxValue : (1UL << n.Type.Bits) - 1);
      return p == 0 || (p & (p - 1)) != 0 ? null : Term.Op2("ShiftLeft", n.Type, R(s, "x", n.Type), Term.Const(IrType.I32, System.Numerics.BitOperations.TrailingZeroCount(p)));
    }));
    rules.Add(new PatternRule("distribute-add", "O0125", O("Add", O("Multiply", V("x"), C("a")), O("Multiply", V("x"), C("b"))),
      (s, n) => Term.Op2("Multiply", n.Type, R(s, "x", n.Type), Term.Const(n.Type, s.Consts["a"].Value + s.Consts["b"].Value))));
    rules.Add(new PatternRule("distribute-sub", "O0125", O("Subtract", O("Multiply", V("x"), C("a")), O("Multiply", V("x"), C("b"))),
      (s, n) => Term.Op2("Multiply", n.Type, R(s, "x", n.Type), Term.Const(n.Type, s.Consts["a"].Value - s.Consts["b"].Value))));
    rules.Add(new PatternRule("add-self-mul", "O0125", O("Add", V("x"), O("Multiply", V("x"), C("a"))),
      (s, n) => Term.Op2("Multiply", n.Type, R(s, "x", n.Type), Term.Const(n.Type, s.Consts["a"].Value + 1))));
    rules.Add(new PatternRule("sub-self-mul", "O0125", O("Subtract", O("Multiply", V("x"), C("a")), V("x")),
      (s, n) => Term.Op2("Multiply", n.Type, R(s, "x", n.Type), Term.Const(n.Type, s.Consts["a"].Value - 1))));
    rules.Add(new PatternRule("add-self", "O0125", O("Add", V("x"), V("x")),
      (s, n) => Term.Op2("Multiply", n.Type, R(s, "x", n.Type), Term.Const(n.Type, 2))));
    rules.Add(new PatternRule("mul-one", "O0125", O("Multiply", V("x"), C("p")),
      (s, n) => Bits.Norm(s.Consts["p"].Value, n.Type) == 1 ? R(s, "x", n.Type) : null));

    // O0102: the SWAR population count of Hacker's Delight fig. 5-2 at 32 bits, as one pattern:
    // a = x - ((x >> 1) & 0x55555555); b = (a & 0x33333333) + ((a >> 2) & 0x33333333);
    // ((b + (b >> 4)) & 0x0F0F0F0F) * 0x01010101 >> 24.
    var aPat = O("Subtract", V("x"), O("And", O("ShiftRight", V("x"), C("1")), C("m55")));
    var bPat = O("Add", O("And", new PAs("a", aPat), C("m33")), O("And", O("ShiftRight", V("a"), C("2")), C("m33b")));
    rules.Add(new PatternRule("popcount-swar", "O0102",
      O("ShiftRight", O("Multiply", O("And", O("Add", new PAs("b", bPat), O("ShiftRight", V("b"), C("4"))), C("m4")), C("h01")), C("24")),
      (s, n) => {
        bool Is(string name, long value) => s.Consts[name].Value == value;
        if (n.Type.Kind != IrTypeKind.U32 || !Is("1", 1) || !Is("2", 2) || !Is("4", 4) || !Is("24", 24)
          || !Is("m55", 0x55555555) || !Is("m33", 0x33333333) || !Is("m33b", 0x33333333) || !Is("m4", 0x0F0F0F0F) || !Is("h01", 0x01010101))
          return null;
        return new Term("Conv", n.Type, 0, [new Term("PopCount", IrType.I32, 0, [R(s, "x", n.Type)])]);
      }));
    return rules;
  }
}
