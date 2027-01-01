using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>Two places whose values an exchange gives to each other (#4709).</summary>
/// <param name="First">The place that is read first.</param>
/// <param name="Second">The other place, of the same type.</param>
/// <param name="Length">The number of statements the exchange has.</param>
internal sealed record CppSwap(IrExpr First, IrExpr Second, int Length);

/// <summary>
/// The statements of a block that exchange the values of two places (#4709): <c>t = X; X = Y; Y = t</c>, or two variables
/// that take both values and two stores that give them back crosswise, which <c>std::swap(X, Y)</c> says. No statement behind
/// them, up to the end of the block they are declared in, names the variables, and nothing a place names on its way is changed
/// by the two stores.
/// </summary>
internal static class CppSwaps {

  /// <summary>The most variables a tuple assignment holds: the array and the index of both places, and both values.</summary>
  private const int Limit = 6;

  /// <summary>The exchange that begins with a statement of a block, or <see langword="null"/>.</summary>
  /// <param name="statements">The statements of the block.</param>
  /// <param name="index">The position of the statement.</param>
  public static CppSwap? At(IReadOnlyList<IrStmt> statements, int index) {
    var held = new Dictionary<IrLocal, IrExpr>();
    var order = new List<IrLocal>();
    while (order.Count < Limit && index + order.Count < statements.Count && statements[index + order.Count] is IrDeclare { Local: { IsReference: false } local, Initializer: { } value } && held.TryAdd(local, value))
      order.Add(local);

    var stores = index + order.Count;
    if (order.Count == 0 || stores + 1 >= statements.Count || Store(statements[stores]) is not var (place, given) || Store(statements[stores + 1]) is not var (other, last)
        || last is not IrLocalRef { Local: var second } || !held.TryGetValue(second, out var first))
      return null;

    CppSwap? swap = null;
    if (order.Count == 1)
      swap = CppCompound.IsSame(place, first) && CppCompound.IsSame(other, given) ? new(first, given, 3) : null;
    else if (given is IrLocalRef { Local: var taken } && held.TryGetValue(taken, out var crossed) && CppCompound.IsSame(With(place, held), With(first, held)) && CppCompound.IsSame(With(other, held), With(crossed, held))
        && order.All(local => local == taken || local == second || Reads(place, local, held) || Reads(other, local, held)))
      swap = order.IndexOf(second) < order.IndexOf(taken) ? new(first, crossed, order.Count + 2) : new(crossed, first, order.Count + 2);
    return swap is not null && Stay(swap.First, swap.Second) && !Names(swap, held) && !order.Intersect(statements.Skip(index + swap.Length).SelectMany(IrClosures.Named)).Any() ? swap : null;
  }

  /// <summary>Whether an expression names a variable, itself or by what the variables it names hold. What a variable holds that none of them needs is not evaluated by the exchange.</summary>
  private static bool Reads(IrExpr expression, IrLocal local, Dictionary<IrLocal, IrExpr> held) => IrTree.Nodes(expression).OfType<IrLocalRef>()
    .Any(reference => reference.Local == local || (held.TryGetValue(reference.Local, out var value) && Reads(value, local, held)));

  private static bool Names(CppSwap swap, Dictionary<IrLocal, IrExpr> held)
    => IrTree.Nodes(swap.First).Concat(IrTree.Nodes(swap.Second)).OfType<IrLocalRef>().Any(reference => held.ContainsKey(reference.Local));

  /// <summary>The place a statement gives a value, and the value.</summary>
  private static (IrExpr Place, IrExpr Value)? Store(IrStmt statement) => statement switch {
    IrAssign assign => (new IrLocalRef(assign.Local), assign.Value),
    IrGlobalAssign assign => (new IrGlobalRef(assign.Global), assign.Value),
    IrRefStore store => (new IrRefLoad(store.Reference), store.Value),
    IrFieldStore store => (new IrFieldLoad(store.Target, store.Field), store.Value),
    IrStore store => (new IrArrayLoad(store.Array, store.Index), store.Value),
    IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListSet, Arguments: [var list, var index, var value] } } => (Element(list, index), value),
    _ => null
  };

  private static IrCollection Element(IrExpr list, IrExpr index) => new(IrCollectionOp.ListGet, list.Type.Element!, [list, index]);

  /// <summary>An expression with what the variables hold in their places.</summary>
  private static IrExpr With(IrExpr expression, Dictionary<IrLocal, IrExpr> held) => expression switch {
    IrLocalRef { Local: var local } when held.TryGetValue(local, out var value) => With(value, held),
    _ when IrTree.Operands(expression) is { Count: > 0 } operands => IrTree.With(expression, [.. operands.Select(operand => With(operand, held))]),
    _ => expression
  };

  /// <summary>Whether two expressions are places that stay where they are when either is given a value.</summary>
  private static bool Stay(IrExpr first, IrExpr second) => first.Type == second.Type && IsPlace(first) && IsPlace(second) && IsSteady(first) && IsSteady(second)
    && Inside(first).Concat(Inside(second)).All(node => IsSteady(node) && !MayBe(first, node) && !MayBe(second, node));

  /// <summary>Whether an expression is a place <c>std::swap</c> takes. The elements of an array of <c>bool</c> are bits, which no reference names.</summary>
  private static bool IsPlace(IrExpr expression) => expression switch {
    IrLocalRef or IrGlobalRef or IrRefLoad or IrFieldLoad { Target.Type.IsObject: true } => true,
    IrArrayLoad or IrCollection { Op: IrCollectionOp.ListGet } => expression.Type.Representation != IrType.Bool,
    _ => false
  };

  /// <summary>What an expression evaluates before it is read or written itself.</summary>
  private static IEnumerable<IrExpr> Inside(IrExpr place) => IrTree.Operands(place).SelectMany(IrTree.Nodes).OfType<IrExpr>();

  /// <summary>Whether a node has no effect, and no exception but those of a place.</summary>
  private static bool IsSteady(IrExpr node) => node switch {
    IrGlobalRef or IrRefLoad or IrConstRef or IrArrayLength or IrFieldLoad => true,
    IrArrayLoad load => !load.Array.Type.IsVolatile,
    IrCollection operation => operation.Op is IrCollectionOp.ListGet or IrCollectionOp.ListCount,
    IrConvert convert => convert.Contract != IrConversion.Trap,
    _ => IrPurity.IsSideEffectFreeNode(node) && IrPurity.IsTrapFreeNode(node)
  };

  /// <summary>Whether a store to a place may change what a node reads.</summary>
  private static bool MayBe(IrExpr place, IrExpr node) => (place, node) switch {
    (IrLocalRef one, IrLocalRef other) => one.Local == other.Local,
    (IrGlobalRef one, IrGlobalRef other) => ReferenceEquals(one.Global, other.Global),
    (IrFieldLoad one, IrFieldLoad other) => ReferenceEquals(one.Field, other.Field),
    // A reference may name any place of its type.
    (IrRefLoad, _) or (_, IrRefLoad) => place.Type == node.Type,
    (IrArrayLoad or IrCollection, IrArrayLoad or IrCollection { Op: IrCollectionOp.ListGet }) => place.Type == node.Type,
    _ => false
  };

}
