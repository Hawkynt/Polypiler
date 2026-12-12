using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Effects;
using Polypiler.Core.IR;

namespace MemDepSpike;

public enum Kind { LiveOnEntry, Def, Use, Phi }

/// <summary>A node of MemorySSA: MemoryDef, MemoryUse, MemoryPhi or the state on entry, of one partition.</summary>
public sealed class MA {
  public Kind Kind;
  public int Part;
  public int Block;
  public MemInst? Inst;
  public MA? Def;
  public MA[] Incoming = [];
  public readonly List<MA> Users = [];
  public bool Removed;
  public override string ToString() => $"{this.Kind}#{this.Part}@{this.Block}{(this.Inst is { } i ? " " + i.Value : "")}";
}

/// <summary>
/// The partitions of the ADR 0012 targets of a function: targets joined when they may overlap (union-find over
/// <see cref="IrResources.Overlaps"/>). An access that may touch anything is a member of every partition; a write
/// of the process (the exit barrier) of every resource partition; an ordering atomic of every program partition.
/// With <c>events</c>, one more partition holds every observable event (ADR 0016 §2), all as definitions.
/// </summary>
public sealed class Partitions {

  public readonly int Count;
  public readonly int Events = -1;
  private readonly Dictionary<IrPlace, int> _part = [];
  private readonly bool[] _resource;

  public Partitions(IEnumerable<MemInst> insts, bool events, Func<IrAccess, bool> include) {
    var targets = insts.SelectMany(i => i.Accesses).Where(include).Select(a => a.Target).Where(t => t != IrAccess.Everything).Distinct().ToList();
    var parent = Enumerable.Range(0, targets.Count).ToArray();
    int Find(int x) => parent[x] == x ? x : parent[x] = Find(parent[x]);
    for (var i = 0; i < targets.Count; ++i)
      for (var j = i + 1; j < targets.Count; ++j)
        if (IrResources.Overlaps(targets[i], targets[j]))
          parent[Find(i)] = Find(j);
    var ids = new Dictionary<int, int>();
    var resource = new List<bool>();
    for (var i = 0; i < targets.Count; ++i) {
      if (!ids.TryGetValue(Find(i), out var id)) {
        ids[Find(i)] = id = ids.Count;
        resource.Add(false);
      }
      this._part[targets[i]] = id;
      resource[id] |= targets[i].Kind == IrPlaceKind.Resource;
    }
    this.Count = ids.Count;
    if (events && insts.Any(i => i.IsEvent)) {
      this.Events = this.Count++;
      resource.Add(false);
    }
    this._resource = [.. resource];
    this.Include = include;
  }

  public Func<IrAccess, bool> Include { get; }

  public int Of(IrPlace target) => this._part[target];

  /// <summary>The partitions an instruction touches, and whether it defines each.</summary>
  public Dictionary<int, bool> Membership(MemInst inst) {
    var result = new Dictionary<int, bool>();
    void Add(int part, bool def) => result[part] = result.GetValueOrDefault(part) | def;
    foreach (var access in inst.Accesses) {
      if (access.IsObservableEvent && this.Events >= 0)
        Add(this.Events, true);
      if (!this.Include(access))
        continue;
      if (access.Target == IrAccess.Everything) {
        for (var p = 0; p < this.Count; ++p)
          if (p != this.Events)
            Add(p, access.Writes);
        continue;
      }
      Add(this.Of(access.Target), access.Writes);
      if (access.Writes && access.Target == IrResources.Of(IrResourceKind.Process))
        for (var p = 0; p < this.Count; ++p)
          if (this._resource[p])
            Add(p, true);
      if (access.Ordering is IrAccessOrdering.Acquire or IrAccessOrdering.Release or IrAccessOrdering.AcquireRelease or IrAccessOrdering.SequentiallyConsistent)
        for (var p = 0; p < this.Count; ++p)
          if (!this._resource[p] && p != this.Events)
            Add(p, true);
    }
    return result;
  }
}

/// <summary>
/// MemorySSA over the partitions (option 1; option 3 for program memory): MemoryDef, MemoryUse and MemoryPhi per
/// partition, phis at the iterated dominance frontier of the definitions pruned by liveness (Cytron et al.), the
/// clobber walker after LLVM's <c>ClobberWalker</c> with a step limit, and removal with use lists.
/// </summary>
public sealed class MemorySsa {

  public const int WalkLimit = 100;

