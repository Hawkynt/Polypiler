using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

// Stores at the length of a list that never come there (#4154): if (i == count) add(x) else list[i] = x.
public sealed partial class GoKnownLengths {

  /// <summary>How often the tests are asked for before nothing is taken for granted.</summary>
  private const int MostRounds = 12;

  /// <summary>The blocks no execution comes to.</summary>
  private readonly IReadOnlySet<IrBlock> _unreached;

  /// <summary>The expressions in these blocks.</summary>
  private readonly HashSet<IrExpr> _idle;

  /// <summary>What holds at the start of each pass of a loop that fills a list, by the body of the loop.</summary>
  private readonly ILookup<IrBlock, IrExpr> _filled;

  /// <summary>An answer taken for granted: of a comparison in front of a statement.</summary>
  private sealed record Claim(IrExpr Comparison, Point Point, bool Answer);

  /// <summary>A store that asks for the length of its list.</summary>
  /// <param name="Function">The function it stands in.</param>
  /// <param name="Point">Where it stands.</param>
  /// <param name="Test">The store.</param>
  /// <param name="Loop">Where the loop stands whose passes the index counts; <see langword="null"/> where the store is not in the body of one itself.</param>
  private sealed record GrowingStore(IrFunction Function, Point Point, IrIf Test, Point? Loop) {

    /// <summary>What is taken for granted of it: that it never appends, that it always does, or nothing.</summary>
    public bool? Appends { get; set; } = false;

    /// <summary>The comparisons that show it. A loop that fills a list has as many elements in front of each pass as its counter says: in front of the first, and behind each by the step of the counter.</summary>
    public IEnumerable<Claim> Claims => this.Appends switch {
      false => [new(this.Test.Condition, this.Point, false)],
      true => [new(this.Test.Condition, this.Point, true), new(this.Test.Condition, this.Loop!.Value, true), new(this.Stepped, new(this.Point.Block, this.Point.Block.Statements.Count - 1), true)],
      _ => []
    };

    private IrBinary Stepped => ((IrBinary)this.Test.Condition) with { Left = ((IrAssign)this.Point.Block.Statements[^1]).Value };

  }

  /// <summary>
  /// The lengths of a module, with what no store at the length of a list comes to. JavaScript grows an array by a store at its
  /// length, so each store into a list asks for that. Every such test is taken for one that is false, and then asked for:
  /// the first that gave anything else would stand behind a run in which all were as they are taken, for which the
  /// analyses have shown its answer. One of a loop that fills a list from its start is then taken for true, and of any other
  /// nothing is known, until all that is taken for granted is shown.
  /// </summary>
  private static GoKnownLengths Settled(IrModule module) {
    var stores = module.Functions.SelectMany(GrowingStores).ToList();
    var branches = stores.SelectMany(store => IrTree.Blocks(store.Test)).ToList();
    if (stores.Count == 0 || branches.Distinct(ReferenceEqualityComparer.Instance).Count() != branches.Count)
      return new(module);

    GoKnownLengths? lengths = null;
    for (var round = 0; round < MostRounds; ++round) {
      var unreached = stores.Select(store => store.Appends switch { false => store.Test.Then, true => store.Test.Else, _ => null }).OfType<IrBlock>().ToHashSet<IrBlock>(ReferenceEqualityComparer.Instance);
      var filled = stores.Where(store => store.Appends is true).ToLookup<GrowingStore, IrBlock, IrExpr>(store => store.Point.Block, store => store.Test.Condition, ReferenceEqualityComparer.Instance);
      lengths = new GoKnownLengths(module, unreached, filled, lengths);
      var open = stores.Where(store => !store.Claims.All(claim => lengths.ShadowOf(store.Function) is { } shadow && shadow.Shows(claim.Comparison, claim.Point, claim.Answer))).Select(store => (Store: store, IsFirst: store is { Appends: false, Loop: { } loop } && lengths.ShadowOf(store.Function)?.Decide(store.Test.Condition, loop) is true)).ToList();
      if (open.Count == 0)
        return lengths;

      foreach (var (store, isFirst) in open)
        store.Appends = isFirst ? true : null;
    }

    return new(module);
  }

  /// <summary>The stores of a function that append at the length of a list, <c>if (i == count) add(x) else list[i] = x</c>.</summary>
  private static IEnumerable<GrowingStore> GrowingStores(IrFunction function) {
    var loops = new Dictionary<IrBlock, Point>(ReferenceEqualityComparer.Instance);
    foreach (var block in Blocks(function.Body))
      for (var index = 0; index < block.Statements.Count; ++index)
        if (block.Statements[index] is IrWhile { Body: { Statements: [.., IrAssign] } body })
          loops[body] = new(block, index);
        else if (AsGrowing(block.Statements[index]) is { } test)
          yield return new(function, new(block, index), test, loops.TryGetValue(block, out var loop) && Counts(block, (IrBinary)test.Condition) ? loop : null);

    // The list and the index are there in front of the loop, the last statement of a pass is one step of the index, and every pass comes to it.
    static bool Counts(IrBlock body, IrBinary condition)
      => condition is { Left: IrLocalRef { Local: var counter }, Right: IrCollection { Arguments: [IrLocalRef { Local: var list }] } }
        && body.Statements[^1] is IrAssign { Value: IrBinary { Op: IrBinaryOp.Add, Left: IrLocalRef { Local: var stepped }, Right: IrConst { Value: 1 } } } step && step.Local == counter && stepped == counter
        && !Blocks(body).SelectMany(block => block.Statements).Any(statement => statement is IrContinue || (statement is IrAssign assignment && assignment.Local == list) || (statement is IrDeclare declaration && (declaration.Local == counter || declaration.Local == list)));
  }

  /// <summary>A statement as a store that appends at the length of a list; <see langword="null"/> for any other.</summary>
  private static IrIf? AsGrowing(IrStmt statement)
    => statement is IrIf {
      Condition: IrBinary { Op: IrBinaryOp.Equal, Right: IrCollection { Op: IrCollectionOp.ListCount } },
      Then.Statements: [IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd } }]
    } test ? test : null;

  /// <summary>The length every list has that a function gives; <see langword="null"/> where it is open.</summary>
  private int? Listed(IrFunction function) {
    if (this.ShadowOf(function) is not { } shadow)
      return null;

    var known = ValueRange.Unreachable;
    foreach (var block in Blocks(function.Body))
      for (var index = 0; index < block.Statements.Count; ++index)
        if (block.Statements[index] is IrReturn { Value: { } value })
          known = RangeDomain.Instance.Join(known, Writes(value) ? _lengths : shadow.LengthOf(value, new(block, index), value));

    return !known.IsEmpty && known.Min == known.Max && known.Min >= 0 ? (int)known.Min : null;
  }

}
