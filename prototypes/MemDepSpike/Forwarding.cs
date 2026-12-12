using System.Linq;
using Polypiler.Core.IR;

namespace MemDepSpike;

/// <summary>
/// Store-to-load forwarding over MemorySSA: a load whose clobber is a store of the same element, global or field
/// takes the stored value. Must-alias is decided on DIR values: the same array value and index value, the same
/// global, the same object value and field. What the pass does to keep the memory form right is counted.
/// </summary>
public static class Forwarding {

  public readonly record struct Result(int Loads, int Forwarded, int StructureUpdates, int OracleDisagreements);

  public static Result Run(FunctionMemory memory, Cfg cfg, MemorySsa ssa) {
    int loads = 0, forwarded = 0, updates = 0, disagreements = 0;
    foreach (var load in memory.All.Where(i => i.IsLoad && i.Accesses.Length == 1 && i.Node is IrArrayLoad or IrGlobalRef or IrFieldLoad).ToList()) {
      ++loads;
      var access = load.Accesses[0];
      if (!ssa.Parts.Include(access) || !ssa.Access.TryGetValue((load, ssa.Parts.Of(access.Target)), out var use))
        continue;
      var clobber = ssa.Clobber(use, access);
      if (clobber.Kind != Kind.Def || StoredValue(memory, load, clobber.Inst!) is not { } value)
        continue;
      var oracle = BruteForce.Clobbers(memory, cfg, load, access);
      if (oracle.Count != 1 || !oracle.Contains(clobber.Inst!)) {
        ++disagreements;
        continue;
      }
      // The rewrite: the load's value is the stored one, and its MemoryUse goes.
      memory.Form.ReplaceUses(load.Value, value);
      updates += 1 + ssa.Remove(use);
      ++forwarded;
    }
    return new Result(loads, forwarded, updates, disagreements);
  }

  private static int? StoredValue(FunctionMemory memory, MemInst load, MemInst store) {
    var form = memory.Form;
    var constants = new System.Collections.Generic.Dictionary<int, object?>();
    for (var b = 0; b < form.BlockCount; ++b)
      for (var i = 0; i < form.InstructionCount(b); ++i)
        if (form.Instruction(b, i) is { Op: DirSpike.Op.Const } constant)
          constants[constant.Value] = constant.Payload;
    // One value, or two constants of one value and type.
    bool Same(int x, int y) => x == y || (constants.TryGetValue(x, out var a) && constants.TryGetValue(y, out var c) && Equals(a, c) && form.TypeOf(x) == form.TypeOf(y));
    var l = form.Instruction(load.Block, load.Pos).Args;
    var s = form.Instruction(store.Block, store.Pos).Args;
    switch (load.Node, store.Node) {
      case (IrArrayLoad, IrStore) when l.Length == 2 && s.Length >= 3 && Same(l[0], s[0]) && Same(l[1], s[1]):
        return Typed(s[2]);
      case (IrGlobalRef reference, IrGlobalAssign assign) when reference.Global.Name == assign.Global.Name && s.Length >= 1:
        return Typed(s[0]);
      case (IrFieldLoad fieldLoad, IrFieldStore fieldStore) when fieldLoad.Field.Name == fieldStore.Field.Name && fieldLoad.Target.Type.IsObject && l.Length == 1 && s.Length >= 2 && l[0] == s[0]:
        return Typed(s[1]);
      default:
        return null;
    }

    int? Typed(int value) => form.TypeOf(value) == form.TypeOf(load.Value) ? value : null;
  }
}
