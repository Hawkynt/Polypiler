using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The arrays and lists in variables a loop gives others as long as the first one (#4927): <c>state = Mix(state, key)</c> leaves
/// 16 elements where there were 16. The lengths in front of the loop are taken for known; a variable keeps its own where every value
/// the loop gives it has as many elements then, and those that do not are left out until the others hold without them.
/// </summary>
internal sealed partial class CppListStores {

  /// <summary>The number of elements of the variables a loop writes, as it is in front of the loop.</summary>
  private Dictionary<IrLocal, int> LengthsIn(Changes changes, State state)
    => changes.Locals.Where(local => local.Type.IsArray || (local.Type.IsList && !changes.Everything && !changes.Shortened.Contains(local.Type)))
      .Select(local => (Local: local, Least: this.PlaceOf(new IrLocalRef(local), state) is { } place ? state.Least.GetValueOrDefault(place) : 0))
      .Where(known => known.Least > 0).ToDictionary(known => known.Local, known => known.Least);

  /// <summary>Adds the numbers of elements every pass of a loop leaves as they were.</summary>
  /// <param name="loop">The loop.</param>
  /// <param name="lengths">The numbers in front of the loop.</param>
  /// <param name="state">What is known at the start of every pass.</param>
  private void KeepLengths(IrStmt loop, Dictionary<IrLocal, int> lengths, State state) {
    if (lengths.Count == 0)
      return;

    // A variable an expression writes has a value that is not looked at.
    var nodes = Statements(new([loop])).ToList();
    var writes = nodes.Select(statement => statement switch {
      IrAssign assignment => (assignment.Local, Value: assignment.Value),
      IrDeclare declaration => (declaration.Local, Value: declaration.Initializer),
      _ => default((IrLocal Local, IrExpr? Value)?)
    }).OfType<(IrLocal Local, IrExpr? Value)>()
      .Concat(nodes.SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes).OfType<IrBind>().Select(bind => (bind.Local, Value: (IrExpr?)null)))
      .Where(write => lengths.ContainsKey(write.Local)).ToList();
    State assumed;
    List<IrLocal> shorter;
    do {
      assumed = state.Copy();
      foreach (var (local, least) in lengths)
        assumed.Least[new(local.Type, local, null, null)] = least;
      shorter = [.. writes.Where(write => lengths.TryGetValue(write.Local, out var least) && (write.Value is null || this.LeastOf(write.Value, assumed) < least)).Select(write => write.Local)];
      shorter.ForEach(local => lengths.Remove(local));
    } while (shorter.Count > 0);

    foreach (var (local, least) in lengths)
      state.Least[new(local.Type, local, null, null)] = least;
  }

}