  public readonly Partitions Parts;
  public readonly MA[] Entry;
  public readonly Dictionary<(MemInst Inst, int Part), MA> Access = [];
  public readonly List<MA>[][] Lists;
  public readonly MA?[][] Phis;
  public readonly Dictionary<(MA Use, IrAccess Access), MA> Cache = [];
  public readonly Dictionary<MA, List<(MA, IrAccess)>> CachedBy = [];
  public readonly Dictionary<MA, List<IrAccess>> CachedFor = [];
  public int PhiCount;
  public int NodeCount;
  public int LimitHits;
  private readonly Cfg _cfg;
  private readonly FunctionMemory _memory;

  public MemorySsa(FunctionMemory memory, Cfg cfg, Partitions parts) {
    this._memory = memory;
    this._cfg = cfg;
    this.Parts = parts;
    this.Entry = new MA[parts.Count];
    this.Lists = new List<MA>[parts.Count][];
    this.Phis = new MA?[parts.Count][];
    var membership = memory.All.ToDictionary(i => i, parts.Membership);
    for (var p = 0; p < parts.Count; ++p) {
      this.Entry[p] = new MA { Kind = Kind.LiveOnEntry, Part = p, Block = 0 };
      this.Lists[p] = new List<MA>[cfg.Count];
      this.Phis[p] = new MA?[cfg.Count];
      var touching = new List<int>();
      var defining = new HashSet<int> { 0 };
      for (var b = 0; b < cfg.Count; ++b) {
        this.Lists[p][b] = [];
        if (!cfg.Reachable[b])
          continue;
        foreach (var inst in memory.ByBlock[b])
          if (membership[inst].TryGetValue(p, out var def)) {
            var node = new MA { Kind = def ? Kind.Def : Kind.Use, Part = p, Block = b, Inst = inst };
            this.Lists[p][b].Add(node);
            this.Access[(inst, p)] = node;
            touching.Add(b);
            if (def)
              defining.Add(b);
            ++this.NodeCount;
          }
      }
      if (touching.Count == 0)
        continue;
      var live = cfg.LiveIn(touching);
      foreach (var b in cfg.IteratedFrontier(defining))
        if (live[b] && cfg.Reachable[b]) {
          this.Phis[p][b] = new MA { Kind = Kind.Phi, Part = p, Block = b };
          ++this.PhiCount;
          ++this.NodeCount;
        }
      var outState = new MA[cfg.Count];
      foreach (var b in cfg.Rpo) {
        var current = this.Phis[p][b] ?? (b == 0 ? this.Entry[p] : outState[cfg.Idom[b]]);
        foreach (var node in this.Lists[p][b]) {
          Link(node, current);
          if (node.Kind == Kind.Def)
            current = node;
        }
        outState[b] = current;
      }
      foreach (var b in cfg.Rpo)
        if (this.Phis[p][b] is { } phi) {
          var preds = memory.Form.Preds(b);
          phi.Incoming = new MA[preds.Count];
          for (var i = 0; i < preds.Count; ++i) {
            var from = cfg.Reachable[preds[i].Pred] ? outState[preds[i].Pred] : this.Entry[p];
            phi.Incoming[i] = from;
            from.Users.Add(phi);
          }
        }
    }
  }

  private static void Link(MA node, MA def) {
    node.Def = def;
    def.Users.Add(node);
  }

  /// <summary>Whether a definition clobbers an access: a dependence the access, run later, has on it that orders it (flow or order).</summary>
  public static bool Clobbers(IrAccess access, MemInst def)
    => def.Accesses.Any(x => access.Conflicts(x) is DependenceKind.ReadAfterWrite or DependenceKind.Order);

  /// <summary>The nearest access that clobbers <paramref name="access"/> of a use: a MemoryDef, a MemoryPhi where paths disagree, or the entry.</summary>
  public MA Clobber(MA use, IrAccess access) {
    if (this.Cache.TryGetValue((use, access), out var cached))
      return cached;
    var steps = 0;
    var result = this.Walk(use.Def!, access, [], ref steps) ?? use.Def!;
    this.Cache[(use, access)] = result;
    if (!this.CachedBy.TryGetValue(result, out var list))
      this.CachedBy[result] = list = [];
    list.Add((use, access));
    if (!this.CachedFor.TryGetValue(use, out var accesses))
      this.CachedFor[use] = accesses = [];
    accesses.Add(access);
    return result;
  }

