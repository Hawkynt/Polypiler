using System;
using System.Collections.Generic;
using System.Linq;
using DirSpike;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Effects;
using Polypiler.Core.IR;

namespace MemDepSpike;

/// <summary>An instruction of DIR that touches storage other than a variable of the function, with its own accesses (#2216).</summary>
public sealed class MemInst {
  public required int Value;
  public required int Block;
  public required int Pos;
  public required object Node;
  public required IrAccess[] Accesses;
  public required int[] Args;
  public int Order;

  private static bool Ordering(IrAccess access) => access.Ordering != IrAccessOrdering.None;

  /// <summary>A read of program storage that is no observable event and orders nothing: what a load is.</summary>
  public bool IsLoad => this.Accesses.Length > 0 && this.Accesses.All(a => !a.Writes && !a.IsObservableEvent && !Ordering(a) && a.Target != IrAccess.Everything);

  /// <summary>A plain store of program storage.</summary>
  public bool IsStore => this.Node is IrStore or IrGlobalAssign or IrFieldStore;

  /// <summary>Whether any access is an observable event (ADR 0016 §2).</summary>
  public bool IsEvent => this.Accesses.Any(a => a.IsObservableEvent);

  public override string ToString() => $"v{this.Value} {this.Node.GetType().Name} {string.Join("; ", this.Accesses)}";
}

/// <summary>The accesses of one function, keyed by the DIR value of the instruction that makes them.</summary>
public sealed class FunctionAccesses {

  public required IrFunction Function;
  public required Dictionary<int, (object Node, IrAccess[] Accesses)> ByValue;

  /// <summary>Lowers once with the observer and asks <see cref="IrAccessQuery"/> for the accesses of every opaque node.</summary>
  public static FunctionAccesses Of(IrModule module, IrFunction function) {
    var observed = new List<(int Value, object Node, IrBlock Block, int Index)>();
    Lowering.Convert(function, new Arena(), (value, node, block, index) => observed.Add((value, node, block, index)));
    var query = new IrAccessQuery(module, function);
    var byValue = new Dictionary<int, (object, IrAccess[])>();
    var counts = new Dictionary<IrExpr, int>(ReferenceEqualityComparer.Instance);
    foreach (var (value, node, block, index) in observed) {
      var point = new ProgramPoint(block, index);
      int Count(IrExpr expression) {
        if (!counts.TryGetValue(expression, out var count))
          counts[expression] = count = query.Of(expression, point).Count;
        return count;
      }
      IReadOnlyList<IrAccess> all;
      int skip;
      if (node is IrExpr expression) {
        all = query.Of(expression, point);
        skip = IrTree.Operands(expression).Sum(Count);
      } else {
        var statement = (IrStmt)node;
        all = query.Of(statement, point);
        skip = IrTree.Expressions(statement).Sum(Count);
      }
      var own = all.Skip(skip).Where(a => a.Target.Kind != IrPlaceKind.Local).ToArray();
      if (own.Length > 0)
        byValue[value] = (node, own);
    }
    return new FunctionAccesses { Function = function, ByValue = byValue };
  }

  /// <summary>The memory instructions of a fresh conversion, block by block in order.</summary>
  public FunctionMemory Attach(Arena form) {
    var byBlock = new List<MemInst>[form.BlockCount];
    var all = new List<MemInst>();
    for (var b = 0; b < form.BlockCount; ++b) {
      byBlock[b] = [];
      for (var i = 0; i < form.InstructionCount(b); ++i) {
        var inst = form.Instruction(b, i);
        if (!this.ByValue.TryGetValue(inst.Value, out var found))
          continue;
        var memory = new MemInst { Value = inst.Value, Block = b, Pos = i, Node = found.Node, Accesses = found.Accesses, Args = inst.Args, Order = byBlock[b].Count };
        byBlock[b].Add(memory);
        all.Add(memory);
      }
    }
    return new FunctionMemory { Form = form, ByBlock = byBlock, All = all };
  }
}

/// <summary>A converted function and its memory instructions.</summary>
public sealed class FunctionMemory {
  public required Arena Form;
  public required List<MemInst>[] ByBlock;
  public required List<MemInst> All;
}
