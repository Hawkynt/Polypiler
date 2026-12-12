using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Effects;

namespace MemDepSpike;

/// <summary>
/// The oracle: brute-force store reachability. For an access of an instruction, every instruction that clobbers it
/// (<see cref="MemorySsa.Clobbers"/>) and is the nearest such on some path back through the control-flow graph, and
/// <see cref="Entry"/> when some path from the entry reaches it with none. No partitions, no phis, no walk limit.
/// </summary>
public static class BruteForce {

  public static readonly object Entry = "entry";

  public static HashSet<object> Clobbers(FunctionMemory memory, Cfg cfg, MemInst use, IrAccess access) {
    var result = new HashSet<object>();
    var list = memory.ByBlock[use.Block];
    for (var i = use.Order - 1; i >= 0; --i)
      if (MemorySsa.Clobbers(access, list[i])) {
        result.Add(list[i]);
        return result;
      }
    var seen = new HashSet<int>();
    var work = new Stack<int>();
    void Preds(int block) {
      if (block == 0)
        result.Add(Entry);
      foreach (var p in cfg.Pred[block])
        if (cfg.Reachable[p] && seen.Add(p))
          work.Push(p);
    }
    Preds(use.Block);
    while (work.Count > 0) {
      var block = work.Pop();
      var found = memory.ByBlock[block].AsEnumerable().Reverse().FirstOrDefault(inst => MemorySsa.Clobbers(access, inst));
      if (found is not null)
        result.Add(found);
      else
        Preds(block);
    }
    return result;
  }
}