  /// <summary>Walks up from a node; <see langword="null"/> when the path only returns to a phi already on it.</summary>
  public MA? Walk(MA start, IrAccess access, HashSet<MA> onPath, ref int steps) {
    for (var current = start; ;) {
      if (++steps > WalkLimit) {
        ++this.LimitHits;
        return current;
      }
      switch (current.Kind) {
        case Kind.LiveOnEntry:
          return current;
        case Kind.Def:
          if (Clobbers(access, current.Inst!))
            return current;
          current = current.Def!;
          continue;
        case Kind.Phi: {
          if (!onPath.Add(current))
            return null;
          MA? found = null;
          var mixed = false;
          foreach (var incoming in current.Incoming) {
            var answer = this.Walk(incoming, access, onPath, ref steps);
            if (steps > WalkLimit) {
              onPath.Remove(current);
              return current;
            }
            if (answer is null)
              continue;
            if (found is null)
              found = answer;
            else if (found != answer)
              mixed = true;
          }
          onPath.Remove(current);
          return mixed ? current : found ?? current;
        }
        default:
          throw new InvalidOperationException("a use defines nothing");
      }
    }
  }

  /// <summary>The definitions a walker answer stands for: a def or the entry itself; a phi the union over its incoming paths.</summary>
  public HashSet<object> Expand(MA answer, IrAccess access) {
    var result = new HashSet<object>();
    var seen = new HashSet<MA>();
    var work = new Stack<MA>();
    work.Push(answer);
    while (work.Count > 0) {
      var node = work.Pop();
      if (!seen.Add(node))
        continue;
      switch (node.Kind) {
        case Kind.LiveOnEntry:
          result.Add(BruteForce.Entry);
          break;
        case Kind.Def when Clobbers(access, node.Inst!):
          result.Add(node.Inst!);
          break;
        case Kind.Def:
          work.Push(node.Def!);
          break;
        case Kind.Phi:
          foreach (var incoming in node.Incoming)
            work.Push(incoming);
          break;
      }
    }
    return result;
  }

  /// <summary>Removes a MemoryDef or MemoryUse: its users take its defining access, cached clobbers naming it are dropped, trivial phis go. Returns the nodes touched.</summary>
  public int Remove(MA node) {
    var touched = 0;
    var replacement = node.Def!;
    replacement.Users.Remove(node);
    var phis = new List<MA>();
    foreach (var user in node.Users) {
      ++touched;
      if (user.Kind == Kind.Phi) {
        for (var i = 0; i < user.Incoming.Length; ++i)
          if (user.Incoming[i] == node)
            user.Incoming[i] = replacement;
        phis.Add(user);
      } else {
        user.Def = replacement;
      }
      replacement.Users.Add(user);
    }
    node.Users.Clear();
    node.Removed = true;
    this.Lists[node.Part][node.Block].Remove(node);
    touched += this.Uncache(node);
    foreach (var phi in phis)
      touched += this.RemoveIfTrivial(phi);
    return touched;
  }

  private int Uncache(MA node) {
    // The answers cached for the node itself go; they are no one else's concern.
    if (this.CachedFor.Remove(node, out var own))
      foreach (var access in own)
        this.Cache.Remove((node, access));
    if (!this.CachedBy.Remove(node, out var list))
      return 0;
    foreach (var key in list)
      this.Cache.Remove(key);
    return list.Count;
  }

  private int RemoveIfTrivial(MA phi) {
    if (phi.Removed)
      return 0;
    MA? same = null;
    foreach (var incoming in phi.Incoming) {
      if (incoming == phi || incoming == same)
        continue;
      if (same is not null)
        return 0;
      same = incoming;
    }
    if (same is null)
      return 0;
    var touched = 1;
    phi.Removed = true;
    this.Phis[phi.Part][phi.Block] = null;
    foreach (var incoming in phi.Incoming)
      incoming.Users.Remove(phi);
    var users = phi.Users.Where(u => u != phi).ToList();
    foreach (var user in users) {
      ++touched;
      if (user.Kind == Kind.Phi) {
        for (var i = 0; i < user.Incoming.Length; ++i)
          if (user.Incoming[i] == phi)
            user.Incoming[i] = same;
      } else {
        user.Def = same;
      }
      same.Users.Add(user);
    }
    phi.Users.Clear();
    touched += this.Uncache(phi);
    foreach (var user in users.Where(u => u.Kind == Kind.Phi))
      touched += this.RemoveIfTrivial(user);
    return touched;
  }
}
