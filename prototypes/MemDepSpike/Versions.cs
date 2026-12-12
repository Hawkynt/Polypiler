using System;
using System.Collections.Generic;
using System.Linq;
using DirSpike;
using Polypiler.Core.IR;

namespace MemDepSpike;

/// <summary>
/// Versioned resources in DIR: a version value per resource, threaded through the instructions that touch it as an
/// extra argument, merged by block parameters at the pruned iterated dominance frontier (Cytron et al.). An
/// instruction that produces a version stands for the new version itself: the prototype has no second result, so
/// its value doubles as the version (a production form needs a projection or a multi-result instruction).
/// </summary>
public static class Versions {

  public readonly record struct Counts(int Resources, int Params, int EdgeArgs, int Consumers);

  /// <summary>Threads one version per key. A key says, per instruction, whether it consumes a version and whether it makes a new one.</summary>
  public static Counts Thread(FunctionMemory memory, Cfg cfg, IReadOnlyList<Func<MemInst, (bool Touches, bool Produces)>> keys) {
    var form = memory.Form;
    int resources = 0, parameters = 0, edgeArgs = 0, consumers = 0;
    foreach (var key in keys) {
      var touching = new List<int>();
      var producing = new HashSet<int> { 0 };
      var roles = new Dictionary<MemInst, bool>();
      foreach (var inst in memory.All)
        if (cfg.Reachable[inst.Block] && key(inst) is { Touches: true } role) {
          roles[inst] = role.Produces;
          touching.Add(inst.Block);
          if (role.Produces)
            producing.Add(inst.Block);
        }
      if (touching.Count == 0)
        continue;
      ++resources;
      var initial = form.AddParam(0, IrType.Void);
      var live = cfg.LiveIn(touching);
      var param = new Dictionary<int, int>();
      foreach (var b in cfg.IteratedFrontier(producing))
        if (b != 0 && live[b] && cfg.Reachable[b]) {
          param[b] = form.AddParam(b, IrType.Void);
          ++parameters;
        }
      var outState = new int[cfg.Count];
      foreach (var b in cfg.Rpo) {
        var current = param.TryGetValue(b, out var p) ? p : b == 0 ? initial : outState[cfg.Idom[b]];
        foreach (var inst in memory.ByBlock[b]) {
          if (!roles.TryGetValue(inst, out var produces))
            continue;
          var old = form.Instruction(b, inst.Pos);
          form.SetInstruction(b, inst.Pos, old.Op, old.Payload, [.. old.Args, current]);
          ++consumers;
          if (produces)
            current = inst.Value;
        }
        outState[b] = current;
      }
      foreach (var (b, _) in param)
        foreach (var (pred, edge) in form.Preds(b).ToList()) {
          form.AddEdgeArg(pred, edge, cfg.Reachable[pred] ? outState[pred] : initial);
          ++edgeArgs;
        }
    }
    return new Counts(resources, parameters, edgeArgs, consumers);
  }
}
